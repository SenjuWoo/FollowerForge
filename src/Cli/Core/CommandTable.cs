using FollowerForge.Cli.Commands;

namespace FollowerForge.Cli.Core;

/// <summary>
/// Every command, as data. Option lists come from what each handler actually reads (not from the
/// old usage text), so nothing a script passes today is rejected as unknown.
/// </summary>
public static class CommandTable
{
    private static ExitCodeInfo X(int code, string meaning) =>
        new(code, ExitCodes.All.First(e => e.Code == code).Name, meaning);

    private static readonly ExitCodeInfo Ok = X(ExitCodes.Ok, "Success.");
    private static readonly ExitCodeInfo NoCatalogue = X(ExitCodes.MissingPrerequisite, "No catalogue (run 'fforge index').");
    private static readonly ExitCodeInfo NoGame = X(ExitCodes.MissingPrerequisite, "Game or mod-manager setup not found (pass --game-path / --mo2-instance).");

    private static readonly OptionSpec[] Env =
    [
        new("game-path", "DIR", "Skyrim Special Edition folder; overrides discovery."),
        new("mo2-instance", "DIR", "Mod Organizer 2 instance folder; forces MO2."),
        new("mo2-profile", "NAME", "MO2 profile to read (default: the instance's selected profile)."),
    ];

    private static readonly OptionSpec Db = new("db", "FILE", "Catalogue database (default %LOCALAPPDATA%\\FollowerForge\\catalog.db).");

    private static OptionSpec[] With(params object[] parts) =>
        parts.SelectMany(p => p switch
        {
            OptionSpec o => [o],
            IEnumerable<OptionSpec> many => many,
            _ => throw new ArgumentException("Unexpected option part."),
        }).ToArray();

    private static readonly OptionSpec[] BuildOptions = With(
        new OptionSpec("profile", "FILE", "Follower profile JSON (a built follower's rebuild-profile.json works too).", Required: true),
        new OptionSpec("face", "EXPORT", "Use this RaceMenu CharGen export (see 'fforge faces') instead of the profile's."),
        new OptionSpec("out", "DIR", "Workspace folder (default %LOCALAPPDATA%\\FollowerForge\\workspace)."),
        Db,
        OptionSpec.Flag("zip", "Also write an installable mod-manager zip."),
        OptionSpec.Flag("verify-deterministic", "Build twice and fail (exit 6) unless both plugins are byte-identical."),
        Env);

    private static readonly IReadOnlyList<ExitCodeInfo> BuildCodes =
    [
        Ok,
        X(ExitCodes.MissingPrerequisite, "No game setup, or edid: references without a catalogue."),
        X(ExitCodes.BuildFailed, "The build ran and failed its checks, or stopped on a file it could not write; nothing was published."),
        X(ExitCodes.GateFailed, "The profile failed the character validate checks (nothing was built), or --verify-deterministic found a difference."),
    ];

