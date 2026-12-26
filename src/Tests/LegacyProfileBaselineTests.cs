using System.Security.Cryptography;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.SkyrimRecords;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// Profiles written before the character-depth fields existed must keep compiling to the exact
/// same plugin bytes. The hashes below were captured on the 4.0.0 tree BEFORE any character,
/// commentary, affinity or journal code was added (commit 06cbdbb), so a new field that leaks a
/// record, a flag or a FormID into an old profile's plugin fails here.
///
/// The profiles go through ProfileIo JSON first, because "old JSON still loads and builds the
/// same" is the claim, not "old C# objects still compile the same".
/// </summary>
public sealed class LegacyProfileBaselineTests
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();

    private const string Head = """
        "Race": { "FormKey": "013746:Skyrim.esm" },
        "VoiceType": { "FormKey": "013ADD:Skyrim.esm" },
        "Class": { "FormKey": "013176:Skyrim.esm" },
        "Placement": { "Cell": { "FormKey": "01A270:Skyrim.esm" } },
        """;

    public static TheoryData<string, string, string> Legacy => new()
    {
        {
            "plain",
            $$"""{ "Name": "Plain One", "PluginName": "FF_PlainOne.esp", {{Head}} "Female": true }""",
            "CDD0B1F5FC22F74BBF0747A964B744C51A7D49379E90A8525FC2B9CE3C52F33D"
        },
        {
            "dialogue",
            $$"""
            { "Name": "Talker", "PluginName": "FF_Talker.esp", "EditorIdPrefix": "FFTalk", {{Head}}
              "Dialogue": { "Synthesize": false, "Lines": [
                { "Text": "Well met.", "Trigger": "Hello" },
                { "Text": "Hm?", "Trigger": "Hello", "Emotion": "Puzzled", "EmotionValue": 30 },
                { "Text": "Safe travels.", "Trigger": "Goodbye" },
                { "Text": "Caves. Again.", "Trigger": "Idle",
                  "Context": { "LocationKeyword": { "FormKey": "0130DB:Skyrim.esm" }, "Time": "Night" } },
                { "Text": "Nice day.", "Trigger": "Idle", "Context": { "Time": "Day" } },
                { "Text": "I grew up in Falkreath.", "Trigger": "PlayerTopic", "Prompt": "Where are you from?" },
                { "Text": "Somewhere cold.", "Trigger": "PlayerTopic", "Prompt": "Where are you from?" },
                { "Text": "Let's go.", "Trigger": "PlayerTopic", "Prompt": "Ready?" },
                { "Text": "Here they come!", "Trigger": "EnteringCombat" },
                { "Text": "Is that all?", "Trigger": "Taunt" },
                { "Text": "Ugh!", "Trigger": "Hurt" }
              ] } }
            """,
            // 4.1.1: one byte differs from 4.1.0, the EnteringCombat topic's category (Combat -> Detection).
            "7813901FECED0F4BDC1D37EB529F226D480A4290B04FEEC071549B4DA0074ACB"
        },
        {
            "evolution",
            $$"""
            { "Name": "Grower", "PluginName": "FF_Grower.esp", {{Head}}
              "Evolution": { "Enabled": true, "Phases": 3, "CombatsPerPhase": 10 },
              "Dialogue": { "Lines": [ { "Text": "Again?", "Trigger": "Idle" } ] } }
            """,
            "E58E209AE19CB2FE17B354BF440D2C00BB184B967C651941DF113002E0A09362"
        },
        {
            "loadout",
            $$"""
            { "Name": "Packed", "PluginName": "FF_Packed.esp", {{Head}} "Marriageable": true,
              "InventoryItems": [ { "FormKey": "012E46:Skyrim.esm" } ],
              "Ammo": [ { "FormKey": "01397F:Skyrim.esm", "Count": 50 } ],
              "Behavior": { "Relationship": "Friend",
                "OtherRelationships": [ { "Npc": { "FormKey": "0A2C8E:Skyrim.esm" }, "Rank": "Confidant" } ] } }
            """,
            "0176C5C13CC9156F7855AAF27651CB91F6284F53913B4AFE0412935C5D2699AB"
        },
    };

    [Theory]
    [MemberData(nameof(Legacy))]
    public void LegacyProfile_StillCompilesToTheSameBytes(string name, string json, string expected)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ff_legacy_{name}_{Guid.NewGuid():N}");
        try
        {
            var profile = System.Text.Json.JsonSerializer.Deserialize<FollowerProfile>(json, ProfileIo.Options)!;
            var compiled = new FollowerCompiler(Log).Compile(profile, location: null,
                voiceTypeEditorId: "FemaleEvenToned");
            var path = Path.Combine(dir, profile.PluginName);
            new PluginWriter(Log).Write(compiled.Mod, path);
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            Assert.True(expected == hash, $"{name}: expected {expected}, got {hash}");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
