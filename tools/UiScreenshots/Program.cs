using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.Ui;

namespace FollowerForge.Tools;

/// <summary>
/// Renders the real WizardWindow headlessly (Skia, real fonts) and saves PNG frames so the UI can
/// be reviewed without anyone clicking through the app. Not part of the solution or the package.
///
///   UiScreenshots [outDir] [pumpSeconds]          every page with synthetic data, no real setup
///   UiScreenshots --roundtrip in.json out.json    open a profile on this PC's setup, save it back,
///                                                 walk every page and line, compare; exit 1 on loss
///   UiScreenshots --compare a.json b.json         the same comparison for two saved profiles
/// </summary>
internal static class Program
{
    private const double MainWidth = 1320, MainHeight = 900;
    private static int _failures;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--compare")
            return Compare(Canonical(args[1]), Canonical(args[2]), "compare") ? 0 : 1;

        WizardWindow.PersistUiState = false;
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        if (args.Length >= 3 && args[0] == "--roundtrip")
            return RoundTrip(args[1], args[2]);

        var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Directory.GetCurrentDirectory(), "shots"));
        var pumpSeconds = args.Length > 1 ? double.Parse(args[1]) : 12;
        Directory.CreateDirectory(outDir);
        WizardWindow.SkipSetupLoad = true;

        Run("main set", () => RenderMainSet(outDir, Math.Min(pumpSeconds, 4)));
        foreach (var theme in Enum.GetValues<UiTheme>())
            Run($"home {theme}", () => RenderHome(outDir, theme));

        Console.WriteLine(_failures == 0 ? "done" : $"done with {_failures} FAIL line(s)");
        return _failures == 0 ? 0 : 1;
    }

    private static void Run(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Fail($"{what}: {ex.GetType().Name}: {ex.Message}"); }
    }

    private static void Fail(string message)
    {
        _failures++;
        Console.WriteLine("FAIL " + message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) Fail(message);
    }

    // ---------------- screenshots ----------------

    private static WizardWindow NewWindow(UiTheme theme, double width = MainWidth, double height = MainHeight)
    {
        var prefs = UiPreferences.Default with { Theme = theme };
        var window = new WizardWindow(prefs) { Width = width, Height = height, WindowState = WindowState.Normal };
        window.Show();
        window.Preview(SyntheticSetup());
        Pump(1);
        return window;
    }

    private static void RenderHome(string outDir, UiTheme theme)
    {
        var window = NewWindow(theme);
        window.PreviewLibrary(SyntheticLibrary());
        window.ShowPage(WorkspaceSection.Studio);
        Pump(1.2);
        Save(window, outDir, $"theme-{theme}-home");
        window.Close();
    }

    private static void RenderMainSet(string outDir, double pumpSeconds)
    {
        var theme = UiPreferences.Default.Theme;
        var window = NewWindow(theme);
        Pump(pumpSeconds);

        // Home: the first launch, then a library of built followers, then the "New follower" chooser.
        window.PreviewLibrary([]);
        window.ShowPage(WorkspaceSection.Studio);
        Pump(1);
        Save(window, outDir, "01-home-empty");

        window.PreviewLibrary(SyntheticLibrary());
        Pump(1);
        Save(window, outDir, "02-home");

        window.ShowNewFollowerChooser();
        Pump(1);
        Save(window, outDir, "03-new-follower");
        window.CloseOverlays();
        Pump(0.5);

        // A real, fully written follower drives every page from here on.
        var example = FindExample("character-full.json");
        var status = window.OpenFollower(FollowerReopen.Load(example));
        Console.WriteLine("opened example: " + status);
        Pump(1);

        Page(window, outDir, WorkspaceSection.IdentityProgression, "04-identity");
        Page(window, outDir, WorkspaceSection.Appearance, "05-look");
        Page(window, outDir, WorkspaceSection.VoiceDialogue, "06-voice");

        window.ShowPage(WorkspaceSection.StoryLines);
        window.ShowStorySegment("character");
        Pump(1);
        Save(window, outDir, "07-story-character");

        window.ShowStorySegment("lines");
        Pump(1);
        Check(window.StoryRowCount >= 20, $"story lines list shows {window.StoryRowCount} rows, expected 20 from character-full.json");
        window.SelectStoryRow(0);
        Pump(1);
        Save(window, outDir, "08-story-lines");

        // A line with conditions, with the When section open and scrolled into view.
        window.SelectStoryRow(Math.Min(3, Math.Max(0, window.StoryRowCount - 1)));
        Expand(window, "LineWhenExpander");
        Pump(0.5);
        window.FindControl<Expander>("LineWhenExpander")?.BringIntoView();
        Pump(1);
        Save(window, outDir, "09-story-editor-when");

        // Commentary: timing on top, then a remark picked so the shared editor shows its event.
        window.ShowStorySegment("commentary");
        Pump(0.5);
        window.SelectStoryRow(2);
        Pump(1);
        Save(window, outDir, "10-story-commentary");

        window.ShowStorySegment("affinity");
        Pump(1);
        Save(window, outDir, "11-story-affinity");

        Page(window, outDir, WorkspaceSection.CombatSkillsTransformation, "12-combat");
        Page(window, outDir, WorkspaceSection.Loadout, "13-gear");

        window.ShowPage(WorkspaceSection.PlacementRoutines);
        window.SelectPlaceCategory(LocationCategory.Inn);
        Pump(1);
        Save(window, outDir, "14-place-inn");

        window.ShowPage(WorkspaceSection.ReviewValidationBuild);
        window.PreviewFindings(SyntheticPrecheck(), SyntheticBuildFindings());
        Pump(1);
        Save(window, outDir, "15-review-findings");

        window.ShowSettings();
        Pump(1);
        Save(window, outDir, "16-settings");
        window.CloseOverlays();

        window.ShowCommandPalette();
        Pump(1);
        Save(window, outDir, "17-command-palette");
        window.CloseOverlays();
        window.ShowPage(WorkspaceSection.StoryLines);

        // The window's MinWidth: pages disable horizontal scrolling, so anything that does not
        // fit here is unreachable. The card floats at this width instead of taking a column.
        window.Width = 1040;
        window.Height = 700;
        window.ShowStorySegment("lines");
        Pump(1.5);
        Save(window, outDir, "18-story-minwidth");

        window.ShowPage(WorkspaceSection.ReviewValidationBuild);
        Pump(1);
        Save(window, outDir, "19-review-minwidth");

        // The owner's 2560×1440: pages must use the room instead of leaving a band of nothing.
        window.Width = 2560;
        window.Height = 1440;
        window.ShowPage(WorkspaceSection.StoryLines);
        window.ShowStorySegment("lines");
        window.SelectStoryRow(2);
        Pump(1.5);
        Save(window, outDir, "20-story-1440p");

        window.Close();
        Console.WriteLine($"rendered main set ({theme})");
    }

    private static void Page(WizardWindow window, string outDir, WorkspaceSection section, string name)
    {
        window.ShowPage(section);
        Pump(1);
        Save(window, outDir, name);
    }

    private static void Expand(Window window, string name)
    {
        if (window.FindControl<Expander>(name) is { } expander) expander.IsExpanded = true;
        else Fail($"no expander named {name}");
    }

    // ---------------- round trip ----------------

    /// <summary>
    /// Opens the real window on this machine's setup, loads a saved follower into it, and writes the
    /// profile the window would then build. Then walks every page and selects every line (the
    /// editor must not write anything just by being shown), saves again, and compares both saves
    /// with the input. Any value present in the input that is missing or changed is a loss.
    /// </summary>
    private static int RoundTrip(string profilePath, string outPath)
    {
        var window = new WizardWindow(UiPreferences.Default);
        window.Show();
        var waited = Stopwatch.StartNew();
        while (!window.IsSetupLoaded && waited.Elapsed.TotalMinutes < 15) Pump(1);
        if (!window.IsSetupLoaded)
        {
            Console.WriteLine("FAIL setup never finished loading");
            return 2;
        }
        Pump(2);

        var status = window.OpenFollower(FollowerReopen.Load(profilePath));
        Pump(2);
        Console.WriteLine(status);
        ProfileIo.Save(outPath, window.CurrentProfile());

        foreach (var section in WorkspaceSectionOrder.Rail)
        {
            window.ShowPage(section);
            Pump(0.3);
        }
        window.ShowPage(WorkspaceSection.StoryLines);
        window.ShowStorySegment("character");
        window.ShowStorySegment("affinity");
        Pump(0.3);
        // Every dialogue line and every remark goes through the shared editor once.
        var rows = 0;
        foreach (var segment in new[] { "lines", "commentary" })
        {
            window.ShowStorySegment(segment);
            Pump(0.3);
            for (var i = 0; i < window.StoryRowCount; i++, rows++)
            {
                window.SelectStoryRow(i);
                Pump(0.15);
            }
        }
        Console.WriteLine($"walked {WorkspaceSectionOrder.Rail.Count} pages and {rows} lines and remarks");
        var walkedPath = Path.ChangeExtension(outPath, ".walked.json");
        ProfileIo.Save(walkedPath, window.CurrentProfile());
        window.Close();

        var input = Canonical(profilePath);
        var ok = Compare(input, JsonNode.Parse(File.ReadAllText(outPath))!, "after open");
        ok &= Compare(input, JsonNode.Parse(File.ReadAllText(walkedPath))!, "after walking every page and line");
        return ok ? 0 : 1;
    }

    /// <summary>The input as the app itself would write it, so formatting never counts as a change.</summary>
    private static JsonNode Canonical(string path)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"ff-roundtrip-{Guid.NewGuid():N}.json");
        try
        {
            ProfileIo.Save(temp, ProfileIo.Load(path));
            return JsonNode.Parse(File.ReadAllText(temp))!;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static readonly string[] StorySections = ["Character", "Dialogue", "Commentary", "Affinity"];

    /// <summary>Every leaf of the input must come back unchanged. Prints each difference.</summary>
    private static bool Compare(JsonNode input, JsonNode output, string label)
    {
        var diffs = new List<string>();
        Walk(input, output, "", diffs);
        foreach (var section in StorySections)
        {
            var count = input[section] switch { JsonArray a => a.Count, JsonObject o => o.Count, null => 0, _ => 1 };
            Console.WriteLine($"  {label}: {section} — {count} item(s) in, {(diffs.Any(d => d.StartsWith("/" + section)) ? "CHANGED" : "identical")}");
        }

        if (diffs.Count == 0)
        {
            Console.WriteLine($"roundtrip {label}: no loss");
            return true;
        }

        foreach (var diff in diffs) Console.WriteLine("  LOSS " + diff);
        Console.WriteLine($"roundtrip {label}: {diffs.Count} value(s) lost or changed");
        return false;
    }

    private static void Walk(JsonNode? a, JsonNode? b, string path, List<string> diffs)
    {
        switch (a)
        {
            case null:
                return;
            case JsonObject objA:
                if (b is not JsonObject objB) { diffs.Add($"{path}: object became {Show(b)}"); return; }
                foreach (var (key, value) in objA) Walk(value, objB[key], $"{path}/{key}", diffs);
                return;
            case JsonArray arrA:
                if (b is not JsonArray arrB) { diffs.Add($"{path}: list became {Show(b)}"); return; }
                if (arrA.Count != arrB.Count) diffs.Add($"{path}: {arrA.Count} item(s) became {arrB.Count}");
                for (var i = 0; i < Math.Min(arrA.Count, arrB.Count); i++) Walk(arrA[i], arrB[i], $"{path}/{i}", diffs);
                return;
            default:
                if (!JsonNode.DeepEquals(a, b)) diffs.Add($"{path}: {Show(a)} became {Show(b)}");
                return;
        }
    }

    private static string Show(JsonNode? node)
    {
        var text = node?.ToJsonString() ?? "(missing)";
        return text.Length > 80 ? text[..77] + "..." : text;
    }

    private static string FindExample(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "examples", name);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("docs/examples/" + name + " not found above " + AppContext.BaseDirectory);
    }

    // ---------------- synthetic data: never a real load order in a screenshot ----------------

    private static WizardWindow.UiPreview SyntheticSetup() => new(
        "Vortex",
        "1,842 plugins · 4,012 places · 37 faces",
        SyntheticPlaces(),
        Races:
        [
            new("Nord", "013746:Skyrim.esm", "Tall, cold-resistant, born warriors", badge: "VANILLA", badgeKind: "good"),
            new("Imperial", "013744:Skyrim.esm", "Diplomats and soldiers of Cyrodiil", badge: "VANILLA", badgeKind: "good"),
            new("Breton", "013741:Skyrim.esm", "Spell-resistant, born mages", badge: "VANILLA", badgeKind: "good"),
            new("Redguard", "013748:Skyrim.esm", "The finest swordsmen in Tamriel", badge: "VANILLA", badgeKind: "good"),
            new("Dunmer", "013742:Skyrim.esm", "Dark elves, fire-resistant", badge: "VANILLA", badgeKind: "good"),
            new("Altmer", "013740:Skyrim.esm", "High elves, the strongest mages", badge: "VANILLA", badgeKind: "good"),
            new("Bosmer", "013749:Skyrim.esm", "Wood elves, born archers", badge: "VANILLA", badgeKind: "good"),
            new("Orsimer", "013747:Skyrim.esm", "Orcs, heavy armour and smithing", badge: "VANILLA", badgeKind: "good"),
            new("Khajiit", "013745:Skyrim.esm", "Cat folk, night-eyed and quick", badge: "VANILLA", badgeKind: "good"),
            new("Argonian", "013740:Skyrim.esm", "Water-breathing lizard folk", badge: "VANILLA", badgeKind: "good"),
        ],
        Voices:
        [
            new("Female Commander", "013ADD:Skyrim.esm", "Full follower lines, marriage lines", badge: "FOLLOWER", badgeKind: "good"),
            new("Female Even Toned", "013AE0:Skyrim.esm", "Full follower lines", badge: "FOLLOWER", badgeKind: "good"),
            new("Female Young Eager", "013ADC:Skyrim.esm", "Full follower lines", badge: "FOLLOWER", badgeKind: "good"),
            new("Female Sultry", "013AE4:Skyrim.esm", "Follower lines, no marriage lines", badge: "PARTIAL", badgeKind: "warn"),
            new("Female Nord", "013AE6:Skyrim.esm", "Follower lines, no marriage lines", badge: "PARTIAL", badgeKind: "warn"),
        ],
        Classes:
        [
            new("Warrior", "013176:Skyrim.esm", "Two-handed, heavy armour, block"),
            new("Ranger", "01317D:Skyrim.esm", "Archery, light armour, sneak"),
            new("Spellsword", "013180:Skyrim.esm", "Destruction, one-handed, alteration"),
            new("Thief", "01317E:Skyrim.esm", "Sneak, lockpicking, one-handed"),
        ],
        Styles:
        [
            new("Two-handed berserker", "03BE1B:Skyrim.esm", "Closes in fast and swings hard"),
            new("Archer, keeps distance", "03BE1C:Skyrim.esm", "Backs away and shoots"),
            new("Battlemage", "03BE1D:Skyrim.esm", "Opens with spells, then steel"),
        ],
        Armor:
        [
            new("Steel Plate Armor", "013966:Skyrim.esm", badge: "VANILLA", badgeKind: "good"),
            new("Scaled Armor", "01B3A3:Skyrim.esm", badge: "VANILLA", badgeKind: "good"),
            new("Wayfarer's Leathers", "000D6A:Wayfarer Gear.esp", badge: "MOD", badgeKind: "ok"),
            new("Stormcloak Officer Armor", "0AD3A0:Skyrim.esm", badge: "VANILLA", badgeKind: "good"),
        ],
        Weapons:
        [
            new("Steel Greatsword", "013989:Skyrim.esm", badge: "VANILLA", badgeKind: "good"),
            new("Nord Hero Battle Axe", "0F71DD:Skyrim.esm", badge: "VANILLA", badgeKind: "good"),
            new("Hunting Bow", "013985:Skyrim.esm", badge: "VANILLA", badgeKind: "good"),
            new("Steel Arrow", "01397D:Skyrim.esm", badge: "VANILLA", badgeKind: "good"),
        ],
        Keywords:
        [
            new("Inn", "01CB87:Skyrim.esm"),
            new("City", "013168:Skyrim.esm"),
            new("Draugr crypt", "0130E2:Skyrim.esm"),
            new("Dungeon", "0130DB:Skyrim.esm"),
            new("Bandit camp", "0130DF:Skyrim.esm"),
            new("Player home", "0FC1A3:Skyrim.esm"),
        ]);

    private static LocationLibrary SyntheticPlaces()
    {
        var places = new List<SpawnLocation>();
        void Add(string name, string area, LocationCategory category, bool interior, bool hostile = false,
            string plugin = "Skyrim.esm", string? mod = null)
        {
            places.Add(new SpawnLocation
            {
                Id = $"p{places.Count:D4}",
                Name = name,
                Area = area,
                Kind = interior ? LocationKind.Interior : LocationKind.Exterior,
                Category = category,
                Hostile = hostile,
                Source = mod is null ? LocationSource.DoorArrival : LocationSource.ModPlacement,
                CellFormKey = $"{0x01A270 + places.Count:X6}:{plugin}",
                RequiredPlugin = plugin,
                ProvenByMods = mod is null ? [] : [mod],
                Popularity = 100 - places.Count,
            });
        }

        Add("The Bannered Mare", "Whiterun", LocationCategory.Inn, true);
        Add("The Sleeping Giant Inn", "Riverwood", LocationCategory.Inn, true);
        Add("Candlehearth Hall", "Windhelm", LocationCategory.Inn, true);
        Add("The Winking Skeever", "Solitude", LocationCategory.Inn, true);
        Add("The Bee and Barb", "Riften", LocationCategory.Inn, true);
        Add("Silver-Blood Inn", "Markarth", LocationCategory.Inn, true);
        Add("Frostfruit Inn", "Rorikstead", LocationCategory.Inn, true);
        Add("Nightgate Inn", "The Pale", LocationCategory.Inn, true);
        Add("Old Hroldan Inn", "The Reach", LocationCategory.Inn, true);
        Add("Braidwood Inn", "Shor's Stone", LocationCategory.Inn, true, plugin: "Cities of the North.esp", mod: "Cities of the North");
        Add("The Ragged Flagon", "Riften Ratway", LocationCategory.Inn, true);
        Add("Whiterun", "Whiterun Hold", LocationCategory.City, false);
        Add("Solitude", "Haafingar", LocationCategory.City, false);
        Add("Windhelm", "Eastmarch", LocationCategory.City, false);
        Add("Riverwood", "Whiterun Hold", LocationCategory.Town, false);
        Add("Ivarstead", "The Rift", LocationCategory.Town, false);
        Add("Pelagia Farm", "Whiterun Hold", LocationCategory.Farm, false);
        Add("Breezehome", "Whiterun", LocationCategory.PlayerHome, true);
        Add("Lakeview Manor", "Falkreath Hold", LocationCategory.PlayerHome, true, plugin: "HearthFires.esm");
        Add("Arcadia's Cauldron", "Whiterun", LocationCategory.Shop, true);
        Add("Temple of Kynareth", "Whiterun", LocationCategory.Temple, true);
        Add("Dragonsreach", "Whiterun", LocationCategory.Castle, true);
        Add("Jorrvaskr", "Whiterun", LocationCategory.Guild, true);
        Add("Halted Stream Camp", "Whiterun Hold", LocationCategory.Camp, false, hostile: true);
        Add("Fort Greymoor", "Whiterun Hold", LocationCategory.Fort, false, hostile: true);
        Add("Bleak Falls Barrow", "Falkreath Hold", LocationCategory.Dungeon, true, hostile: true);
        Add("Embershard Mine", "Falkreath Hold", LocationCategory.Mine, true, hostile: true);
        Add("Throat of the World", "The Rift", LocationCategory.Landmark, false);
        Add("White River Watch", "Whiterun Hold", LocationCategory.Cave, true, hostile: true);
        return new LocationLibrary
        {
            SchemaVersion = 1,
            GeneratedAtUtc = "2026-12-01T00:00:00Z",
            ScannedPlugins = 1842,
            Locations = places,
        };
    }

    private static IReadOnlyList<LibraryCard> SyntheticLibrary()
    {
        LibraryCard Card(string name, string plugin, string race, int daysAgo, bool rebuild = false) =>
            new(new LibraryEntry(name, plugin, $"builds/{name}/FollowerForge/rebuild-profile.json",
                    $"builds/{name}", DateTimeOffset.Now.AddDays(-daysAgo), rebuild, "4.0.0"), race)
            { BuiltText = daysAgo == 0 ? "Built today" : $"Built {daysAgo} day(s) ago" };

        return
        [
            Card("Hjalla Stormvane", "FF_Hjalla.esp", "Nord", 0),
            Card("Seren of the Reach", "FF_Seren.esp", "Breton", 2),
            Card("Ri'saad-ja", "FF_Risaadja.esp", "Khajiit", 5),
            Card("Vilja Brightwater", "FF_Vilja.esp", "Imperial", 21, rebuild: true),
            Card("Tavia", "FF_Tavia.esp", "Redguard", 40),
        ];
    }

    private static IReadOnlyList<FindingRow> SyntheticPrecheck() =>
    [
        new(ValidationSeverity.Error, "LINE_TOO_LONG",
            "Line 4 is 183 characters; the game cuts subtitles at 150.",
            "Split it into a line and a follow-up.", "/Commentary/Lines/3/Text"),
        new(ValidationSeverity.Warning, "VOICE_NO_MARRIAGE",
            "She can be married but Female Sultry has no marriage lines.",
            "Pick a voice marked FOLLOWER, or turn marriage off.", "/VoiceType"),
        new(ValidationSeverity.Warning, "PLACE_HOSTILE",
            "Halted Stream Camp is a bandit camp; she will be attacked while she waits.",
            "Choose a place that is not marked HOSTILE.", "/Placement"),
        new(ValidationSeverity.Info, "AFFINITY_GAP",
            "Nothing raises affinity between 50 and 80.",
            "Add a threshold or a line that needs affinity 60+.", "/Affinity/Thresholds"),
    ];

    private static IReadOnlyList<ValidationFinding> SyntheticBuildFindings() =>
    [
        new(ValidationSeverity.Error, "FACE_EXPORT_MISSING", "The face export Hjalla.nif is no longer in the export folder."),
        new(ValidationSeverity.Warning, "ARMOR_NO_FEMALE_MODEL", "Wayfarer's Leathers has no female model; she will use the male one."),
        new(ValidationSeverity.Info, "PLUGIN_ESL", "FF_Hjalla.esp is small enough to be flagged as a light plugin."),
    ];

    // ---------------- plumbing ----------------

    private static void Pump(double seconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
            Thread.Sleep(40);
        }
    }

    private static void Save(Window window, string outDir, string name)
    {
        var frame = window.CaptureRenderedFrame();
        if (frame is null)
        {
            Fail($"no frame for {name}");
            return;
        }

        using var stream = File.Create(Path.Combine(outDir, name + ".png"));
        frame.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
