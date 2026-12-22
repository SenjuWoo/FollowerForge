using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.ModManagers;
using Serilog;

namespace FollowerForge.Cli.Core;

/// <summary>
/// Everything a command handler needs: its parsed options, the human output streams (silent in
/// JSON mode), the lazy logger and the result slots the host turns into the envelope.
///
/// Handlers write human text to <see cref="Out"/> unconditionally and put their typed result in
/// <see cref="Data"/>; in JSON mode <see cref="Out"/> is a null writer, so the human text costs
/// nothing and can never leak into the JSON document.
/// </summary>
public sealed class CommandContext
{
    private readonly Func<ILogger> _logFactory;
    private ILogger? _log;

    internal CommandContext(CommandSpec spec, ParsedArgs args, bool json, bool pretty,
        TextWriter stdout, TextWriter stderr, Func<ILogger> logFactory)
    {
        Spec = spec;
        Args = args;
        Json = json;
        Pretty = pretty;
        StdOut = stdout;
        Out = json ? TextWriter.Null : stdout;
        Err = json ? TextWriter.Null : stderr;
        _logFactory = logFactory;
    }

    public CommandSpec Spec { get; }
    public ParsedArgs Args { get; }
    public bool Json { get; }
    public bool Pretty { get; }

    /// <summary>Human-mode stdout (a null writer in JSON mode).</summary>
    public TextWriter Out { get; }

    /// <summary>Human-mode stderr (a null writer in JSON mode).</summary>
    public TextWriter Err { get; }

    /// <summary>The real stdout, for commands whose human output is itself a document (schema, lines export).</summary>
    public TextWriter StdOut { get; }

    public ILogger Log => _log ??= _logFactory();

    /// <summary>The typed result serialised as the envelope's "data".</summary>
    public object? Data { get; set; }

    public List<CliFinding> Findings { get; } = [];

    /// <summary>
    /// Set by a command that finished with a non-zero exit code but no exception, so the envelope
    /// still says what went wrong (build failed, gate failed, not found).
    /// </summary>
    public CliError? Failure { get; set; }

    public string? Get(string name) => Args.Get(name) is { Length: > 0 } v ? v : null;
    public bool Has(string name) => Args.Has(name);
    public IReadOnlyList<string> All(string name) => Args.All(name);

    /// <summary>A whole number option, rejecting junk instead of silently using the default.</summary>
    public int Int(string name, int fallback, int min = 0)
    {
        var text = Get(name);
        if (text is null) return fallback;
        if (int.TryParse(text, out var value) && value >= min) return value;
        throw CliException.Usage("bad-value", $"--{name} must be a whole number of at least {min}, not '{text}'.",
            null, $"fforge {Spec.Name} --{name} {Math.Max(min, fallback)}");
    }

    public void AddFindings(IEnumerable<ValidationFinding> findings) => Findings.AddRange(findings.Select(CliFinding.From));

    /// <summary>Records a non-exception failure for the envelope and returns <paramref name="exitCode"/>.</summary>
    public int Fail(int exitCode, string code, string message, string? hint = null, string? example = null)
    {
        Failure = new CliError(code, message, hint, example);
        return exitCode;
    }

    // ---- shared prerequisites -------------------------------------------------------------

    public string DbPath => Get("db") ?? CatalogBuilder.DefaultDbPath;

    /// <summary>
    /// The catalogue, or a taught exit-4 error naming the command that builds it. Guarded by
    /// File.Exists because opening a missing path would create an empty database.
    /// </summary>
    public CatalogDb OpenCatalogue(string? purpose = null)
    {
        var path = DbPath;
        if (!File.Exists(path)) throw MissingCatalogue(path, purpose);
        return new CatalogDb(path, Log);
    }

    public CatalogDb? TryOpenCatalogue() => File.Exists(DbPath) ? new CatalogDb(DbPath, Log) : null;

    public CliException MissingCatalogue(string path, string? purpose = null) =>
        new(ExitCodes.MissingPrerequisite, "catalogue-missing",
            $"No catalogue at {path}" + (purpose is null ? "." : $" ({purpose})."),
            "Build it from your load order with 'fforge index' (a few minutes; reruns are skipped while nothing changed).",
            Get("db") is { } db ? $"fforge index --db \"{db}\"" : "fforge index --if-stale");

    /// <summary>
    /// The game and mod-manager setup. Discovery failures become an exit-4 error that lists the
    /// override options instead of an internal error with a stack trace.
    /// </summary>
    public EnvironmentSnapshot DiscoverEnvironment()
    {
        try
        {
            return DiscoverEnvironmentRaw();
        }
        catch (Exception ex) when (ex is not CliException and not OutOfMemoryException)
        {
            throw EnvironmentNotFound(ex);
        }
    }

    /// <summary>Discovery with its own exceptions, for callers that carry on without a game.</summary>
    public EnvironmentSnapshot DiscoverEnvironmentRaw() =>
        new EnvironmentDiscovery(Log).Discover(
            Get("game-path"),
            Get("mo2-instance"),
            mo2ProfileOverride: Get("mo2-profile"));

    public CliException EnvironmentNotFound(Exception ex) =>
        new(ExitCodes.MissingPrerequisite, "environment-not-found",
            $"Could not find the game and mod-manager setup: {ex.Message}",
            "Point at it explicitly: --game-path <Skyrim Special Edition folder> for Vortex, or --mo2-instance <MO2 folder> "
            + "[--mo2-profile NAME] for Mod Organizer 2. 'fforge doctor' shows every check.",
            $"fforge {Spec.Name} --mo2-instance \"D:\\MO2\\Skyrim\" --mo2-profile Default");

    /// <summary>An existing input file, or a usage error that says where it looked.</summary>
    public string RequireFile(string optionName, string? example = null)
    {
        var value = Get(optionName) ?? throw CliException.Usage("missing-option", $"{Spec.Name} needs --{optionName}.");
        if (File.Exists(value)) return value;
        var full = Path.GetFullPath(value);
        var dir = Path.GetDirectoryName(full);
        var near = dir is not null && Directory.Exists(dir)
            ? Suggest.Nearest(Path.GetFileName(full), Directory.EnumerateFiles(dir).Select(Path.GetFileName).OfType<string>())
            : null;
        throw CliException.Usage("file-not-found",
            $"--{optionName}: no file at {full}"
            + (Directory.Exists(value) ? " (that is a folder)." : ".")
            + (near is not null ? $" Did you mean '{near}'?" : ""),
            $"Looked in {(dir is not null && Directory.Exists(dir) ? dir : $"{dir} (folder does not exist)")}; relative paths start at {Environment.CurrentDirectory}.",
            example ?? Spec.Examples.FirstOrDefault(e => e.Contains("--" + optionName, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The workspace folder builds stage into, as build and hub always used.</summary>
    public string WorkspaceRoot => Get("out") is { Length: > 0 } dir ? Path.GetFullPath(dir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FollowerForge", "workspace");
}
