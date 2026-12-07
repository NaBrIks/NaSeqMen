namespace NaSeqMen.Core.Devices;

/// <summary>
/// Hardware interface categories monitored by the system-wide hot-plug dispatcher.
/// </summary>
[Flags]
public enum DeviceChangeCategory
{
    None = 0,
    Hid = 1 << 0,
    Keyboard = 1 << 1,
    Mouse = 1 << 2,
    SerialPort = 1 << 3,
    UsbDevice = 1 << 4,
    Audio = 1 << 5,
    InputDevices = Hid | Keyboard | Mouse,
    All = Hid | Keyboard | Mouse | SerialPort | UsbDevice | Audio,
}

/// <summary>
/// Kind of hot-plug transition reported by the operating system.
/// </summary>
public enum DeviceChangeKind
{
    Arrived,
    Removed,
    Changed,
}

/// <summary>
/// Strongly typed notification emitted when a matching hardware interface arrives or is removed.
/// </summary>
public sealed record DeviceChangeEvent(
    DeviceChangeCategory Category,
    DeviceChangeKind Kind,
    string? DevicePath,
    DateTimeOffset TimestampUtc);

/// <summary>
/// System-wide category-filtered device hot-plug subscription service injected via <see cref="Nodes.NodeContext"/>.
/// </summary>
public interface IDeviceChangeMonitor
{
    IDisposable Subscribe(
        DeviceChangeCategory categories,
        Action<DeviceChangeEvent> handler,
        TimeSpan? debounce = null);
}

/// <summary>
/// No-op fallback monitor used in headless contexts or tests when no OS monitor is provided.
/// </summary>
public sealed class NullDeviceChangeMonitor : IDeviceChangeMonitor
{
    private static readonly IDisposable NoopHandle = new NoopDisposable();

    public static NullDeviceChangeMonitor Instance { get; } = new();

    private NullDeviceChangeMonitor()
    {
    }

    public IDisposable Subscribe(
        DeviceChangeCategory categories,
        Action<DeviceChangeEvent> handler,
        TimeSpan? debounce = null) => NoopHandle;

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
