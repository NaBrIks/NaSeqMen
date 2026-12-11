using System.Collections.Concurrent;
using System.Threading.Channels;
using NaSeqMen.Core.Messages;

namespace NaSeqMen.Engine;

public sealed record PortObservation(string PortId, bool IsInput, string? Topic, object? Payload);

public sealed class PortObservationSubscription : IDisposable
{
    private readonly Action _unsubscribe;

    internal PortObservationSubscription(ChannelReader<PortObservation> reader, Action unsubscribe)
    {
        Reader = reader;
        _unsubscribe = unsubscribe;
    }

    public ChannelReader<PortObservation> Reader { get; }

    public void Dispose() => _unsubscribe();
}

internal sealed class PortObservations
{
    private sealed record Listener(string NodeId, string? PortId, bool? IsInput, Channel<PortObservation> Channel);

    private readonly ConcurrentDictionary<Guid, Listener> _listeners = new();

    internal PortObservationSubscription Subscribe(string nodeId, string? portId, bool? isInput)
    {
        var channel = Channel.CreateBounded<PortObservation>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        var id = Guid.NewGuid();
        _listeners[id] = new Listener(nodeId, portId, isInput, channel);
        return new PortObservationSubscription(channel.Reader, () =>
        {
            if (_listeners.TryRemove(id, out var listener)) listener.Channel.Writer.TryComplete();
        });
    }

    internal void Publish(string nodeId, string portId, bool isInput, FlowMessage message)
    {
        if (_listeners.IsEmpty) return;

        PortObservation? sample = null;
        foreach (var (_, listener) in _listeners)
        {
            if (listener.NodeId != nodeId || (listener.PortId != null && listener.PortId != portId) ||
                (listener.IsInput.HasValue && listener.IsInput != isInput)) continue;

            sample ??= new PortObservation(portId, isInput, message.Topic, message.Payload);
            listener.Channel.Writer.TryWrite(sample);
        }
    }
}
