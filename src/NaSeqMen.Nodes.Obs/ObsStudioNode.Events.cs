using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Tags;

namespace NaSeqMen.Nodes.Obs;

public sealed partial class ObsStudioNode
{
    private void OnConnectionStateChanged(ObsConnectionState state, string? error)
    {
        _connected = state == ObsConnectionState.Connected;
        _lastError = error;

        Context.ReportStatus(state switch
        {
            ObsConnectionState.Connected => "connected",
            ObsConnectionState.Connecting => "connecting...",
            ObsConnectionState.Reconnecting => "reconnecting...",
            ObsConnectionState.AuthFailed => "auth failed",
            _ => _enabled ? "disconnected" : "disabled",
        });
        PublishCurrentWidgetState();

        _ = EmitStatusAsync("obs.connection", new Dictionary<string, object?>
        {
            ["type"] = "connection",
            ["state"] = state.ToString(),
            ["connected"] = _connected,
            ["error"] = error,
        }, CancellationToken.None);

        if (state == ObsConnectionState.Connected)
            _ = QueryInitialMetadataAsync(_runCts?.Token ?? CancellationToken.None);
    }

    private async Task QueryInitialMetadataAsync(CancellationToken ct)
    {
        var client = _client;
        if (client is not { IsConnected: true })
            return;

        try
        {
            var versionTask = client.SendRequestAsync("GetVersion", null, ct);
            var scenesTask = client.SendRequestAsync("GetSceneList", null, ct);
            var inputsTask = client.SendRequestAsync("GetInputList", null, ct);
            var recTask = client.SendRequestAsync("GetRecordStatus", null, ct);
            var streamTask = client.SendRequestAsync("GetStreamStatus", null, ct);
            await Task.WhenAll(versionTask, scenesTask, inputsTask, recTask, streamTask).ConfigureAwait(false);

            var versionRes = versionTask.Result;
            if (versionRes.Result && versionRes.ResponseData is { ValueKind: JsonValueKind.Object } versionObj &&
                ObsJsonHelpers.TryGetString(versionObj, "obsVersion", out var obsVer))
            {
                _obsVersion = obsVer;
            }

            var scenesRes = scenesTask.Result;
            if (scenesRes.Result && scenesRes.ResponseData is { ValueKind: JsonValueKind.Object } scenesObj)
            {
                if (ObsJsonHelpers.TryGetString(scenesObj, "currentProgramSceneName", out var current))
                    _currentScene = current;

                if (scenesObj.TryGetProperty("scenes", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    var names = new List<string>();
                    foreach (var item in list.EnumerateArray())
                        if (ObsJsonHelpers.TryGetString(item, "sceneName", out var name) && !string.IsNullOrEmpty(name))
                            names.Add(name);
                    names.Reverse();
                    _scenes = names.ToArray();
                }
            }

            var inputNames = new List<string>();
            var inputsRes = inputsTask.Result;
            if (inputsRes.Result && inputsRes.ResponseData is { ValueKind: JsonValueKind.Object } inputsObj &&
                inputsObj.TryGetProperty("inputs", out var inputList) && inputList.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in inputList.EnumerateArray())
                    if (ObsJsonHelpers.TryGetString(item, "inputName", out var name) && !string.IsNullOrEmpty(name))
                        inputNames.Add(name);
            }
            _inputs = inputNames.ToArray();

            var volTasks = inputNames.Select(n => client.SendRequestAsync("GetInputVolume", new { inputName = n }, ct)).ToArray();
            var muteTasks = inputNames.Select(n => client.SendRequestAsync("GetInputMute", new { inputName = n }, ct)).ToArray();
            await Task.WhenAll(volTasks.Concat(muteTasks)).ConfigureAwait(false);

            var catalog = new List<TagDescriptor>(inputNames.Count + 3);
            var snapshotEntries = new List<TagEntry>(inputNames.Count + 3);
            var seq = NextSeq();

            for (var i = 0; i < inputNames.Count; i++)
            {
                var inputName = inputNames[i];
                var tag = MapInputToTag(inputName);
                var fields = new Dictionary<string, TagFieldValue>(StringComparer.Ordinal);
                var fieldSpecs = new List<TagFieldDescriptor>(3);

                var volRes = volTasks[i].Result;
                if (volRes.Result && volRes.ResponseData is { ValueKind: JsonValueKind.Object } vData)
                {
                    var mul = ObsJsonHelpers.TryGetDouble(vData, "inputVolumeMul", out var m) ? m : 0.0;
                    var db = ObsJsonHelpers.TryGetDouble(vData, "inputVolumeDb", out var d)
                        ? Math.Round(d, 2)
                        : SignalUnitExtensions.MulToDb(mul);
                    fields[StandardTagFields.Vol] = TagFieldValue.FromNumber(db, SignalUnit.Db);
                    fieldSpecs.Add(new TagFieldDescriptor(StandardTagFields.Meter, TagValueKind.AudioMeter, TagAccess.Read, SignalUnit.Dbfs, -60, 0));
                    fieldSpecs.Add(new TagFieldDescriptor(StandardTagFields.Vol, TagValueKind.Number, TagAccess.ReadWrite, SignalUnit.Db, -60, 0));
                }

                var muteRes = muteTasks[i].Result;
                if (muteRes.Result && muteRes.ResponseData is { ValueKind: JsonValueKind.Object } mData &&
                    ObsJsonHelpers.TryGetBool(mData, "inputMuted", out var muted))
                {
                    fields[StandardTagFields.Mute] = TagFieldValue.FromBool(muted);
                    fieldSpecs.Add(new TagFieldDescriptor(StandardTagFields.Mute, TagValueKind.Bool, TagAccess.ReadWrite));
                }

                if (fieldSpecs.Count > 0)
                {
                    catalog.Add(new TagDescriptor(tag, inputName, fieldSpecs, Group: "Audio"));
                    snapshotEntries.Add(new TagEntry
                    {
                        Tag = tag,
                        Seq = seq,
                        Intent = TagIntent.State,
                        Quality = SignalQuality.Good,
                        Fields = fields,
                    });
                }
            }

            if (!string.IsNullOrEmpty(_currentScene))
            {
                var sceneTag = $"{_tagPrefix}/scene";
                catalog.Add(new TagDescriptor(
                    sceneTag,
                    "Scene",
                    [new TagFieldDescriptor(StandardTagFields.Val, TagValueKind.Text, TagAccess.ReadWrite, Options: _scenes)],
                    Group: "Control"));
                snapshotEntries.Add(new TagEntry
                {
                    Tag = sceneTag,
                    Seq = seq,
                    Intent = TagIntent.State,
                    Quality = SignalQuality.Good,
                    Fields = new Dictionary<string, TagFieldValue>(1, StringComparer.Ordinal)
                    {
                        [StandardTagFields.Val] = TagFieldValue.FromText(_currentScene),
                    },
                });
            }

            var recActive = recTask.Result.Result &&
                            recTask.Result.ResponseData is { ValueKind: JsonValueKind.Object } recData &&
                            ObsJsonHelpers.TryGetBool(recData, "outputActive", out var ra) && ra;
            var recTag = $"{_tagPrefix}/record";
            catalog.Add(new TagDescriptor(recTag, "Record", [new TagFieldDescriptor(StandardTagFields.Active, TagValueKind.Bool, TagAccess.ReadWrite)], Group: "Control"));
            snapshotEntries.Add(new TagEntry
            {
                Tag = recTag,
                Seq = seq,
                Intent = TagIntent.State,
                Quality = SignalQuality.Good,
                Fields = new Dictionary<string, TagFieldValue>(1, StringComparer.Ordinal)
                {
                    [StandardTagFields.Active] = TagFieldValue.FromBool(recActive),
                },
            });

            var strActive = streamTask.Result.Result &&
                            streamTask.Result.ResponseData is { ValueKind: JsonValueKind.Object } strData &&
                            ObsJsonHelpers.TryGetBool(strData, "outputActive", out var sa) && sa;
            var strTag = $"{_tagPrefix}/stream";
            catalog.Add(new TagDescriptor(strTag, "Stream", [new TagFieldDescriptor(StandardTagFields.Active, TagValueKind.Bool, TagAccess.ReadWrite)], Group: "Control"));
            snapshotEntries.Add(new TagEntry
            {
                Tag = strTag,
                Seq = seq,
                Intent = TagIntent.State,
                Quality = SignalQuality.Good,
                Fields = new Dictionary<string, TagFieldValue>(1, StringComparer.Ordinal)
                {
                    [StandardTagFields.Active] = TagFieldValue.FromBool(strActive),
                },
            });

            _tagCatalog = catalog.ToArray();
            PublishCurrentWidgetState();

            if (snapshotEntries.Count > 0)
            {
                await EmitAsync("tags", FlowMessage.FromFrame(new TagFrame(snapshotEntries), Context.NodeId), ct).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private void OnEventReceived(ObsEvent evt)
    {
        if (evt.EventData is not { ValueKind: JsonValueKind.Object } data)
            return;

        switch (evt.EventType)
        {
            case "InputVolumeMeters":
                HandleVolumeMetersEvent(data);
                break;

            case "CurrentProgramSceneChanged":
                if (ObsJsonHelpers.TryGetString(data, "sceneName", out var sceneName))
                {
                    _currentScene = sceneName;
                    PublishCurrentWidgetState();
                    var frame = TagFrame.Single(
                        $"{_tagPrefix}/scene",
                        StandardTagFields.Val,
                        TagFieldValue.FromText(sceneName),
                        TagIntent.State,
                        NextSeq());
                    _ = EmitAsync("tags", FlowMessage.FromFrame(frame, Context.NodeId), CancellationToken.None);
                }
                break;

            case "InputMuteStateChanged":
                if (ObsJsonHelpers.TryGetString(data, "inputName", out var muteInput) &&
                    ObsJsonHelpers.TryGetBool(data, "inputMuted", out var inputMuted))
                {
                    var frame = TagFrame.Single(
                        MapInputToTag(muteInput),
                        StandardTagFields.Mute,
                        TagFieldValue.FromBool(inputMuted),
                        TagIntent.State,
                        NextSeq());
                    _ = EmitAsync("tags", FlowMessage.FromFrame(frame, Context.NodeId), CancellationToken.None);
                }
                break;

            case "InputVolumeChanged":
                if (ObsJsonHelpers.TryGetString(data, "inputName", out var volInput))
                {
                    var mul = ObsJsonHelpers.TryGetDouble(data, "inputVolumeMul", out var m) ? m : 0.0;
                    var db = ObsJsonHelpers.TryGetDouble(data, "inputVolumeDb", out var d)
                        ? Math.Round(d, 2)
                        : SignalUnitExtensions.MulToDb(mul);
                    var frame = TagFrame.Single(
                        MapInputToTag(volInput),
                        StandardTagFields.Vol,
                        TagFieldValue.FromNumber(db, SignalUnit.Db),
                        TagIntent.State,
                        NextSeq());
                    _ = EmitAsync("tags", FlowMessage.FromFrame(frame, Context.NodeId), CancellationToken.None);
                }
                break;

            case "StreamStateChanged":
                EmitOutputStateEvent("stream", data);
                break;

            case "RecordStateChanged":
                EmitOutputStateEvent("record", data);
                break;

            case "SceneListChanged":
            case "InputCreated":
            case "InputRemoved":
            case "InputNameChanged":
                _ = QueryInitialMetadataAsync(_runCts?.Token ?? CancellationToken.None);
                break;
        }
    }

    private void HandleVolumeMetersEvent(JsonElement data)
    {
        if (!data.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array)
            return;

        var now = Environment.TickCount64;
        var entries = new List<TagEntry>();
        var seq = NextSeq();

        foreach (var item in inputs.EnumerateArray())
        {
            if (!ObsJsonHelpers.TryGetString(item, "inputName", out var inputName) || string.IsNullOrEmpty(inputName))
                continue;
            if (_meterThrottleMs > 0 && _lastMeterTickMs.TryGetValue(inputName, out var lastTick) && now - lastTick < _meterThrottleMs)
                continue;

            _lastMeterTickMs[inputName] = now;
            var channels = ExtractChannels(item);
            var layout = AudioMeterReading.InferLayout(channels.Length);
            var reading = new AudioMeterReading(channels, layout);
            var quality = channels.Length == 0
                ? SignalQuality.Unavailable
                : (reading.MaxPeakDb <= AudioMeterReading.SilenceDb + 0.1f ? SignalQuality.Silent : SignalQuality.Good);

            entries.Add(new TagEntry
            {
                Tag = MapInputToTag(inputName),
                Seq = seq,
                Intent = TagIntent.State,
                Quality = quality,
                Fields = new Dictionary<string, TagFieldValue>(1, StringComparer.Ordinal)
                {
                    [StandardTagFields.Meter] = TagFieldValue.FromMeter(reading),
                },
            });
        }

        if (entries.Count > 0)
        {
            var msg = FlowMessage.FromFrame(new TagFrame(entries), Context.NodeId);
            _ = EmitAsync("tags", msg, CancellationToken.None);
        }
    }

    private static AudioChannelMeter[] ExtractChannels(JsonElement item)
    {
        if (!item.TryGetProperty("inputLevelsMul", out var levels) || levels.ValueKind != JsonValueKind.Array)
            return Array.Empty<AudioChannelMeter>();

        var count = levels.GetArrayLength();
        if (count == 0)
            return Array.Empty<AudioChannelMeter>();

        var result = new AudioChannelMeter[count];
        var idx = 0;
        foreach (var channel in levels.EnumerateArray())
            result[idx++] = ObsJsonHelpers.ExtractChannelMeter(channel);

        return result;
    }

    private void EmitOutputStateEvent(string type, JsonElement data)
    {
        var active = ObsJsonHelpers.TryGetBool(data, "outputActive", out var a) && a;
        var state = ObsJsonHelpers.TryGetString(data, "outputState", out var s) ? s : string.Empty;

        var fields = new Dictionary<string, TagFieldValue>(2, StringComparer.Ordinal)
        {
            [StandardTagFields.Active] = TagFieldValue.FromBool(active),
            [StandardTagFields.State] = TagFieldValue.FromText(state),
        };
        var entry = new TagEntry
        {
            Tag = $"{_tagPrefix}/{type}",
            Seq = NextSeq(),
            Intent = TagIntent.State,
            Quality = SignalQuality.Good,
            Fields = fields,
        };
        _ = EmitAsync("tags", FlowMessage.FromFrame(new TagFrame([entry]), Context.NodeId), CancellationToken.None);

        _ = EmitStatusAsync($"obs.{type}", new Dictionary<string, object?>
        {
            ["type"] = type,
            ["outputActive"] = active,
            ["outputState"] = state,
        }, CancellationToken.None);
    }

    private Task EmitResponseStatusAsync(ObsRequestResponse res, CancellationToken ct)
        => EmitStatusAsync("obs.response", new Dictionary<string, object?>
        {
            ["type"] = "response",
            ["requestType"] = res.RequestType,
            ["requestId"] = res.RequestId,
            ["ok"] = res.Result,
            ["code"] = res.Code,
            ["comment"] = res.Comment,
            ["responseData"] = res.ResponseData,
        }, ct);

    private Task EmitStatusAsync(string topic, Dictionary<string, object?> payload, CancellationToken ct)
        => EmitAsync("status", new FlowMessage { Topic = topic, Payload = payload, OriginNodeId = Context.NodeId }, ct);

    private void PublishCurrentWidgetState()
        => PublishWidgetState(new
        {
            connected = _connected,
            scene = _currentScene,
            inputs = _inputs,
            scenes = _scenes,
            error = _lastError,
            obsVersion = _obsVersion,
            tagPrefix = _tagPrefix,
            tagCatalog = _tagCatalog,
        });
}