    public static readonly IReadOnlyList<CommandSpec> All =
    [
        // ---- start here --------------------------------------------------------------------
        new()
        {
            Name = "doctor", Area = "Start here", Handler = Doctor.Run,
            Summary = "Check the toolchain, game setup and FollowerForge data; each failure comes with its fix.",
            Details = "Needs no game to run and never throws. Status per check: ok, warn, fail, optional-missing.",
            Options = With(Db, new OptionSpec("xvasynth", "DIR", "xVASynth folder (default: settings, then Steam)."), Env),
            Examples = ["fforge doctor", "fforge doctor --json"],
            ExitCodes = [X(ExitCodes.Ok, "Nothing failed (warnings and optional items may remain)."), X(ExitCodes.MissingPrerequisite, "At least one check failed.")],
        },
        new()
        {
            Name = "capabilities", Area = "Start here", Handler = MetaCommands.Capabilities,
            Summary = "The CLI contract: commands with their usage, exit codes, record types, profile schema version.",
            Options = [OptionSpec.Flag("full", "Every command's options, examples and exit codes too (about 45 KB).")],
            Examples = ["fforge capabilities --json", "fforge capabilities --full --json"],
            ExitCodes = [Ok],
        },
        new()
        {
            Name = "schema", Area = "Start here", Handler = MetaCommands.Schema,
            Summary = "JSON Schema of a file FollowerForge reads or writes, with what each property does, generated from the code.",
            Positionals = [new PositionalSpec("name", "Which file.", Schemas.Names)],
            Examples = ["fforge schema profile", "fforge schema manifest --json"],
            ExitCodes = [Ok],
        },
        new()
        {
            Name = "help", Area = "Start here", Handler = MetaCommands.Help,
            Summary = "List commands, or show one command's usage.",
            Positionals = [new PositionalSpec("command", "Command name (two words for character/lines subcommands).", [])],
            Options = [OptionSpec.Flag("markdown", "Print the command reference as Markdown (docs/CLI.md).")],
            Examples = ["fforge help build", "fforge help character new"],
            ExitCodes = [Ok],
        },

        // ---- authoring -----------------------------------------------------------------------
        new()
        {
            Name = "character new", Area = "Authoring", Handler = AuthoringCommands.New,
            Summary = "Write a complete, buildable profile on vanilla records to start from.",
            Details = "The archetype picks class, combat style, gear, spells, AI values and six starter lines. "
                      + "Placement is The Bannered Mare. Lines are voiced only when xVASynth works on this machine.",
            Options =
            [
                new("name", "NAME", "Her (or his) name.", Required: true),
                new("archetype", "KIND", "warrior (default), archer, mage, rogue, healer or spellsword."),
                OptionSpec.Flag("female", "Female (the default)."),
                OptionSpec.Flag("male", "Male."),
                new("out", "FILE", "Where to write the profile (default <name>.json)."),
                OptionSpec.Flag("force", "Overwrite an existing file."),
                new("xvasynth", "DIR", "xVASynth folder; the starter lines are voiced only when synthesis works here."),
            ],
            Examples = ["fforge character new --name \"Aria\" --archetype mage --out aria.json"],
            ExitCodes = [Ok],
        },
        new()
        {
            Name = "character validate", Area = "Authoring", Handler = AuthoringCommands.Validate,
            Summary = "Check a profile without building: references, types, masters, plugin name, dialogue, voice, placement.",
            Details = "Every failure and warning has a JSON pointer, a code and a fix. Resolves edid: references.",
            Options =
            [
                new("file", "FILE", "The profile JSON.", Required: true),
                Db,
                new("library", "FILE", "Location library (default %LOCALAPPDATA%\\FollowerForge\\locations.json)."),
                new("xvasynth", "DIR", "xVASynth folder for the voice check."),
            ],
            Examples = ["fforge character validate --file aria.json --json"],
            ExitCodes = [X(ExitCodes.Ok, "Valid (warnings may remain)."), X(ExitCodes.MissingPrerequisite, "edid: references but no catalogue."), X(ExitCodes.GateFailed, "At least one failure.")],
        },
        new()
        {
            Name = "character build", Area = "Authoring", Handler = BuildCommands.Build, NeedsGame = true,
            Summary = "Same as build: compile, validate and publish a follower (add --zip for an installable zip).",
            Options = BuildOptions,
            Examples = ["fforge character build --profile aria.json --zip --json"],
            ExitCodes = BuildCodes,
        },
        new()
        {
            Name = "lines export", Area = "Authoring", Handler = LinesCommands.Export,
            Summary = "Dialogue lines as a flat CSV or JSON table (one row per line).",
            Options =
            [
                new("file", "FILE", "The profile JSON.", Required: true),
                new("out", "FILE", "Write the table here (.csv or .json); default stdout."),
                new("format", "csv|json", "Table format (default from --out, else csv)."),
                new("list", "POINTER", "Which list of lines (default /Dialogue/Lines)."),
            ],
            Examples = ["fforge lines export --file aria.json --out aria-lines.csv"],
            ExitCodes = [Ok],
        },
        new()
        {
            Name = "lines import", Area = "Authoring", Handler = LinesCommands.Import,
            Summary = "Replace (or --append to) a profile's lines from a CSV or JSON table.",
            Details = "Overwriting --file in place keeps the previous version as <file>.bak. A table with no rows is refused (exit 2) unless --allow-empty.",
            Options =
            [
                new("file", "FILE", "The profile JSON to update.", Required: true),
                new("from", "FILE", "The table (.csv or .json).", Required: true),
                new("out", "FILE", "Write the updated profile here (default: overwrite --file, keeping <file>.bak)."),
                OptionSpec.Flag("append", "Keep the existing lines and add these after them."),
                OptionSpec.Flag("allow-empty", "Accept a table with no rows (removes every line unless --append)."),
                new("format", "csv|json", "Table format (default from --from's extension)."),
                new("list", "POINTER", "Which list of lines (default /Dialogue/Lines)."),
            ],
            Examples = ["fforge lines import --file aria.json --from aria-lines.csv"],
            ExitCodes = [Ok, X(ExitCodes.GateFailed, "A row is invalid; nothing was written.")],
        },
        new()
        {
            Name = "sample-profile", Area = "Authoring", Handler = AuthoringCommands.SampleProfile,
            Summary = "Write the minimal starter profile JSON (character new writes a fuller one).",
            Options = [new("out", "FILE", "Where to write it (default follower-profile.sample.json).")],
            Examples = ["fforge sample-profile --out sample.json"],
            ExitCodes = [Ok],
        },

        // ---- build -----------------------------------------------------------------------
        new()
        {
            Name = "build", Area = "Build", Handler = BuildCommands.Build, NeedsGame = true,
            Summary = "Compile, validate and publish a follower from a profile.",
            Details = "Runs the character validate checks first (unknown property names only warn) and resolves edid: references through the catalogue.",
            Options = BuildOptions,
            Examples = ["fforge build --profile aria.json --zip", "fforge build --profile aria.json --json"],
            ExitCodes = BuildCodes,
        },
        new()
        {
            Name = "batch", Area = "Build", Handler = BuildCommands.Batch, NeedsGame = true,
            Summary = "Build every profile in a file or folder (built follower folders included).",
            Options = With(new OptionSpec("profiles", "FILE|DIR", "A profile or a folder of them.", Required: true),
                new OptionSpec("out", "DIR", "Workspace folder."), Db, Env),
            Examples = ["fforge batch --profiles .\\followers"],
            ExitCodes = [Ok, X(ExitCodes.MissingPrerequisite, "No profiles found, no game setup, or edid: without a catalogue."),
                X(ExitCodes.BuildFailed, "At least one follower failed."), X(ExitCodes.GateFailed, "A profile failed the character validate checks; nothing was built.")],
        },
        new()
        {
            Name = "hub", Area = "Build", Handler = BuildCommands.Hub, NeedsGame = true,
            Summary = "Build a shared follower asset hub (light master).",
            Options = With(new OptionSpec("name", "NAME", "Hub name.", Required: true), new OptionSpec("out", "DIR", "Workspace folder."), Env),
            Examples = ["fforge hub --name MyHub"],
            ExitCodes = [Ok, NoGame, X(ExitCodes.BuildFailed, "The hub failed validation.")],
        },
        new()
        {
            Name = "verify", Area = "Build", Handler = BuildCommands.Verify,
            Summary = "Run the ship gate on any plugin file.",
            Options = [new("plugin", "FILE", "The .esp/.esm/.esl to check.", Required: true)],
            Examples = ["fforge verify --plugin FF_Aria.esp"],
            ExitCodes = [Ok, X(ExitCodes.GateFailed, "The plugin failed the gate.")],
        },
        new()
        {
            Name = "pack", Area = "Build", Handler = LibraryCommands.Pack,
            Summary = "Put several built followers into one installable zip.",
            Options =
            [
                new("out", "FILE.zip", "The zip to write.", Required: true),
                new("follower", "DIR", "A built follower folder.", Repeatable: true),
                new("builds", "DIR", "Pack every follower in this folder instead."),
            ],
            Examples = ["fforge pack --out MyFollowers.zip --builds \"D:\\Followers\""],
            ExitCodes = [Ok, X(ExitCodes.BuildFailed, "The followers cannot be packed together; nothing was written.")],
        },

        // ---- your followers ---------------------------------------------------------------
        new()
        {
            Name = "list", Area = "Your followers", Handler = LibraryCommands.List,
            Summary = "Followers you have built, and which need a rebuild.",
            Options = [new("builds", "DIR", "Folder to scan (default: your output folder and the workspace).")],
            Examples = ["fforge list --json"],
            ExitCodes = [Ok],
        },
        new()
        {
            Name = "rebuild", Area = "Your followers", Handler = LibraryCommands.Rebuild, NeedsGame = true,
            Summary = "Rebuild every built follower in place from its own profile.",
            Options = With(new OptionSpec("builds", "DIR", "Folder to scan."),
                OptionSpec.Flag("only-needed", "Only followers built before 3.8.0."),
                OptionSpec.Flag("zip", "Also write a zip per follower."),
                new OptionSpec("out", "DIR", "Workspace folder for staging."), Db, Env),
            Examples = ["fforge rebuild --only-needed"],
            ExitCodes = [Ok, X(ExitCodes.MissingPrerequisite, "No built followers found, or no game setup."), X(ExitCodes.BuildFailed, "At least one rebuild failed.")],
        },
        new()
        {
            Name = "repair", Area = "Your followers", Handler = LibraryCommands.Repair,
            Summary = "Fix a plugin an older FollowerForge built (no profile needed).",
            Options = With(new OptionSpec("plugin", "FILE", "The plugin to repair (never changed in place).", Required: true),
                new OptionSpec("out", "DIR", "Where the repaired copy goes."), Env),
            Examples = ["fforge repair --plugin FF_Aria.esp"],
            ExitCodes = [Ok, X(ExitCodes.GateFailed, "The repaired plugin failed the gate.")],
        },

        // ---- facts from your load order ------------------------------------------------------
        new()
        {
            Name = "index", Area = "Catalogue", Handler = CatalogueCommands.Index, NeedsGame = true,
            Summary = "Build the catalogue (records + assets) from your load order.",
            Options = With(Db, OptionSpec.Flag("if-stale", "Skip when the catalogue already matches the deployment."), Env),
            Examples = ["fforge index --if-stale"],
            ExitCodes = [Ok, NoGame],
        },
        new()
        {
            Name = "search", Area = "Catalogue", Handler = CatalogueCommands.Search,
            Summary = "Search catalogue records by type, text, exact EditorID or display name.",
            Options =
            [
                new("type", "TYPE", "Record type (Race, VoiceType, Armor ... or csty, npc_, vtyp); see capabilities."),
                new("text", "QUERY", "Substring of EditorID, name, FormKey or plugin."),
                new("editor-id", "EDID", "Exact EditorID (case-insensitive)."),
                new("name", "TEXT", "Substring of the in-game name."),
                new("plugin", "NAME", "Defining or winning plugin contains this."),
                new("limit", "N", "Most results to return (default 50); JSON reports the total."),
                Db,
            ],
            Examples = ["fforge search --type Race --text Nord", "fforge search --editor-id NordRace --json", "fforge search --type Armor --name \"Steel Armor\""],
            ExitCodes = [Ok, NoCatalogue],
        },
        new()
        {
            Name = "inspect", Area = "Catalogue", Handler = CatalogueCommands.Inspect,
            Summary = "One record's provenance and analysis detail.",
            Options = [new("formkey", "KEY", "123ABC:Plugin.esp", Required: true), Db],
            Examples = ["fforge inspect --formkey 013746:Skyrim.esm"],
            ExitCodes = [Ok, X(ExitCodes.MissingPrerequisite, "No catalogue, or no record with that FormKey.")],
        },
        new()
        {
            Name = "races", Area = "Catalogue", Handler = CatalogueCommands.Races,
            Summary = "Races the wizard offers, in its order.",
            Options = [OptionSpec.Flag("creatures", "Include creature races (combat transformation picker)."), new("limit", "N", "Most rows (default 25)."), Db],
            Examples = ["fforge races --json"],
            ExitCodes = [Ok, NoCatalogue],
        },
        new()
        {
            Name = "voices", Area = "Catalogue", Handler = CatalogueCommands.Voices,
            Summary = "Voice types in your load order that can speak custom lines (xVASynth).",
            Options = [new("text", "QUERY", "Filter voice EditorIDs."), new("limit", "N", "Most rows (default 40)."), new("xvasynth", "DIR", "xVASynth folder."), Db],
            Examples = ["fforge voices --text Female"],
            ExitCodes = [Ok, X(ExitCodes.Negative, "xVASynth is not installed."), NoCatalogue],
        },
        new()
        {
            Name = "voice-coverage", Area = "Catalogue", Handler = CatalogueCommands.VoiceCoverage,
            Summary = "Extra dialogue each voice type inherits from your mods.",
            Options = With(OptionSpec.Flag("scan", "Rescan the load order first."), new OptionSpec("text", "QUERY", "Filter by voice EditorID."),
                new OptionSpec("limit", "N", "Most voices (default 25)."), Db, Env),
            Examples = ["fforge voice-coverage --text FemaleNord --json"],
            ExitCodes = [Ok, X(ExitCodes.MissingPrerequisite, "No voice-coverage data (run with --scan), or no game setup for --scan.")],
        },
        new()
        {
            Name = "assets", Area = "Catalogue", Handler = CatalogueCommands.Assets,
            Summary = "Is this Data-relative file in the load order (loose or in an archive)?",
            Options = [new("path", "REL", "Data-relative path, e.g. textures\\actors\\character\\...\\x.dds", Required: true), Db],
            Examples = ["fforge assets --path \"meshes\\actors\\character\\character assets\\skeleton.nif\""],
            ExitCodes = [Ok, X(ExitCodes.Negative, "Not found."), NoCatalogue],
        },
        new()
        {
            Name = "hubs", Area = "Catalogue", Handler = CatalogueCommands.Hubs,
            Summary = "Free appearance resources that are installed, and what they cover.",
            Options = [Db],
            Examples = ["fforge hubs"],
            ExitCodes = [Ok],
        },
        new()
        {
            Name = "locations", Area = "Catalogue", Handler = LocationCommands.Locations,
            Summary = "Rebuild (--scan) or browse the spawn-location library.",
            Options = With(OptionSpec.Flag("scan", "Rebuild the library from your load order first."),
                new OptionSpec("text", "QUERY", "Filter by name, area, cell EditorID or source mod."),
                new OptionSpec("category", "NAME", "Only this kind of place: Inn, City, Town, Farm, House, PlayerHome, Shop, Temple, Castle, Guild, Camp, Fort, Dungeon, Cave, Mine, Ruin, Landmark, Wilderness, Other."),
                OptionSpec.Flag("hostile", "Include hostile places (bandit camps, dungeons); hidden by default."),
                new OptionSpec("limit", "N", "Most places (default 40); JSON reports the total."),
                new OptionSpec("file", "FILE", "Library file (default %LOCALAPPDATA%\\FollowerForge\\locations.json)."),
                Db, Env),
            Examples = ["fforge locations --text whiterun --json", "fforge locations --category Farm --json", "fforge locations --scan"],
            ExitCodes = [Ok, X(ExitCodes.MissingPrerequisite, "No location library (run --scan), or no game setup for --scan.")],
        },

        // ---- game setup ---------------------------------------------------------------------
        new()
        {
            Name = "env", Area = "Game setup", Handler = EnvironmentCommands.Env, NeedsGame = true,
            Summary = "Game, mod manager, profile, plugin counts and RaceMenu exports.",
            Options = With(
                new OptionSpec("json", "FILE", "JSON envelope on stdout; with a FILE value, also write the legacy report there.",
                    Arity: OptionArity.OptionalValue),
                new OptionSpec("out-json", "FILE", "Write the full environment report to FILE."),
                Env),
            Examples = ["fforge env", "fforge env --json", "fforge env --out-json env-report.json"],
            ExitCodes = [Ok, X(ExitCodes.Warnings, "Found, with warnings."), NoGame],
        },
        new()
        {
            Name = "detect", Area = "Game setup", Handler = EnvironmentCommands.Detect, NeedsGame = true,
            Summary = "Follower frameworks and body systems in your load order.",
            Options = With(Db, Env),
            Examples = ["fforge detect --json"],
            ExitCodes = [Ok, NoGame],
        },
        new()
        {
            Name = "faces", Area = "Game setup", Handler = EnvironmentCommands.Faces, NeedsGame = true,
            Summary = "RaceMenu head exports and whether each can build.",
            Options = Env,
            Examples = ["fforge faces --json"],
            ExitCodes = [Ok, NoGame],
        },
    ];

    /// <summary>First words that only exist as subcommand groups ("character", "lines").</summary>
    public static readonly IReadOnlyList<string> Groups =
        All.Where(c => c.Name.Contains(' ')).Select(c => c.Name.Split(' ')[0]).Distinct().ToList();
}
