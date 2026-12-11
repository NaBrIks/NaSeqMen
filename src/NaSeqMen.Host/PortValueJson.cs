using System.Text.Json;
using NaSeqMen.Engine;

namespace NaSeqMen.Host;

internal static class PortValueJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private const int MaxBytes = 256 * 1024;

    internal static byte[] Serialize(PortObservation sample)
    {
        try
        {
            var value = JsonSerializer.SerializeToUtf8Bytes(sample, Options);
            if (value.Length <= MaxBytes) return value;
            return Unavailable(sample, "tooLarge");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return Unavailable(sample, "unavailable");
        }
    }

    private static byte[] Unavailable(PortObservation sample, string error) => JsonSerializer.SerializeToUtf8Bytes(
        new { sample.PortId, sample.IsInput, sample.Topic, error }, Options);
}
