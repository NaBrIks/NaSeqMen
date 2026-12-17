using System.Collections.Concurrent;
using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Core.Tags;

namespace NaSeqMen.Nodes.Obs;

public sealed partial class ObsStudioNode : NodeBase
{
    public static readonly NodeTypeDescriptor TypeDescriptor = new()
    {
        TypeId = "obs.studio",
        DisplayName = "OBS Studio",
        Category = "OBS",
        Color = "#1d4ed8",
        WidgetKind = "obs-status",
        Description = "Connects to OBS Studio via WebSocket v5 for live batch VU meters, bidirectional tag telemetry/commands, and remote control.",
        Inputs =
        [
            new PortDefinition { Id = "in", Label = "Commands (Tags)", Direction = PortDirection.Input, DataType = PortDataType.Tags },
            new PortDefinition { Id = "command", Label = "Raw Request", Direction = PortDirection.Input, DataType = PortDataType.Object },
        ],
        Outputs =
        [
            new PortDefinition { Id = "tags", Label = "Tag Bus", Direction = PortDirection.Output, DataType = PortDataType.Tags },
            new PortDefinition { Id = "status", Label = "Status / Response", Direction = PortDirection.Output, DataType = PortDataType.Object },
        ],
        Parameters =
        [
            new ParameterDefinition { Key = "enabled", Label = "Connect", Kind = ParameterKind.Boolean, DefaultValue = true },
            new ParameterDefinition { Key = "tagPrefix", Label = "Tag Prefix", Kind = ParameterKind.String, DefaultValue = "obs1", Placeholder = "e.g. obs1" },
            new ParameterDefinition { Key = "host", Label = "Host", Kind = ParameterKind.String, DefaultValue = "127.0.0.1" },
            new ParameterDefinition { Key = "port", Label = "Port", Kind = ParameterKind.Number, DefaultValue = 4455 },
            new ParameterDefinition { Key = "password", Label = "Password", Kind = ParameterKind.String, DefaultValue = "", Secret = true, Placeholder = "OBS WebSocket password" },
            new ParameterDefinition { Key = "subscribeMeters", Label = "Audio VU Meters", Kind = ParameterKind.Boolean, DefaultValue = true },
            new ParameterDefinition { Key = "meterThrottleMs", Label = "VU Interval (ms)", Kind = ParameterKind.Number, DefaultValue = 50 },
        ],
    };

    private readonly ConcurrentDictionary<string, long> _lastMeterTickMs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _tagToInputName = new(StringComparer.OrdinalIgnoreCase);

    private ObsWebSocketClient? _client;
    private CancellationTokenSource? _runCts;
    private Task? _connectionTask;
    private uint _seqCounter;

    private bool _enabled;
    private string _tagPrefix = "obs1";
    private long _meterThrottleMs = 50;

    private volatile bool _connected;
    private string? _obsVersion;
    private string? _currentScene;
    private string? _lastError;
    private string[] _scenes = Array.Empty<string>();
    private string[] _inputs = Array.Empty<string>();
    private TagDescriptor[] _tagCatalog = Array.Empty<TagDescriptor>();

    public override NodeTypeDescriptor Descriptor => TypeDescriptor;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _enabled = GetBool("enabled", true);
        _tagPrefix = GetString("tagPrefix", "obs1").Trim().Trim('/');
        if (string.IsNullOrEmpty(_tagPrefix))
            _tagPrefix = "obs1";
        _meterThrottleMs = (long)Math.Clamp(GetNumber("meterThrottleMs", 50), 0, 10000);
        _lastMeterTickMs.Clear();
        _tagToInputName.Clear();
        _tagCatalog = Array.Empty<TagDescriptor>();
        Interlocked.Exchange(ref _seqCounter, 0);

        if (!_enabled)
        {
            _connected = false;
            _lastError = null;
            Context.ReportStatus("disabled");
            PublishCurrentWidgetState();
            return Task.CompletedTask;
        }

        var host = GetString("host", "127.0.0.1");
        var port = (int)Math.Clamp(GetNumber("port", 4455), 1, 65535);
        var password = GetString("password", "");
        var subscribeMeters = GetBool("subscribeMeters", true);

        var client = new ObsWebSocketClient();
        client.ConnectionStateChanged += OnConnectionStateChanged;
        client.EventReceived += OnEventReceived;

