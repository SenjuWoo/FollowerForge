using System.Text.Json;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;
using FollowerForge.Domain;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// The CLI contract, run in-process through Program.Run with captured streams: the JSON envelope of
/// every command that needs no game install, exit codes, --help for every command, and the shape
/// of the errors that teach (bad option, missing file). Everything points at a temp folder and a
/// fixture catalogue, so it passes the same with or without Skyrim installed.
/// </summary>
[CollectionDefinition("cli", DisableParallelization = true)]
public sealed class CliCollection;

[Collection("cli")]
public sealed class CliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ff-cli-").FullName;
    private readonly string _db;
    private readonly string _profile;

    public CliTests()
    {
        _db = CliFixture.CreateCatalogue(Path.Combine(_dir, "catalog.db"));
        _profile = Path.Combine(_dir, "aria.json");
        ProfileIo.Save(_profile, CharacterTemplates.New("Aria", CharacterArchetype.Mage, female: true));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string P(string name) => Path.Combine(_dir, name);

    public static (int Exit, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = FollowerForge.Cli.Program.Run(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>Exactly one JSON document with exactly the envelope's fields, and nothing on stderr.</summary>
    public static JsonElement Envelope(string stdout, string stderr, string command)
    {
        Assert.Equal("", stderr);
        using var doc = JsonDocument.Parse(stdout); // throws on trailing content: one document only
        var root = doc.RootElement.Clone();
        Assert.Equal(new[] { "ok", "command", "version", "data", "findings", "error" },
            root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(command, root.GetProperty("command").GetString());
        Assert.Equal(AppVersion.Current, root.GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Array, root.GetProperty("findings").ValueKind);
        var ok = root.GetProperty("ok").GetBoolean();
        var error = root.GetProperty("error");
        Assert.Equal(ok, error.ValueKind == JsonValueKind.Null);
        if (!ok)
        {
            Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("code").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
        }
        foreach (var f in root.GetProperty("findings").EnumerateArray())
            Assert.Contains(f.GetProperty("severity").GetString(), new[] { "info", "warning", "error" });
        return root;
    }

    public static IEnumerable<TheoryDataRow<string>> CommandNames() =>
        CommandTable.All.Select(c => new TheoryDataRow<string>(c.Name));

    [Theory]
    [MemberData(nameof(CommandNames))]
    public void EveryCommand_Help_ExitsZeroWithUsageOnStdout(string command)
    {
        var (exit, stdout, stderr) = Run([.. command.Split(' '), "--help"]);
        Assert.Equal(0, exit);
        Assert.Equal("", stderr);
        Assert.Contains($"Usage: fforge {command}", stdout);
        Assert.Contains("Exit codes:", stdout);

        var (jsonExit, json, jsonErr) = Run([.. command.Split(' '), "--help", "--json"]);
        Assert.Equal(0, jsonExit);
        var envelope = Envelope(json, jsonErr, command);
        Assert.Equal(command, envelope.GetProperty("data").GetProperty("name").GetString());
    }

    [Theory]
    [MemberData(nameof(CommandNames))]
    public void EveryCommand_UnknownOption_IsAUsageErrorWithAnExample(string command)
    {
        var (exit, stdout, stderr) = Run([.. command.Split(' '), "--definitely-not-an-option", "--json"]);
        Assert.Equal(ExitCodes.Usage, exit);
        var error = Envelope(stdout, stderr, command).GetProperty("error");
        Assert.Equal("unknown-option", error.GetProperty("code").GetString());
        Assert.Contains("--definitely-not-an-option", error.GetProperty("message").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("hint").GetString()));

        // Human mode: the same error as a block on stderr, nothing on stdout.
        var (humanExit, humanOut, humanErr) = Run([.. command.Split(' '), "--definitely-not-an-option"]);
        Assert.Equal(ExitCodes.Usage, humanExit);
        Assert.Equal("", humanOut);
        Assert.StartsWith("error[unknown-option]:", humanErr);
    }

    [Fact]
    public void Typo_SuggestsTheNearestCommandAndOption()
    {
        var (exit, _, err) = Run("bulid");
        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Contains("Did you mean 'build'?", err);

        var (exit2, out2, err2) = Run("build", "--zipp", "--json");
        Assert.Equal(ExitCodes.Usage, exit2);
        var error = Envelope(out2, err2, "build").GetProperty("error");
        Assert.Contains("--zip", error.GetProperty("hint").GetString());
        Assert.Contains("--zip", error.GetProperty("example").GetString());

        var (exit3, _, err3) = Run("character", "nwe");
        Assert.Equal(ExitCodes.Usage, exit3);
        Assert.Contains("character new", err3);
    }

    [Fact]
    public void MissingFile_SaysWhereItLookedAndShowsAWorkingCall()
    {
        var missing = P("nope.json");
        var (exit, stdout, stderr) = Run("build", "--profile", missing, "--json");
        Assert.Equal(ExitCodes.Usage, exit);
        var error = Envelope(stdout, stderr, "build").GetProperty("error");
        Assert.Equal("file-not-found", error.GetProperty("code").GetString());
        Assert.Contains(missing, error.GetProperty("message").GetString());
        Assert.Contains(_dir, error.GetProperty("hint").GetString());
        Assert.StartsWith("fforge build --profile", error.GetProperty("example").GetString());
    }

    [Fact]
    public void BareInvocation_PrintsUsageAndExits2_HelpExits0()
    {
        Assert.Equal(ExitCodes.Usage, Run().Exit);
        var (exit, stdout, _) = Run("--help");
        Assert.Equal(0, exit);
        foreach (var c in CommandTable.All.Where(c => !c.Hidden)) Assert.Contains(c.Name, stdout);
        Assert.Equal(0, Run("help", "character", "new").Exit);
    }

    /// <summary>One row per command (or failure path) that needs no game install.</summary>
    public static IEnumerable<TheoryDataRow<string, int>> Cases() =>
    [
        new("help", 0),
        new("capabilities", 0),
        new("schema profile", 0),
        new("schema location-library", 0),
        new("schema manifest", 0),
        new("sample-profile --out {dir}/sample.json", 0),
        new("character new --name Lydia --archetype warrior --male --out {dir}/lydia.json", 0),
        new("character validate --file {profile} --db {db} --library {dir}/none.json", 0),
        new("character validate --file {profile} --db {dir}/none.db --library {dir}/none.json", 0),
        new("character build --profile {dir}/none.json", 2),
        new("lines export --file {profile} --out {dir}/lines.csv", 0),
        new("lines export --file {profile} --format json", 0),
        new("search --db {db} --text NordRace", 0),
        new("search --db {db} --editor-id NordRace", 0),
        new("search --db {db} --type bogus", 2),
        new("search --db {dir}/none.db", 4),
        new("inspect --db {db} --formkey 013746:Skyrim.esm", 0),
        new("inspect --db {db} --formkey NordRace", 2),
        new("inspect --db {db} --formkey FFFFFF:Skyrim.esm", 4),
        new("races --db {db}", 0),
        new("assets --db {db} --path meshes\\nothing.nif", 1),
        new("hubs --db {db}", 0),
        new("list --builds {dir}", 0),
        new("rebuild --builds {dir}/empty", 4),
        new("pack --out {dir}/x.txt --builds {dir}", 2),
        new("verify --plugin {dir}/none.esp", 2),
        new("repair --plugin {dir}/none.esp", 2),
        new("build --profile {dir}/none.json", 2),
        new("batch --profiles {dir}/none", 2),
        new("locations --file {dir}/none.json", 4),
        new("voices --xvasynth {dir}/no-xvasynth", 1),
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Command_JsonEnvelope_AndExitCode(string line, int expectedExit)
    {
        Directory.CreateDirectory(P("empty"));
        var args = Tokens(line.Replace("{dir}", _dir).Replace("{db}", _db).Replace("{profile}", _profile));
        var spec = CliHost.Resolve(args).Spec!;
        var (exit, stdout, stderr) = Run([.. args, "--json"]);
        Assert.True(expectedExit == exit, $"{line}: exit {exit}, expected {expectedExit}. stdout: {stdout}");
        var envelope = Envelope(stdout, stderr, spec.Name);
        Assert.Equal(ExitCodes.IsSuccess(exit), envelope.GetProperty("ok").GetBoolean());
        // Every exit code a command returns is documented for it.
        Assert.Contains(HelpText.ExitCodesOf(spec), e => e.Code == exit);
        if (exit == 0) Assert.NotEqual(JsonValueKind.Null, envelope.GetProperty("data").ValueKind);
    }

    [Fact]
    public void JsonData_IsTyped_CamelCase_AndComplete()
    {
        var (_, stdout, stderr) = Run("search", "--db", _db, "--type", "Race", "--limit", "1", "--json");
        var data = Envelope(stdout, stderr, "search").GetProperty("data");
        Assert.True(data.GetProperty("total").GetInt32() >= 1);
        var record = data.GetProperty("records")[0];
        Assert.Equal("Race", record.GetProperty("type").GetString()); // enum as its name
        foreach (var field in new[] { "formKey", "editorId", "displayName", "sourcePlugin", "winningPlugin", "requiredMasters", "detail" })
            Assert.True(record.TryGetProperty(field, out _), field);

        var (_, caps, capsErr) = Run("capabilities", "--json");
        var capabilities = Envelope(caps, capsErr, "capabilities").GetProperty("data");
        Assert.Equal(CommandTable.All.Count(c => !c.Hidden), capabilities.GetProperty("commands").GetArrayLength());
        Assert.Equal(ExitCodes.All.Count, capabilities.GetProperty("exitCodes").GetArrayLength());
        Assert.Equal(Enum.GetValues<IndexedRecordType>().Length, capabilities.GetProperty("recordTypes").GetArrayLength());
        Assert.Equal(12, capabilities.GetProperty("profileSchemaVersion").GetString()!.Length);
        // An agent reads the short listing first: it stays small, and --full still carries every option.
        Assert.InRange(caps.Length, 1, 8 * 1024);
        var (_, full, fullErr) = Run("capabilities", "--full", "--json");
        var build = Envelope(full, fullErr, "capabilities").GetProperty("data").GetProperty("commands").EnumerateArray()
            .Single(c => c.GetProperty("name").GetString() == "build");
        Assert.Contains(build.GetProperty("options").EnumerateArray(), o => o.GetProperty("name").GetString() == "zip");
    }

    [Fact]
    public void Schema_IsGeneratedFromTheProfileType()
    {
        var (exit, stdout, _) = Run("schema", "profile");
        Assert.Equal(0, exit);
        using var schema = JsonDocument.Parse(stdout);
        var properties = schema.RootElement.GetProperty("properties");
        foreach (var member in ProfileWalker.Members(typeof(FollowerProfile)))
            Assert.True(properties.TryGetProperty(member.JsonName, out _), member.JsonName);

        // What each property does comes from the doc comments: a property's, a record parameter's, an enum's values.
        string Described(string pointer)
        {
            var node = schema.RootElement;
            foreach (var name in pointer.Split('/'))
                node = (node.TryGetProperty("items", out var item) ? item : node).GetProperty("properties").GetProperty(name);
            return node.GetProperty("description").GetString()!;
        }
        Assert.Contains("vampire form", Described("IsVampire"));
        Assert.Contains("edid:EditorID", Described("Race/FormKey"));
        Assert.Contains("PlayerTopic: A topic the player picks", Described("Dialogue/Lines/Trigger"));
    }

    [Fact]
    public void CharacterNew_ThenValidate_RoundTrips_AndRefusesToOverwrite()
    {
        foreach (var archetype in Enum.GetNames<CharacterArchetype>())
        {
            var file = P($"{archetype}.json");
            Assert.Equal(0, Run("character", "new", "--name", $"Test {archetype}", "--archetype", archetype.ToLowerInvariant(), "--out", file).Exit);
            var (exit, stdout, stderr) = Run("character", "validate", "--file", file, "--db", _db, "--library", P("none.json"), "--json");
            var data = Envelope(stdout, stderr, "character validate").GetProperty("data");
            Assert.True(exit == 0, $"{archetype}: {data}");
            Assert.Equal(0, data.GetProperty("failures").GetArrayLength());
        }
        var (again, _, err) = Run("character", "new", "--name", "Test Mage", "--out", P("Mage.json"));
        Assert.Equal(ExitCodes.Usage, again);
        Assert.Contains("--force", err);
    }

    [Fact]
    public void CharacterValidate_ReportsPointersCodesAndFixes()
    {
        var profile = CharacterTemplates.New("Bad", CharacterArchetype.Warrior, female: true) with
        {
            Class = new RecordRef("013746:Skyrim.esm"),          // a race, not a class
            Outfit = new RecordRef("FarmClothesOutfit"),         // not a FormKey
            VoiceType = new RecordRef("edid:FemaleEvenTonedd"),  // typo
            PluginName = "Bad?.esm",
        };
        var file = P("bad.json");
        ProfileIo.Save(file, profile);
        var (exit, stdout, stderr) = Run("character", "validate", "--file", file, "--db", _db, "--library", P("none.json"), "--json");
        Assert.Equal(ExitCodes.GateFailed, exit);
        var root = Envelope(stdout, stderr, "character validate");
        var failures = root.GetProperty("data").GetProperty("failures").EnumerateArray()
            .ToDictionary(f => f.GetProperty("path").GetString()!, f => f);
        Assert.Equal("reference-wrong-type", failures["/Class/FormKey"].GetProperty("code").GetString());
        Assert.Equal("formkey-malformed", failures["/Outfit/FormKey"].GetProperty("code").GetString());
        Assert.Contains("fforge search", failures["/Outfit/FormKey"].GetProperty("fix").GetString());
        Assert.Equal("reference-unresolved", failures["/VoiceType/FormKey"].GetProperty("code").GetString());
        Assert.Contains("FemaleEvenToned", failures["/VoiceType/FormKey"].GetProperty("message").GetString());
        Assert.Equal("plugin-name-invalid", failures["/PluginName"].GetProperty("code").GetString());
        Assert.Equal("validation-failed", root.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void EditorIdReferences_WithoutCatalogue_Exit4WithTheFix()
    {
        var file = P("edid.json");
        ProfileIo.Save(file, CharacterTemplates.New("E", CharacterArchetype.Archer, true) with { Race = new RecordRef("edid:NordRace") });
        foreach (var command in new[] { new[] { "build", "--profile" }, ["character", "validate", "--file"] })
        {
            var (exit, stdout, stderr) = Run([.. command, file, "--db", P("none.db"), "--json"]);
            Assert.Equal(ExitCodes.MissingPrerequisite, exit);
            var error = Envelope(stdout, stderr, string.Join(' ', command.Take(command.Length - 1))).GetProperty("error");
            Assert.Equal("catalogue-missing", error.GetProperty("code").GetString());
            Assert.Contains("fforge index", error.GetProperty("example").GetString());
        }
    }

    [Fact]
    public void LinesExportImport_ThroughTheCli_IsLossless()
    {
        var csv = P("lines.csv");
        Assert.Equal(0, Run("lines", "export", "--file", _profile, "--out", csv).Exit);
        var copy = P("copy.json");
        Assert.Equal(0, Run("lines", "import", "--file", _profile, "--from", csv, "--out", copy).Exit);
        Assert.Equal(File.ReadAllText(_profile), File.ReadAllText(copy));
    }

    [Fact]
    public void EnvJsonFileValue_StillWritesTheLegacyReport_AndOtherCommandsTreatJsonAsAFlag()
    {
        // `--json` takes a value only on env; elsewhere the token after it stays a positional.
        var (exit, stdout, stderr) = Run("schema", "--json", "manifest");
        Assert.Equal(0, exit);
        Assert.Equal("manifest", Envelope(stdout, stderr, "schema").GetProperty("data").GetProperty("name").GetString());
        var spec = CommandTable.All.Single(c => c.Name == "env");
        Assert.Equal(OptionArity.OptionalValue, spec.Option("json")!.Arity);
        Assert.NotNull(spec.Option("out-json"));
    }

    [Fact]
    public void Doctor_HasTheDocumentedShape_WhateverThisMachineHas()
    {
        var (exit, stdout, stderr) = Run("doctor", "--db", P("none.db"), "--xvasynth", P("no-xvasynth"), "--json");
        Assert.Contains(exit, new[] { 0, 4 });
        var data = Envelope(stdout, stderr, "doctor").GetProperty("data");
        var checks = data.GetProperty("checks").EnumerateArray().ToList();
        Assert.Contains(checks, c => c.GetProperty("name").GetString() == "sqlite" && c.GetProperty("status").GetString() == "ok");
        Assert.Contains(checks, c => c.GetProperty("name").GetString() == "niflycpp" && c.GetProperty("status").GetString() == "ok");
        Assert.Contains(checks, c => c.GetProperty("name").GetString() == "xvasynth" && c.GetProperty("status").GetString() == "optional-missing");
        Assert.Contains(checks, c => c.GetProperty("name").GetString() == "catalogue" && c.GetProperty("status").GetString() == "fail");
        foreach (var c in checks)
        {
            Assert.Contains(c.GetProperty("status").GetString(), new[] { "ok", "warn", "fail", "optional-missing" });
            if (c.GetProperty("status").GetString() == "fail")
                Assert.False(string.IsNullOrWhiteSpace(c.GetProperty("fix").GetString()));
        }
        Assert.True(data.GetProperty("embeddedScripts").GetArrayLength() >= 4);
    }

    [Fact]
    public void DocsCli_ListsEveryCommand()
    {
        var doc = File.ReadAllText(Path.Combine(CliFixture.RepositoryRoot(), "docs", "CLI.md"));
        foreach (var c in CommandTable.All.Where(c => !c.Hidden))
            Assert.True(doc.Contains($"`{c.Name}`", StringComparison.Ordinal), $"docs/CLI.md does not document '{c.Name}'");

        // The reference half is generated; a stale copy means options or exit codes drifted.
        var generated = HelpText.Markdown().ReplaceLineEndings("\n").Trim();
        Assert.True(doc.ReplaceLineEndings("\n").Contains(generated, StringComparison.Ordinal),
            "docs/CLI.md is out of date: regenerate the reference with 'fforge help --markdown'.");
    }

    /// <summary>Splits a test line on spaces; no case needs quoting.</summary>
    private static string[] Tokens(string line) => line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>Shared fixtures: a catalogue that knows every record the templates use.</summary>
public static class CliFixture
{
    public static string CreateCatalogue(string path)
    {
        var records = new Dictionary<string, IndexedRecord>(StringComparer.OrdinalIgnoreCase);
        void Add(string formKey, IndexedRecordType type, string? editorId)
        {
            var plugin = formKey.Split(':')[1];
            records[formKey + type] = new IndexedRecord
            {
                FormKey = formKey, Type = type, EditorId = editorId, DisplayName = editorId,
                SourcePlugin = plugin, WinningPlugin = plugin, RequiredMasters = [],
            };
        }

        // Every reference the templates write, typed by the field it sits in.
        foreach (var archetype in Enum.GetValues<CharacterArchetype>())
        foreach (var female in new[] { true, false })
        foreach (var (_, refPath, reference) in ProfileReferenceResolver.References(CharacterTemplates.New("X", archetype, female)))
        {
            var type = ProfileReferenceTypes.For(refPath)![0];
            if (refPath == "InventoryItems[]")
                type = reference.FormKey switch
                {
                    "03EADD:Skyrim.esm" => IndexedRecordType.Ingestible,
                    "00000A:Skyrim.esm" => IndexedRecordType.MiscItem,
                    _ => IndexedRecordType.Weapon,
                };
            Add(reference.FormKey, type, null);
        }
        // Named records for edid: resolution.
        Add("013746:Skyrim.esm", IndexedRecordType.Race, "NordRace");
        Add("013744:Skyrim.esm", IndexedRecordType.Race, "ImperialRace");
        Add("013ADD:Skyrim.esm", IndexedRecordType.VoiceType, "FemaleEvenToned");
        Add("013AD2:Skyrim.esm", IndexedRecordType.VoiceType, "MaleEvenToned");
        Add("02DD2A:Skyrim.esm", IndexedRecordType.Spell, "MAG_Sparks");
        Add("000801:ModA.esp", IndexedRecordType.Race, "DupRace");
        Add("000802:ModB.esp", IndexedRecordType.Race, "DupRace");

        using var db = new CatalogDb(path, new LoggerConfiguration().CreateLogger());
        db.ReplaceRecords(records.Values);
        return path;
    }

    /// <summary>Walks up from the test binaries to the repository root (the folder holding src and docs).</summary>
    public static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "FollowerForge.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }
}
