using System.Text.Json;
using System.Text.Json.Nodes;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;

namespace FollowerForge.Tests;

/// <summary>
/// Bad input never slips through and never reaches exit 70: unknown property names, bad enum
/// values, profiles the build would choke on, and line tables that would wipe the lines. Each row
/// edits a fresh template profile, runs one command in-process and checks the exit code and the
/// reported problem (pointer, code, text). Needs no game: every case stops before discovery.
/// </summary>
[Collection("cli")]
public sealed class CliInputTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ff-input-").FullName;
    private readonly string _db;

    public CliInputTests() => _db = CliFixture.CreateCatalogue(Path.Combine(_dir, "catalog.db"));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Edits applied to the template profile's JSON, by case name.</summary>
    private static readonly Dictionary<string, Action<JsonObject>> Edits = new()
    {
        ["root-typo"] = p => p["Nmae"] = "x",
        ["required-renamed"] = p => { p["Nmae"] = p["Name"]!.DeepClone(); p.Remove("Name"); },
        ["nested-typo"] = p => Line(p, 0)["Context"]!["Weathr"] = "Rain",
        ["bad-trigger"] = p => Line(p, 0)["Trigger"] = "Helo",
        ["bad-time"] = p => Line(p, 1)["Context"]!["Time"] = "Midnight",
        ["bad-bool"] = p => p["Female"] = "yes",
        ["escaping-plugin"] = p => p["PluginName"] = "..\\..\\FF_Esc2.esp",
        ["topic-and-follow-up"] = p =>
        {
            Line(p, 0)["Trigger"] = "PlayerTopic";
            Line(p, 0).Remove("Prompt");
            Line(p, 0)["FollowUps"] = new JsonArray("nope");
        },
        ["typo-and-escaping-plugin"] = p => { p["Nmae"] = "x"; p["PluginName"] = "..\\FF_Esc.esp"; },
        ["null-record"] = p => p["Dialogue"] = null,
        ["null-reference"] = p => p["Race"] = null,
        ["null-list"] = p => p["Spells"] = null,
        ["null-item"] = p => p["Dialogue"]!["Lines"] = new JsonArray((JsonNode?)null),
    };

    private static JsonObject Line(JsonObject profile, int index) => profile["Dialogue"]!["Lines"]![index]!.AsObject();

    /// <param name="edit">Key into <see cref="Edits"/>.</param>
    /// <param name="command">Command line; {file} is the edited profile, {db} the fixture catalogue.</param>
    /// <param name="failure">"pointer code", one failure that must be reported (data.failures).</param>
    /// <param name="text">Text the failure's message or fix must contain.</param>
    public static IEnumerable<TheoryDataRow<string, string, int, string, string>> Cases() =>
    [
        new("root-typo", "character validate --file {file} --db {db}", 6, "/Nmae unknown-property", "Did you mean 'Name'?"),
        new("required-renamed", "character validate --file {file} --db {db}", 6, "/Nmae unknown-property", "Did you mean 'Name'?"),
        new("required-renamed", "character validate --file {file} --db {db}", 6, "/Name required-missing", "Name"),
        new("nested-typo", "character validate --file {file} --db {db}", 6, "/Dialogue/Lines/0/Context/Weathr unknown-property", "Did you mean 'Weather'?"),
        new("bad-trigger", "character validate --file {file} --db {db}", 6, "/Dialogue/Lines/0/Trigger bad-value", "Did you mean 'Hello'? Valid values: Hello, Goodbye"),
        new("bad-time", "character validate --file {file} --db {db}", 6, "/Dialogue/Lines/1/Context/Time bad-value", "'Midnight' is not a valid Time value"),
        new("bad-time", "character validate --file {file} --db {db}", 6, "/Dialogue/Lines/1/Context/Time bad-value", "Did you mean 'Night'?"),
        new("bad-bool", "character validate --file {file} --db {db}", 6, "/Female bad-value", "expected true or false"),
        new("escaping-plugin", "build --profile {file} --db {db}", 6, "/PluginName plugin-name-invalid", "plain file name"),
        new("escaping-plugin", "character build --profile {file} --db {db}", 6, "/PluginName plugin-name-invalid", "plain file name"),
        new("topic-and-follow-up", "build --profile {file} --db {db}", 6, "/Dialogue/Lines/0/Prompt topic-without-prompt", "Prompt"),
        new("topic-and-follow-up", "build --profile {file} --db {db}", 6, "/Dialogue/Lines/0/FollowUps/0 unknown-follow-up", "'nope'"),
        new("topic-and-follow-up", "batch --profiles {file} --db {db}", 6, "/Dialogue/Lines/0/Prompt topic-without-prompt", "Prompt"),
        new("bad-trigger", "build --profile {file} --db {db}", 6, "/Dialogue/Lines/0/Trigger bad-value", "Did you mean 'Hello'?"),
        // JSON null where the profile needs a value loaded as a null the builder dereferenced (exit 70).
        new("null-record", "character validate --file {file} --db {db}", 6, "/Dialogue null-value", "Dialogue cannot be null"),
        new("null-record", "build --profile {file} --db {db}", 6, "/Dialogue null-value", "Dialogue cannot be null"),
        new("null-reference", "build --profile {file} --db {db}", 6, "/Race null-value", "Race cannot be null"),
        new("null-list", "build --profile {file} --db {db}", 6, "/Spells null-value", "Spells cannot be null"),
        new("null-item", "build --profile {file} --db {db}", 6, "/Dialogue/Lines/0 null-value", "An item of Lines is null"),
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void BadProfile_IsReportedAtItsPointer_WithAFix(string edit, string command, int exit, string failure, string text)
    {
        var file = Write(edit);
        var args = command.Replace("{file}", file).Replace("{db}", _db).Split(' ');
        var spec = CliHost.Resolve(args).Spec!;
        var (code, stdout, stderr) = CliTests.Run([.. args, "--json"]);
        Assert.True(exit == code, $"{edit} / {command}: exit {code}, expected {exit}. {stdout}");
        var root = CliTests.Envelope(stdout, stderr, spec.Name);
        Assert.Contains(HelpText.ExitCodesOf(spec), e => e.Code == code);

        var failures = root.GetProperty("data").GetProperty("failures").EnumerateArray().ToList();
        var (pointer, issueCode) = (failure.Split(' ')[0], failure.Split(' ')[1]);
        var match = failures.FirstOrDefault(f => f.GetProperty("path").GetString() == pointer && f.GetProperty("code").GetString() == issueCode);
        Assert.True(match.ValueKind == JsonValueKind.Object, $"{edit}: no {issueCode} at {pointer} in {root.GetProperty("data")}");
        var said = match.GetProperty("message").GetString() + " " + match.GetProperty("fix").GetString();
        Assert.Contains(text, said);
        // Messages speak JSON, not C#: no namespaces or framework type names.
        foreach (var f in failures)
        {
            var all = f.GetProperty("message").GetString() + f.GetProperty("fix").GetString();
            Assert.DoesNotContain("FollowerForge.", all);
            Assert.DoesNotContain("System.", all);
        }
    }

    [Fact]
    public void Batch_ReportsAMisspeltProperty_AndNamesTheFile()
    {
        // The typo only exists in the file: it is gone from a profile that was loaded and written back.
        var file = Write("typo-and-escaping-plugin");
        var (code, stdout, stderr) = CliTests.Run("batch", "--profiles", Path.GetDirectoryName(file)!, "--db", _db, "--json");
        Assert.Equal(6, code);
        var root = CliTests.Envelope(stdout, stderr, "batch");
        Assert.Contains(root.GetProperty("findings").EnumerateArray(),
            f => f.GetProperty("code").GetString() == "unknown-property" && f.GetProperty("subject").GetString() == "/Nmae");
        Assert.Contains(Path.GetFileName(file), root.GetProperty("error").GetProperty("example").GetString());
    }

    [Fact]
    public void Build_OnlyWarnsAboutUnknownProperties_AndPrintsTheGateOnStderr()
    {
        var file = Write("typo-and-escaping-plugin");
        var (exit, stdout, stderr) = CliTests.Run("build", "--profile", file, "--db", _db, "--json");
        Assert.Equal(ExitCodes.GateFailed, exit);
        var root = CliTests.Envelope(stdout, stderr, "build");
        var data = root.GetProperty("data");
        Assert.Contains(data.GetProperty("warnings").EnumerateArray(), w => w.GetProperty("code").GetString() == "unknown-property");
        Assert.DoesNotContain(data.GetProperty("failures").EnumerateArray(), f => f.GetProperty("code").GetString() == "unknown-property");

        // Human mode: nothing on stdout (nothing was built); the failures and the verdict on stderr.
        var (humanExit, humanOut, humanErr) = CliTests.Run("build", "--profile", file, "--db", _db);
        Assert.Equal(ExitCodes.GateFailed, humanExit);
        Assert.Equal("", humanOut);
        Assert.Contains("FAIL plugin-name-invalid at /PluginName", humanErr);
        Assert.Contains("warning[unknown-property] /Nmae", humanErr);
        Assert.Contains("error[validation-failed]", humanErr);
    }

    [Fact]
    public void HumanMode_LogLinesGoToStderr_StdoutKeepsOnlyTheResult()
    {
        // Resolving an edid: reference logs one line; discovery then stops hard on an MO2 instance
        // folder without ModOrganizer.ini, whatever this machine has installed.
        var node = Template();
        node["Race"] = new JsonObject { ["FormKey"] = "edid:NordRace", ["Count"] = 1 };
        var file = Path.Combine(_dir, "edid.json");
        File.WriteAllText(file, node.ToJsonString());
        var noMo2 = Directory.CreateDirectory(Path.Combine(_dir, "no-mo2")).FullName;
        var (exit, stdout, stderr) = CliTests.Run("build", "--profile", file, "--db", _db,
            "--mo2-instance", noMo2, "--out", Path.Combine(_dir, "ws"));
        Assert.Equal(ExitCodes.MissingPrerequisite, exit);
        Assert.DoesNotContain("[INF]", stdout);
        Assert.Contains("[INF] Resolved edid:NordRace", stderr);
    }

    /// <param name="table">CSV text (header + rows).</param>
    /// <param name="extra">Extra options.</param>
    /// <param name="exit">Expected exit code.</param>
    /// <param name="expect">An error code (exit != 0) or "backup" (the in-place import kept the old file).</param>
    public static IEnumerable<TheoryDataRow<string, string, int, string>> ImportCases() =>
    [
        new("trigger,text\r\n", "", 2, "table-empty"),
        new("", "", 2, "table-empty"),
        new("trigger,text\r\n", "--append", 2, "table-empty"),
        new("trigger,text\r\n", "--allow-empty", 0, "backup"),
        new("trigger,text\r\nHello,Hi there\r\n", "", 0, "backup"),
        new("trigger,text,context.time\r\nHello,Hi there,Midnight\r\n", "", 6, "rows-invalid"),
        new("trigger,text\r\nHelo,Hi there\r\n", "", 6, "rows-invalid"),
        new("trigger,text,emotionValue\r\nHello,Hi there,lots\r\n", "", 6, "rows-invalid"),
        // JSON tables (written to a .json file): the same checks.
        new("[]", "", 2, "table-empty"),
        new("[{\"trigger\":\"Hello\",\"text\":\"Hi there\",\"context.time\":\"Midnight\"}]", "", 6, "rows-invalid"),
        new("[{\"trigger\":\"Hello\",\"text\":\"Hi there\"}]", "", 0, "backup"),
    ];

    [Theory]
    [MemberData(nameof(ImportCases))]
    public void LinesImport_RefusesEmptyAndBadTables_AndKeepsABackup(string table, string extra, int exit, string expect)
    {
        var file = Write(null);
        var before = File.ReadAllText(file);
        var csv = Path.Combine(_dir, table.StartsWith('[') ? "table.json" : "table.csv");
        File.WriteAllText(csv, table);
        string[] args = ["lines", "import", "--file", file, "--from", csv, .. extra.Split(' ', StringSplitOptions.RemoveEmptyEntries), "--json"];
        var (code, stdout, stderr) = CliTests.Run(args);
        Assert.True(exit == code, $"{table} {extra}: exit {code}, expected {exit}. {stdout}");
        var root = CliTests.Envelope(stdout, stderr, "lines import");
        if (exit != 0)
        {
            var error = root.GetProperty("error");
            Assert.Equal(expect, error.GetProperty("code").GetString());
            Assert.Equal(before, File.ReadAllText(file));
            Assert.False(File.Exists(file + ".bak"));
            Assert.DoesNotContain("FollowerForge.", error.GetProperty("message").GetString());
            Assert.DoesNotContain("Int32", error.GetProperty("message").GetString());
            if (table.Contains("Midnight"))
            {
                var problem = root.GetProperty("data").GetProperty("problems")[0];
                Assert.Equal("bad-value", problem.GetProperty("code").GetString());
                Assert.Equal("context.time", problem.GetProperty("column").GetString());
                Assert.Contains("Did you mean 'Night'?", problem.GetProperty("fix").GetString());
            }
            return;
        }
        var backup = root.GetProperty("data").GetProperty("backup").GetString();
        Assert.Equal(Path.GetFullPath(file + ".bak"), backup);
        Assert.Equal(before, File.ReadAllText(backup!));
        Assert.NotEqual(before, File.ReadAllText(file));
    }

    [Fact]
    public void LinesImport_ToAnotherFile_WritesNoBackup()
    {
        var file = Write(null);
        var csv = Path.Combine(_dir, "one.csv");
        File.WriteAllText(csv, "trigger,text\r\nHello,Hi there\r\n");
        var (code, stdout, stderr) = CliTests.Run("lines", "import", "--file", file, "--from", csv, "--out", Path.Combine(_dir, "copy.json"), "--json");
        Assert.Equal(0, code);
        Assert.Equal(JsonValueKind.Null, CliTests.Envelope(stdout, stderr, "lines import").GetProperty("data").GetProperty("backup").ValueKind);
        Assert.False(File.Exists(file + ".bak"));
    }

    private static JsonObject Template() =>
        JsonSerializer.SerializeToNode(CharacterTemplates.New("Aria", CharacterArchetype.Mage, female: true), ProfileIo.Options)!.AsObject();

    private string Write(string? edit)
    {
        var node = Template();
        if (edit is not null) Edits[edit](node);
        var file = Path.Combine(_dir, $"{edit ?? "aria"}.json");
        File.WriteAllText(file, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return file;
    }
}