        _client = client;
        _runCts = new CancellationTokenSource();
        var loopToken = _runCts.Token;
        _connectionTask = Task.Run(() => client.ConnectLoopAsync(host, port, password, subscribeMeters, loopToken), CancellationToken.None);
        return Task.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await ShutdownClientAsync().ConfigureAwait(false);
        _lastMeterTickMs.Clear();
        _connected = false;
        PublishCurrentWidgetState();
    }

    public override async ValueTask DisposeAsync()
        => await ShutdownClientAsync().ConfigureAwait(false);

    public override async Task OnInputAsync(string inputPortId, FlowMessage message, CancellationToken cancellationToken)
    {
        var client = _client;
        if (client is not { IsConnected: true })
        {
            await EmitStatusAsync("obs.error", new Dictionary<string, object?>
            {
                ["type"] = "error",
                ["port"] = inputPortId,
                ["error"] = "OBS Studio is not connected.",
            }, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(message.OriginNodeId, Context.NodeId, StringComparison.Ordinal))
            return;

        try
        {
            if (string.Equals(inputPortId, "command", StringComparison.Ordinal))
            {
                await HandleRawCommandAsync(client, message, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (string.Equals(inputPortId, "in", StringComparison.Ordinal))
            {
                var frame = message.ResolveTagFrame();
                var requireCommandIntent = message.Frame is not null;
                foreach (var entry in frame.Entries)
                {
                    if (requireCommandIntent && entry.Intent != TagIntent.Command)
                        continue;

                    await HandleTagCommandEntryAsync(client, entry, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await EmitStatusAsync("obs.error", new Dictionary<string, object?>
            {
                ["type"] = "error",
                ["port"] = inputPortId,
                ["error"] = ex.Message,
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task OnInteractAsync(string action, JsonElement? data, CancellationToken cancellationToken)
    {
        var client = _client;
        if (client is not { IsConnected: true })
            return;

        if (string.Equals(action, "refresh", StringComparison.OrdinalIgnoreCase))
        {
            await QueryInitialMetadataAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (string.Equals(action, "setScene", StringComparison.OrdinalIgnoreCase) &&
                 data is { ValueKind: JsonValueKind.Object } obj &&
                 ObsJsonHelpers.TryGetString(obj, "scene", out var scene) &&
                 !string.IsNullOrWhiteSpace(scene))
        {
            await client.SendRequestAsync("SetCurrentProgramScene", new { sceneName = scene }, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task HandleTagCommandEntryAsync(ObsWebSocketClient client, TagEntry entry, CancellationToken ct)
    {
        var sceneTag = $"{_tagPrefix}/scene";
        var recordTag = $"{_tagPrefix}/record";
        var streamTag = $"{_tagPrefix}/stream";

        if (string.Equals(entry.Tag, sceneTag, StringComparison.OrdinalIgnoreCase) ||
            entry.Tag.EndsWith("/scene", StringComparison.OrdinalIgnoreCase))
        {
            if (entry.TryGetField(StandardTagFields.Val, out var sceneField) ||
                entry.TryGetField(StandardTagFields.State, out sceneField))
            {
                var scene = sceneField.TextValue?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(scene))
                {
                    var res = await client.SendRequestAsync("SetCurrentProgramScene", new { sceneName = scene }, ct).ConfigureAwait(false);
                    if (!res.Result) await EmitResponseStatusAsync(res, ct).ConfigureAwait(false);
                }
            }
            return;
        }

        if (string.Equals(entry.Tag, recordTag, StringComparison.OrdinalIgnoreCase) ||
            entry.Tag.EndsWith("/record", StringComparison.OrdinalIgnoreCase))
        {
            if (entry.TryGetField(StandardTagFields.Active, out var recField) ||
                entry.TryGetField(StandardTagFields.Val, out recField))
            {
                await HandleTransportCommandAsync(client, recField, "StartRecord", "StopRecord", "ToggleRecord", ct).ConfigureAwait(false);
            }
            return;
        }

        if (string.Equals(entry.Tag, streamTag, StringComparison.OrdinalIgnoreCase) ||
            entry.Tag.EndsWith("/stream", StringComparison.OrdinalIgnoreCase))
        {
            if (entry.TryGetField(StandardTagFields.Active, out var strField) ||
                entry.TryGetField(StandardTagFields.Val, out strField))
            {
                await HandleTransportCommandAsync(client, strField, "StartStream", "StopStream", "ToggleStream", ct).ConfigureAwait(false);
            }
            return;
        }

        var inputName = ResolveInputName(entry.Tag);
        if (string.IsNullOrEmpty(inputName))
            return;

        if (entry.TryGetField(StandardTagFields.Vol, out var volField) ||
            (!entry.Fields.ContainsKey(StandardTagFields.Mute) &&
             entry.TryGetField(StandardTagFields.Val, out volField) &&
             volField.Kind == TagValueKind.Number))
        {
            if (volField.TryGetDouble(out var val))
            {
                var requestData = BuildVolumeRequest(inputName, val, volField.Unit);
                var res = await client.SendRequestAsync("SetInputVolume", requestData, ct).ConfigureAwait(false);
                if (!res.Result) await EmitResponseStatusAsync(res, ct).ConfigureAwait(false);
            }
        }

        if (entry.TryGetField(StandardTagFields.Mute, out var muteField) ||
            (entry.TryGetField(StandardTagFields.Val, out muteField) &&
             muteField.Kind is TagValueKind.Bool or TagValueKind.Trigger or TagValueKind.Text))
        {
            var hasExplicit = muteField.Kind == TagValueKind.Bool ||
                              (muteField.Kind == TagValueKind.Text && muteField.TryGetBool(out _));
            var res = hasExplicit
                ? await client.SendRequestAsync("SetInputMute", new { inputName, inputMuted = muteField.TryGetBool(out var b) && b }, ct).ConfigureAwait(false)
                : await client.SendRequestAsync("ToggleInputMute", new { inputName }, ct).ConfigureAwait(false);
            if (!res.Result) await EmitResponseStatusAsync(res, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleTransportCommandAsync(
        ObsWebSocketClient client, TagFieldValue val, string startReq, string stopReq, string toggleReq, CancellationToken ct)
    {
        var reqType = val.Kind == TagValueKind.Bool
            ? (val.BoolValue ? startReq : stopReq)
            : ObsJsonHelpers.ResolveStartStopToggle(val.ToPlainObject(), startReq, stopReq, toggleReq);
        var res = await client.SendRequestAsync(reqType, null, ct).ConfigureAwait(false);
        if (!res.Result)
            await EmitResponseStatusAsync(res, ct).ConfigureAwait(false);
    }

    private static object BuildVolumeRequest(string inputName, double value, SignalUnit unit)
    {
        switch (unit)
        {
            case SignalUnit.Db:
            case SignalUnit.Dbfs:
                return value <= -99.5
                    ? new { inputName, inputVolumeMul = 0.0 }
                    : new { inputName, inputVolumeDb = Math.Clamp(value, -100.0, 26.0) };

            case SignalUnit.Linear:
            case SignalUnit.Normalized:
                return new { inputName, inputVolumeMul = Math.Clamp(value, 0.0, 20.0) };

            default:
                var clamped = Math.Clamp(value, 0.0, 100.0);
                return clamped <= 0.001
                    ? new { inputName, inputVolumeMul = 0.0 }
                    : new { inputName, inputVolumeDb = Math.Round(-60.0 + (clamped / 100.0) * 60.0, 2) };
        }
    }

    private async Task HandleRawCommandAsync(ObsWebSocketClient client, FlowMessage message, CancellationToken ct)
    {
        if (!ObsJsonHelpers.TryExtractRawCommand(message.Payload, out var requestType, out var requestData))
            return;

        var res = await client.SendRequestAsync(requestType, requestData, ct).ConfigureAwait(false);
        await EmitResponseStatusAsync(res, ct).ConfigureAwait(false);
    }

    private async Task ShutdownClientAsync()
    {
        var cts = Interlocked.Exchange(ref _runCts, null);
        var task = Interlocked.Exchange(ref _connectionTask, null);
        var client = Interlocked.Exchange(ref _client, null);

        if (cts is not null) { try { await cts.CancelAsync().ConfigureAwait(false); } catch { } }
        if (task is not null) { try { await task.ConfigureAwait(false); } catch { } }
        if (client is not null)
        {
            client.ConnectionStateChanged -= OnConnectionStateChanged;
            client.EventReceived -= OnEventReceived;
            await client.DisposeAsync().ConfigureAwait(false);
        }
        cts?.Dispose();
    }

    private string MapInputToTag(string inputName)
    {
        var tag = MqttTagPath.BuildTag(_tagPrefix, inputName);
        _tagToInputName[tag] = inputName;
        return tag;
    }

    private string? ResolveInputName(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;

        if (_tagToInputName.TryGetValue(tag, out var mapped))
            return mapped;

        var slash = tag.LastIndexOf('/');
        var leaf = slash >= 0 ? tag[(slash + 1)..] : tag;
        foreach (var input in _inputs)
        {
            if (string.Equals(input, leaf, StringComparison.OrdinalIgnoreCase)
                || string.Equals(MqttTagPath.SanitizeSegment(input), leaf, StringComparison.OrdinalIgnoreCase))
            {
                return input;
            }
        }
        return null;
    }

    private uint NextSeq() => unchecked((uint)Interlocked.Increment(ref _seqCounter));
}
