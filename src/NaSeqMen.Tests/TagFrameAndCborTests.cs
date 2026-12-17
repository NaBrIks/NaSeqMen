using System.Text.Json;
using NaSeqMen.Core.Messages;
using NaSeqMen.Core.Nodes;
using NaSeqMen.Core.Tags;
using NaSeqMen.Nodes.Controls;

namespace NaSeqMen.Tests;

internal static class TagFrameAndCborTests
{
    public static IReadOnlyList<(string Name, Func<Task> Run)> GetTests() =>
    [
        ("1. MQTT tag path sanitization, wildcards (+/#), and <tag>/<field>/set round-trip", Test1_MqttPathsAndWildcards),
        ("2. Hybrid CBOR NaTagStream round-trip: 5.1 Surround meter, DMX universe, standard+custom fields & TagAliasTable", Test2_HybridCborRoundTrip),
        ("3. Empty tag filter on VuMeterNode locks onto Entries[0] without multi-source jitter", Test3_EmptyTagSelectsFirstEntry),
    ];

    private static Task Test1_MqttPathsAndWildcards()
    {
        var tag = MqttTagPath.BuildTag("obs1", "Mic/Aux+Main#1");
        Assert.Equal("obs1/Mic_Aux_Main_1", tag, "Sanitized hierarchical tag path");

        Assert.True(MqttTagPath.MatchesFilter("obs1/+", tag), "+ single-level wildcard should match");
        Assert.True(MqttTagPath.MatchesFilter("+/Mic_Aux_Main_1", tag), "+ prefix wildcard should match");
        Assert.True(MqttTagPath.MatchesFilter("obs1/#", "obs1/a/b/c"), "# multi-level wildcard should match");
        Assert.False(MqttTagPath.MatchesFilter("obs2/+", tag), "Mismatched prefix must fail");

        var entry = new TagEntry
        {
            Tag = "obs1/mic2",
            Seq = 12,
            Intent = TagIntent.Command,
            Fields = new Dictionary<string, TagFieldValue>(StringComparer.Ordinal)
            {
                [StandardTagFields.Vol] = TagFieldValue.FromNumber(-12.5, SignalUnit.Db),
                [StandardTagFields.Mute] = TagFieldValue.FromBool(true),
            },
        };

        var topics = MqttTagPath.ToMqttTopics(entry);
        Assert.Equal(2, topics.Count, "Two fields produce two MQTT topics");
        Assert.True(topics.Any(x => x.Topic == "obs1/mic2/vol/set" && x.Payload == "-12.5"), "vol/set topic");
        Assert.True(topics.Any(x => x.Topic == "obs1/mic2/mute/set" && x.Payload == "true"), "mute/set topic");

        var parsed = MqttTagPath.FromMqttTopic("obs1/mic2/vol/set", "-9.0");
        Assert.Equal("obs1/mic2", parsed.Tag);
        Assert.Equal(TagIntent.Command, parsed.Intent);
        Assert.True(parsed.TryGetField(StandardTagFields.Vol, out var pv), "Parsed vol field");
        Assert.Close(-9.0, pv.NumberValue, 0.001, "Parsed number from MQTT topic");

        return Task.CompletedTask;
    }

