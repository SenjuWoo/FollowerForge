using System.Text.Json;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// The authoring engine behind `character validate`, `build` with edid: references and `lines`:
/// reference-type map completeness, EditorID resolution, profile reading and the dialogue table.
/// </summary>
[Collection("cli")]
public sealed class CliAuthoringTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ff-author-").FullName;
    private readonly CatalogDb _catalog;

    public CliAuthoringTests()
    {
        var path = CliFixture.CreateCatalogue(Path.Combine(_dir, "catalog.db"));
        _catalog = new CatalogDb(path, new LoggerConfiguration().CreateLogger());
    }

    public void Dispose()
    {
        _catalog.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Every RecordRef field of the profile, at any depth and inside lists, has an expected record
    /// type. A field added by another package fails here until someone says what it points at.
    /// </summary>
    [Fact]
    public void EveryRecordRefField_HasAnExpectedType()
    {
        var paths = ProfileReferenceTypes.AllReferencePaths();
        Assert.Contains("Race", paths);
        Assert.Contains("Behavior.OtherRelationships[].Npc", paths);
        Assert.Contains("Dialogue.Lines[].Context.LocationKeyword", paths);
        var missing = paths.Where(p => ProfileReferenceTypes.For(p) is null).ToList();
        Assert.True(missing.Count == 0,
            "Add these RecordRef paths to ProfileReferenceTypes.Expected: " + string.Join(", ", missing));
        var stale = ProfileReferenceTypes.Expected.Keys.Except(paths).ToList();
        Assert.True(stale.Count == 0, "ProfileReferenceTypes.Expected names paths the profile no longer has: " + string.Join(", ", stale));
    }

    [Fact]
    public void Walker_FindsReferencesInNestedLists_WithJsonPointers()
    {
        var profile = CharacterTemplates.New("W", CharacterArchetype.Mage, true) with
        {
            Behavior = new BehaviorSpec { OtherRelationships = [new NpcRelationship { Npc = new RecordRef("edid:Someone") }] },
        };
        var refs = ProfileReferenceResolver.References(profile).ToList();
        Assert.Contains(refs, r => r.Pointer == "/Behavior/OtherRelationships/0/Npc" && r.Path == "Behavior.OtherRelationships[].Npc");
        Assert.Contains(refs, r => r.Pointer == "/Spells/0" && r.Path == "Spells[]");
        Assert.True(ProfileReferenceResolver.HasEditorIdReferences(profile));
    }

    [Fact]
    public void Resolver_RewritesEditorIds_AndExplainsWhatItCannot()
    {
        var profile = CharacterTemplates.New("R", CharacterArchetype.Warrior, true) with
        {
            Race = new RecordRef("edid:nordrace"),                       // case-insensitive
            VoiceType = new RecordRef("edid:FemaleEvenToned@Skyrim.esm"), // plugin-qualified
            Spells = [new RecordRef("edid:MAG_Sparks")],
        };
        var ok = new ProfileReferenceResolver(_catalog).Resolve(profile);
        Assert.True(ok.Success, string.Join("; ", ok.Problems.Select(p => p.Message)));
        Assert.Equal("013746:Skyrim.esm", ok.Profile.Race.FormKey);
        Assert.Equal("013ADD:Skyrim.esm", ok.Profile.VoiceType.FormKey);
        Assert.Equal("02DD2A:Skyrim.esm", ok.Profile.Spells[0].FormKey);
        Assert.Equal(3, ok.Resolved.Count);
        Assert.Equal(profile.Name, ok.Profile.Name);

        var bad = new ProfileReferenceResolver(_catalog).Resolve(profile with
        {
            Race = new RecordRef("edid:DupRace"),
            VoiceType = new RecordRef("edid:FemaleEvenTond"),
            Class = new RecordRef("edid:NordRace"), // a race where a class belongs: no Class by that name
        });
        var byPointer = bad.Problems.ToDictionary(p => p.Pointer);
        Assert.Equal("reference-ambiguous", byPointer["/Race"].Code);
        Assert.Equal(2, byPointer["/Race"].Candidates.Count);
        Assert.Contains("@ModA.esp", byPointer["/Race"].Fix);
        Assert.Equal("reference-unresolved", byPointer["/VoiceType"].Code);
        Assert.Contains("FemaleEvenToned", byPointer["/VoiceType"].Candidates);
        Assert.Contains("fforge search --type VoiceType", byPointer["/VoiceType"].Fix);
        Assert.Equal("reference-unresolved", byPointer["/Class"].Code);

        var qualified = new ProfileReferenceResolver(_catalog).Resolve(profile with { Race = new RecordRef("edid:DupRace@ModB.esp") });
        Assert.Equal("000802:ModB.esp", qualified.Profile.Race.FormKey);
    }

    [Fact]
    public void Reader_LocatesJsonErrors_AndCatchesIgnoredNames()
    {
        var broken = ProfileReader.Read("{\n  \"Name\": \"A\",\n  \"Female\": \"yes\"\n}");
        Assert.NotNull(broken.Error);
        Assert.Equal("/Female", broken.Error!.Path);
        Assert.Contains("line 3", broken.Error.Message);

        var incomplete = ProfileReader.Read("{\"Name\": \"A\"}");
        Assert.Equal("required-missing", incomplete.Error!.Code);

        var json = JsonSerializer.Serialize(CharacterTemplates.Sample(), ProfileIo.Options)
            .Replace("\"Protected\"", "\"protected\"").Replace("\"Female\"", "\"Femal\"");
        var read = ProfileReader.Read(json);
        Assert.Null(read.Error);
        Assert.Contains(read.UnknownProperties, u => u.Path == "/protected" && u.Fix.Contains("Did you mean 'Protected'?"));
        Assert.Contains(read.UnknownProperties, u => u.Path == "/Femal" && u.Fix.Contains("Did you mean 'Female'?"));

        // A profile FollowerForge saved (computed values such as IsUsable included) reads clean.
        var saved = ProfileReader.Read(JsonSerializer.Serialize(CharacterTemplates.New("S", CharacterArchetype.Healer, false), ProfileIo.Options));
        Assert.Empty(saved.UnknownProperties);
    }

    [Fact]
    public void Linter_ChecksDialogueAndPlacement()
    {
        var lines = new List<DialogueLine>
        {
            new() { Text = "", Trigger = DialogueTrigger.Hello },
            new() { Text = "Ask me.", Trigger = DialogueTrigger.PlayerTopic },
            new() { Text = new string('a', ProfileLinter.MaxLineLength + 1) },
        };
        var profile = CharacterTemplates.New("L", CharacterArchetype.Rogue, true) with
        {
            Dialogue = new DialogueSpec { Lines = lines, Synthesize = false },
            Placement = new PlacementSpec { LocationId = "nowhere-000000" },
        };
        var library = new LocationLibrary
        {
            GeneratedAtUtc = "2026-01-01", ScannedPlugins = 1,
            Locations = [new SpawnLocation { Id = "the-bannered-mare-01605e", Name = "The Bannered Mare", Kind = LocationKind.Interior, CellFormKey = "01605E:Skyrim.esm", RequiredPlugin = "Skyrim.esm" }],
        };
        var report = new ProfileLinter(_catalog, library, voices: null).Lint(JsonSerializer.Serialize(profile, ProfileIo.Options));
        Assert.Contains(report.Failures, f => f.Code == "line-empty" && f.Path == "/Dialogue/Lines/0/Text");
        Assert.Contains(report.Failures, f => f.Code == "topic-without-prompt" && f.Path == "/Dialogue/Lines/1/Prompt");
        Assert.Contains(report.Warnings, w => w.Code == "line-too-long" && w.Path == "/Dialogue/Lines/2/Text");
        Assert.Contains(report.Failures, f => f.Code == "location-unknown" && f.Fix.Contains("fforge locations --text nowhere"));

        // Synthesis requested without xVASynth fails the build, so validation says so up front.
        var voiced = new ProfileLinter(_catalog, library, voices: null).Lint(JsonSerializer.Serialize(
            profile with { Dialogue = new DialogueSpec { Lines = [new DialogueLine { Text = "Hi." }], Synthesize = true } }, ProfileIo.Options));
        Assert.Contains(voiced.Failures, f => f.Code == "voice-synthesis-unavailable");
    }

    [Fact]
    public void Linter_SeparatesMissingPluginsFromMissingRecords()
    {
        var profile = CharacterTemplates.New("M", CharacterArchetype.Archer, true) with
        {
            SkinArmor = new RecordRef("000D62:NotInstalled.esp"),
            Outfit = new RecordRef("ABCDEF:Skyrim.esm"),
        };
        var report = new ProfileLinter(_catalog, null, null).Lint(JsonSerializer.Serialize(profile, ProfileIo.Options));
        Assert.Contains(report.Failures, f => f.Path == "/SkinArmor/FormKey" && f.Code == "master-not-in-load-order");
        Assert.Contains(report.Failures, f => f.Path == "/Outfit/FormKey" && f.Code == "reference-not-found");
    }

    /// <summary>Export, then import, gives back exactly the profile: every field of a line survives.</summary>
    [Theory]
    [InlineData("csv")]
    [InlineData("json")]
    public void DialogueTable_RoundTripIsLossless(string format)
    {
        var lines = new List<DialogueLine>
        {
            new() { Text = "Commas, \"quotes\" and\na line break.", Trigger = DialogueTrigger.Idle, Emotion = LineEmotion.Puzzled, EmotionValue = 80 },
            new() { Text = "Who goes there?", Trigger = DialogueTrigger.PlayerTopic, Prompt = "Tell me, friend: who are you?" },
            new()
            {
                Text = "Damp in here.", Trigger = DialogueTrigger.Idle,
                Context = new LineContext { LocationKeyword = new RecordRef("0130DB:Skyrim.esm"), Time = TimeOfDay.Night },
            },
            new() { Text = "  Leading and trailing spaces  ", Trigger = DialogueTrigger.Hurt, Emotion = LineEmotion.Anger, EmotionValue = 0 },
        };
        var profile = CharacterTemplates.New("T", CharacterArchetype.Spellsword, true) with
        {
            Dialogue = new DialogueSpec { Lines = lines, Synthesize = false },
        };

        var rows = DialogueTable.Export(profile, DialogueTable.DefaultList, out var columns);
        Assert.Equal(["trigger", "text", "prompt", "emotion", "emotionValue"], columns.Take(5).Select(c => c.Name));
        Assert.Contains(columns, c => c.Name == "context.locationKeyword");
        var text = format == "csv" ? DialogueTable.ToCsv(columns, rows) : DialogueTable.ToJson(rows);
        var parsed = format == "csv" ? DialogueTable.FromCsv(text) : DialogueTable.FromJson(text);

        var problems = new List<DialogueTableProblem>();
        var ignored = new List<string>();
        var back = DialogueTable.Import(CharacterTemplates.New("T", CharacterArchetype.Spellsword, true), DialogueTable.DefaultList,
            parsed, append: false, problems, ignored);
        Assert.Empty(problems);
        Assert.Empty(ignored);
        Assert.Equal(JsonSerializer.Serialize(profile with { Dialogue = profile.Dialogue with { Synthesize = back!.Dialogue.Synthesize } }, ProfileIo.Options),
            JsonSerializer.Serialize(back, ProfileIo.Options));
    }

    [Fact]
    public void DialogueTable_ReportsBadRowsAndAppends()
    {
        var profile = CharacterTemplates.New("A", CharacterArchetype.Healer, true);
        var problems = new List<DialogueTableProblem>();
        var rows = DialogueTable.FromCsv("trigger,text,emotionValue,mood\r\nHello,Hi there,50,x\r\nNotATrigger,Oops,lots,y\r\n");
        Assert.Null(DialogueTable.Import(profile, DialogueTable.DefaultList, rows, false, problems, []));
        Assert.Contains(problems, p => p.Row == 2 && p.Column == "emotionValue");

        problems.Clear();
        var ignored = new List<string>();
        var appended = DialogueTable.Import(profile, DialogueTable.DefaultList,
            DialogueTable.FromCsv("trigger,text,mood\r\nGoodbye,Farewell,x\r\n"), append: true, problems, ignored);
        Assert.Empty(problems);
        Assert.Equal(["mood"], ignored);
        Assert.Equal(profile.Dialogue.Lines.Count + 1, appended!.Dialogue.Lines.Count);
        Assert.Equal("Farewell", appended.Dialogue.Lines[^1].Text);
    }
}
