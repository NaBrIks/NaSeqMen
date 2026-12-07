using NaSeqMen.Core.Devices;

namespace NaSeqMen.Engine.Devices;

/// <summary>
/// Thread-safe pub/sub hub with category filtering and per-subscription debouncing.
/// </summary>
public sealed class DeviceChangeHub : IDeviceChangeMonitor, IDisposable
{
    private readonly object _gate = new();
    private readonly List<Subscription> _subscriptions = [];
    private bool _disposed;

    public IDisposable Subscribe(
        DeviceChangeCategory categories,
        Action<DeviceChangeEvent> handler,
        TimeSpan? debounce = null)
    {
        ArgumentNullException.ThrowIfNull(handler);

        if (categories == DeviceChangeCategory.None)
            return NullDeviceChangeMonitor.Instance.Subscribe(categories, handler, debounce);

        var delayMs = debounce.HasValue ? Math.Max(0, (int)debounce.Value.TotalMilliseconds) : 0;
        var sub = new Subscription(this, categories, handler, delayMs);

        lock (_gate)
        {
            if (_disposed)
            {
                sub.Dispose();
                return NullDeviceChangeMonitor.Instance.Subscribe(categories, handler, debounce);
            }

            _subscriptions.Add(sub);
        }

        return sub;
    }

    /// <summary>
    /// Publishes a device change event to subscribers matching <see cref="DeviceChangeEvent.Category"/>.
    /// </summary>
    public void Publish(DeviceChangeEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (evt.Category == DeviceChangeCategory.None)
            return;

        Subscription[] snapshot;
        lock (_gate)
        {
            if (_disposed || _subscriptions.Count == 0)
                return;

            snapshot = _subscriptions
                .Where(s => (s.Categories & evt.Category) != 0)
                .ToArray();
        }

        foreach (var sub in snapshot)
            sub.Enqueue(evt);
    }

    private void Remove(Subscription sub)
    {
        lock (_gate)
            _subscriptions.Remove(sub);
    }

    public void Dispose()
    {
        Subscription[] snapshot;
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            snapshot = _subscriptions.ToArray();
            _subscriptions.Clear();
        }

        foreach (var sub in snapshot)
            sub.DisposeInternal();
    }

    private sealed class Subscription : IDisposable
    {
        private readonly DeviceChangeHub _owner;
        private readonly Action<DeviceChangeEvent> _handler;
        private readonly int _debounceMs;
        private readonly object _sync = new();
        private Timer? _timer;
        private DeviceChangeEvent? _pending;
        private bool _disposed;

        public Subscription(
            DeviceChangeHub owner,
            DeviceChangeCategory categories,
            Action<DeviceChangeEvent> handler,
            int debounceMs)
        {
            _owner = owner;
            Categories = categories;
            _handler = handler;
            _debounceMs = debounceMs;
        }

        public DeviceChangeCategory Categories { get; }

        public void Enqueue(DeviceChangeEvent evt)
        {
            if (_debounceMs <= 0)
            {
                lock (_sync)
                {
                    if (_disposed)
                        return;
                }

                ThreadPool.QueueUserWorkItem(static state =>
                {
                    var (sub, item) = ((Subscription, DeviceChangeEvent))state!;
                    sub.InvokeSafe(item);
                }, (this, evt));
                return;
            }

            lock (_sync)
            {
                if (_disposed)
                    return;

                _pending = evt;
                _timer ??= new Timer(OnTimerFired, null, Timeout.Infinite, Timeout.Infinite);
                _timer.Change(_debounceMs, Timeout.Infinite);
            }
        }

        private void OnTimerFired(object? _)
        {
            DeviceChangeEvent? toDispatch;
            lock (_sync)
            {
                if (_disposed || _pending is null)
                    return;

                toDispatch = _pending;
                _pending = null;
            }

            InvokeSafe(toDispatch);
        }

        private void InvokeSafe(DeviceChangeEvent evt)
        {
            try
            {
                _handler(evt);
            }
            catch
            {
                // Keep monitor dispatcher isolated from subscriber exceptions.
            }
        }

        public void Dispose()
        {
            _owner.Remove(this);
            DisposeInternal();
        }

        public void DisposeInternal()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;

                _disposed = true;
                _pending = null;
                _timer?.Dispose();
                _timer = null;
            }
        }
    }
}