    private static Task Test2_HybridCborRoundTrip()
    {
        var surroundMeter = new AudioMeterReading(
            [
                new AudioChannelMeter(-18.5f, -10.25f, -8.0f),
                new AudioChannelMeter(-19.0f, -11.5f, -9.0f),
                new AudioChannelMeter(-14.0f, -6.0f, -5.0f),
                new AudioChannelMeter(-24.0f, -15.0f, -12.0f),
                new AudioChannelMeter(-30.0f, -21.0f, -18.0f),
                new AudioChannelMeter(-32.0f, -22.0f, -19.0f),
            ],
            AudioChannelLayout.Surround51);

        Assert.Equal("LFE", AudioMeterReading.GetChannelShortLabel(surroundMeter.Layout, 3, 6), "5.1 SMPTE LFE label at index 3");
        Assert.Equal("SL", AudioMeterReading.GetChannelShortLabel(AudioChannelLayout.Surround71, 6, 8), "7.1 SMPTE SL label at index 6");

        var dmxUniverse = new byte[512];
        dmxUniverse[0] = 255;
        dmxUniverse[511] = 128;

        var frame = new TagFrame(
            [
                new TagEntry
                {
                    Tag = "davinci1/SurroundBus",
                    Seq = 77,
                    Intent = TagIntent.State,
                    Quality = SignalQuality.Good,
                    Fields = new Dictionary<string, TagFieldValue>(StringComparer.Ordinal)
                    {
                        [StandardTagFields.Meter] = TagFieldValue.FromMeter(surroundMeter),
                        [StandardTagFields.Vol] = TagFieldValue.FromNumber(-6.5, SignalUnit.Db),
                        [StandardTagFields.Mute] = TagFieldValue.FromBool(false),
                        ["colorWheelGain"] = TagFieldValue.FromVector([1.0f, 0.95f, 1.05f, 1.0f], SignalUnit.Linear),
                    },
                },
                new TagEntry
                {
                    Tag = "dmx1/head1",
                    Seq = 78,
                    Intent = TagIntent.Command,
                    Quality = SignalQuality.Good,
                    Fields = new Dictionary<string, TagFieldValue>(StringComparer.Ordinal)
                    {
                        [StandardTagFields.Dimmer] = TagFieldValue.FromNumber(200, SignalUnit.Dmx8),
                        [StandardTagFields.Pan] = TagFieldValue.FromNumber(180, SignalUnit.Deg),
                        [StandardTagFields.Dmx] = TagFieldValue.FromBytes(dmxUniverse),
                        ["goboSlot"] = TagFieldValue.FromText("Open"),
                    },
                },
            ],
            DateTimeOffset.FromUnixTimeMilliseconds(1797500000123));

        var txAliases = new TagAliasTable();
        var id1 = txAliases.Register("davinci1/SurroundBus");
        var rxAliases = new TagAliasTable();
        rxAliases.Bind(id1, "davinci1/SurroundBus");

        var bytes = TagFrameCborCodec.Encode(frame, txAliases);
        var decoded = TagFrameCborCodec.Decode(bytes, rxAliases);

        Assert.Equal(2, decoded.Entries.Count, "Decoded entry count");
        var e0 = decoded.Entries[0];
        Assert.Equal("davinci1/SurroundBus", e0.Tag, "Alias-resolved tag");
        Assert.Equal(77u, e0.Seq);
        Assert.Equal(TagIntent.State, e0.Intent);
        Assert.True(e0.TryGetField(StandardTagFields.Meter, out var dm), "Decoded meter field");
        Assert.Equal(AudioChannelLayout.Surround51, dm.MeterValue!.Layout);
        Assert.Equal(6, dm.MeterValue!.Channels.Length);
        Assert.Close(-18.5, dm.MeterValue.Channels[0].RmsDb, 0.02, "5.1 CH0 RMS centi-dB");
        Assert.Close(-12.0, dm.MeterValue.Channels[3].InputPeakDb, 0.02, "5.1 CH3 LFE inPeak centi-dB");
        Assert.True(e0.TryGetField(StandardTagFields.Vol, out var dv), "Decoded vol field");
        Assert.Equal(SignalUnit.Db, dv.Unit);
        Assert.Close(-6.5, dv.NumberValue, 0.01);
        Assert.True(e0.TryGetField("colorWheelGain", out var customVec), "Decoded custom vector field");
        Assert.Equal(4, customVec.VectorValue!.Length);

        var e1 = decoded.Entries[1];
        Assert.Equal("dmx1/head1", e1.Tag);
        Assert.Equal(TagIntent.Command, e1.Intent);
        Assert.True(e1.TryGetField(StandardTagFields.Dmx, out var ddmx), "Decoded dmx field");
        Assert.Equal(512, ddmx.BytesValue!.Length);
        Assert.Equal((byte)255, ddmx.BytesValue![0]);
        Assert.Equal((byte)128, ddmx.BytesValue![511]);
        Assert.True(e1.TryGetField("goboSlot", out var dgobo), "Decoded custom text field");
        Assert.Equal("Open", dgobo.TextValue);

        return Task.CompletedTask;
    }

    private static async Task Test3_EmptyTagSelectsFirstEntry()
    {
        await using var vu = new VuMeterNode();
        JsonElement lastWidget = default;
        var emitted = new List<FlowMessage>();

        await vu.InitializeAsync(new NodeContext(
            "vu1",
            "studio",
            "VU",
            new Dictionary<string, JsonElement>(), // empty tag filter
            (_, _, m, _) => { emitted.Add(m); return Task.CompletedTask; },
            _ => { },
            (_, _) => { },
            (_, st) => lastWidget = JsonSerializer.SerializeToElement(st)), default);

        await vu.StartAsync(default);

        var multiFrame = new TagFrame(
        [
            new TagEntry
            {
                Tag = "obs1/Primary",
                Seq = 1,
                Fields = new Dictionary<string, TagFieldValue>
                {
                    [StandardTagFields.Meter] = TagFieldValue.FromMeter(new AudioMeterReading([new AudioChannelMeter(-12f, -6f, -6f)], AudioChannelLayout.Mono)),
                },
            },
            new TagEntry
            {
                Tag = "obs1/Secondary",
                Seq = 1,
                Fields = new Dictionary<string, TagFieldValue>
                {
                    [StandardTagFields.Meter] = TagFieldValue.FromMeter(new AudioMeterReading([new AudioChannelMeter(-54f, -48f, -48f)], AudioChannelLayout.Mono)),
                },
            },
        ]);

        await vu.OnInputAsync("in", FlowMessage.FromFrame(multiFrame), default);

        Assert.Equal("obs1/Primary", lastWidget.GetProperty("tag").GetString(), "Empty filter must track Entries[0] only");
        Assert.Close(-6.0, lastWidget.GetProperty("db").GetDouble(), 0.2, "Must not overwrite Entries[0] level with Entries[1]");
        Assert.Equal(1, emitted.Count);
        Assert.Equal(1, emitted[0].Frame!.Entries.Count, "Output passes filtered 1-entry frame");
    }
}
