using System.Text.Json;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;
using FollowerForge.Domain;

namespace FollowerForge.Cli.Commands;

public sealed record DeterminismData(bool Identical, string HashA, string HashB);

public sealed record BuildData(
    bool Success,
    string Name,
    string Plugin,
    string NpcFormKey,
    string OutputDirectory,
    string PluginPath,
    string? ManifestPath,
    IReadOnlyList<string> Masters,
    string FaceGenStatus,
    string FaceGenSummary,
    string? ZipPath,
    DeterminismData? Determinism,
    IReadOnlyList<ResolvedReference> ResolvedReferences);

public sealed record BatchData(int Succeeded, int Failed, IReadOnlyList<BatchBuilder.BatchItemResult> Items);

public sealed record HubData(bool Success, string Name, string Plugin, string PluginPath, string OutputDirectory);

public sealed record VerifyData(bool Ok, string Plugin, string Path);

/// <summary>build, character build, batch, hub, verify: producing and gating plugins.</summary>
public static class BuildCommands
{
    /// <summary>`build` and `character build`: compile + validate + publish one follower.</summary>
    public static int Build(CommandContext ctx)
    {
        var profilePath = ctx.RequireFile("profile", "fforge build --profile follower.json");

        CatalogDb? catalog = ctx.TryOpenCatalogue();
        try
        {
            // The same check as `character validate`, before anything is built: a profile it
            // rejects stops here with exit 6 and every failure, never half-built or as exit 70.
            var (profile, resolved) = Profiles.Gate(ctx, File.ReadAllText(profilePath), profilePath, catalog);
            // --face <ExportName> overrides the profile's CharGen appearance for a quick FaceGen build.
            if (ctx.Get("face") is { } faceName)
                profile = profile with { Appearance = profile.Appearance with { CharGenExportName = faceName } };
            var env = ctx.DiscoverEnvironment();

            var result = Guarded(ctx, profilePath,
                () => new FollowerBuilder(ctx.Log).Build(profile, env, ctx.WorkspaceRoot, location: null, catalog));
            var o = ctx.Out;
            o.WriteLine();
            o.WriteLine($"Follower : {result.Manifest.Name}");
            o.WriteLine($"Plugin   : {result.Manifest.PluginName}  NPC {result.Manifest.NpcFormKey}");
            o.WriteLine($"Output   : {result.OutputDirectory}");
            o.WriteLine($"Masters  : {string.Join(", ", result.Manifest.Masters)}");
            o.WriteLine($"FaceGen  : {FaceGenPlayerText.Summary(result.Manifest.FaceGenStatus)}");
            foreach (var f in result.Validation.Findings)
                o.WriteLine($"  [{f.Severity}] {f.Code}: {f.Message}");
            ctx.AddFindings(result.Validation.Findings);

            string? zip = null;
            if (result.Success && ctx.Has("zip"))
            {
                zip = Guarded(ctx, profilePath,
                    () => new VortexPackager(ctx.Log).Package(result.OutputDirectory, Path.GetFileNameWithoutExtension(profile.PluginName)));
                o.WriteLine($"Package  : {zip}");
            }
            DeterminismData? determinism = null;
            var exit = result.Success ? ExitCodes.Ok : ExitCodes.BuildFailed;
            if (result.Success && ctx.Has("verify-deterministic"))
            {
                var det = Guarded(ctx, profilePath, () => new DeterminismVerifier(ctx.Log).Verify(profile, env, location: null, catalog));
                o.WriteLine($"Rebuild  : {(det.Identical ? "DETERMINISTIC (byte-identical)" : "NON-DETERMINISTIC!")}  {det.HashA[..16]}");
                determinism = new DeterminismData(det.Identical, det.HashA, det.HashB);
                if (!det.Identical) exit = ExitCodes.GateFailed;
            }

            ctx.Data = new BuildData(result.Success, result.Manifest.Name, result.Manifest.PluginName, result.Manifest.NpcFormKey,
                result.OutputDirectory, result.PluginPath, PackageLayout.Find(result.OutputDirectory, PackageLayout.ManifestFile),
                result.Manifest.Masters, result.Manifest.FaceGenStatus, FaceGenPlayerText.Summary(result.Manifest.FaceGenStatus),
                zip, determinism, resolved);

            if (exit == ExitCodes.GateFailed)
                return ctx.Fail(exit, "non-deterministic", "Two builds of the same profile were not byte-identical.",
                    "Report it with both build folders; the published build is still usable.");
            o.WriteLine(result.Success ? "BUILD OK (published)" : "BUILD FAILED (not published)");
            if (!result.Success)
                return ctx.Fail(exit, "build-failed", "The follower failed validation and was not published.",
                    "The error findings say what to fix. 'fforge character validate --file <profile>' checks the profile without building.",
                    $"fforge character validate --file {Quote(profilePath)}");
            return exit;
        }
        finally
        {
            catalog?.Dispose();
        }
    }

    public static int Batch(CommandContext ctx)
    {
        var profilesPath = ctx.Get("profiles")!;
        IReadOnlyList<FollowerProfile> profiles;
        try
        {
            profiles = BatchBuilder.LoadProfiles(profilesPath);
        }
        catch (FileNotFoundException)
        {
            throw CliException.Usage("file-not-found",
                $"--profiles: no file or folder at {Path.GetFullPath(profilesPath)}.",
                $"Give a profile JSON file or a folder of them; relative paths start at {Environment.CurrentDirectory}.",
                "fforge batch --profiles .\\followers");
        }
        catch (JsonException ex)
        {
            var issue = ProfileReader.FromJsonException(ex);
            throw CliException.Usage("profile-invalid", $"A profile in {profilesPath} is not valid: {issue.Message}",
                issue.Fix, "fforge character validate --file <that profile>.json");
        }
        if (profiles.Count == 0)
        {
            ctx.Err.WriteLine("No profiles found.");
            return ctx.Fail(ExitCodes.MissingPrerequisite, "no-profiles", $"No profiles found in {profilesPath}.",
                "Put *.json profiles (or built follower folders) there.", "fforge character new --name Aria --out followers\\aria.json");
        }

        CatalogDb? catalog = ctx.TryOpenCatalogue();
        try
        {
            // Every profile passes the validation gate before the first one is built, so a batch
            // never stops halfway through on a profile that could have been rejected up front.
            var resolved = new List<FollowerProfile>();
            foreach (var p in profiles)
                resolved.Add(Profiles.Gate(ctx, JsonSerializer.Serialize(p, ProfileIo.Options), $"Profile '{p.Name}' in {profilesPath}",
                    catalog, example: "fforge character validate --file <that profile>.json --json").Profile);
            var env = ctx.DiscoverEnvironment();

            var result = Guarded(ctx, profilesPath, () => new BatchBuilder(ctx.Log).Build(resolved, env, ctx.WorkspaceRoot, catalog));
            ctx.Out.WriteLine();
            ctx.Out.WriteLine($"=== Batch: {result.Succeeded}/{result.Items.Count} succeeded ===");
            foreach (var item in result.Items)
                ctx.Out.WriteLine($"  [{(item.Success ? "OK " : "FAIL")}] {item.Name}  " +
                                  $"({item.Errors} err, {item.Warnings} warn)  {item.OutputDirectory}");
            ctx.Data = new BatchData(result.Succeeded, result.Failed, result.Items);
            return result.Failed == 0
                ? ExitCodes.Ok
                : ctx.Fail(ExitCodes.BuildFailed, "build-failed", $"{result.Failed} of {result.Items.Count} followers failed to build.",
                    "Build the failing one alone for its findings: fforge build --profile <file> --json");
        }
        finally { catalog?.Dispose(); }
    }

    public static int Hub(CommandContext ctx)
    {
        var hubName = ctx.Get("name")!;
        var env = ctx.DiscoverEnvironment();
        var result = new HubBuilder(ctx.Log).Build(hubName, env, ctx.WorkspaceRoot);
        var o = ctx.Out;
        o.WriteLine();
        o.WriteLine($"Hub      : {hubName}");
        o.WriteLine($"Plugin   : {Path.GetFileName(result.PluginPath)}");
        o.WriteLine($"Output   : {result.OutputDirectory}");
        foreach (var f in result.Validation.Findings)
            o.WriteLine($"  [{f.Severity}] {f.Code}: {f.Message}");
        ctx.AddFindings(result.Validation.Findings);
        o.WriteLine(result.Success ? "HUB OK (published)" : "HUB FAILED");
        ctx.Data = new HubData(result.Success, hubName, Path.GetFileName(result.PluginPath), result.PluginPath, result.OutputDirectory);
        return result.Success
            ? ExitCodes.Ok
            : ctx.Fail(ExitCodes.BuildFailed, "build-failed", "The hub failed validation and was not published.", "See the error findings.");
    }

    /// <summary>
    /// Gates one plugin file on its own bytes. Exists so a release archive can be checked as it will
    /// ship — the copy inside the zip — instead of trusting the working tree it was built from.
    /// </summary>
    public static int Verify(CommandContext ctx)
    {
        var path = ctx.RequireFile("plugin", "fforge verify --plugin FF_Aria.esp");
        var report = new ValidationReport();
        Validation.EspHeaderValidator.Validate(path, report);
        ctx.Out.WriteLine($"Plugin : {Path.GetFileName(path)}");
        foreach (var f in report.Findings)
            ctx.Out.WriteLine($"  [{f.Severity}] {f.Code}: {f.Message}");
        ctx.AddFindings(report.Findings);
        var ok = !report.HasErrors;
        ctx.Out.WriteLine(ok ? "PLUGIN OK" : "PLUGIN FAILED");
        ctx.Data = new VerifyData(ok, Path.GetFileName(path), Path.GetFullPath(path));
        return ok
            ? ExitCodes.Ok
            : ctx.Fail(ExitCodes.GateFailed, "gate-failed", $"{Path.GetFileName(path)} failed the ship gate.", "See the error findings.");
    }

    /// <summary>
    /// Input the gate cannot foresee (a path the builder rejects, a file another program holds open)
    /// stops the build with exit 5 and a message instead of exit 70: it is not a FollowerForge bug.
    /// The stack trace still goes to the log file.
    /// </summary>
    private static T Guarded<T>(CommandContext ctx, string source, Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ctx.Log.ForContext(CliLogging.FileOnlyProperty, true).Error(ex, "Build of {Source} stopped", source);
            throw new CliException(ExitCodes.BuildFailed, "build-stopped",
                $"{source}: the build stopped: {ex.Message}",
                ex is ArgumentException
                    ? "The profile holds a value the builder cannot use. 'fforge character validate' names most of these; the log file has the details."
                    : "A file or folder could not be read or written: close programs holding it (the game, a mod manager, an editor) and check the disk has room.",
                $"fforge character validate --file {Quote(source)} --json");
        }
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}

/// <summary>Profile loading and checking shared by build, batch and the authoring commands.</summary>
internal static class Profiles
{
    /// <summary>Reads a profile; a JSON problem becomes a usage error with line, column and pointer.</summary>
    public static FollowerProfile Load(CommandContext ctx, string path)
    {
        var read = ProfileReader.Read(File.ReadAllText(path));
        if (read.Error is { } e)
        {
            foreach (var issue in read.Errors)
                ctx.Findings.Add(new CliFinding("error", issue.Code, $"{issue.Message} {issue.Fix}", issue.Path));
            throw CliException.Usage(e.Code == "required-missing" ? "profile-incomplete" : "profile-invalid",
                $"{path}: {e.Message}", e.Fix, $"fforge character validate --file {Quote(path)}");
        }
        foreach (var u in read.UnknownProperties)
        {
            ctx.Err.WriteLine($"warning[{u.Code}] {u.Path}: {u.Message} {u.Fix}");
            ctx.Findings.Add(new CliFinding("warning", u.Code, u.Message + " " + u.Fix, u.Path));
        }
        return read.Profile!;
    }

    /// <summary>
    /// Runs the profile linter with the location library and xVASynth this machine has (the same
    /// inputs the build uses unless overridden by --library / --xvasynth).
    /// </summary>
    public static ProfileLintReport Lint(CommandContext ctx, string json, CatalogDb? catalog, bool unknownPropertiesFail,
        out LocationLibrary? library, out VoiceModelCatalog voices)
    {
        library = null;
        var libraryPath = ctx.Get("library") ?? LocationLibraryBuilder.DefaultPath;
        try
        {
            library = LocationLibraryBuilder.Load(libraryPath);
        }
        catch (JsonException)
        {
            ctx.Findings.Add(new CliFinding("warning", "location-library-unreadable",
                $"The location library at {libraryPath} cannot be read; run 'fforge locations --scan'."));
        }
        voices = new VoiceModelCatalog(ctx.Get("xvasynth"));
        return new ProfileLinter(catalog, library, voices).Lint(json, unknownPropertiesFail);
    }

    /// <summary>
    /// The build gate: the `character validate` checks, run before anything is built. Failures stop
    /// the command with exit 6 and every failure (pointer, code, fix) on stderr and in the envelope;
    /// unknown property names only warn here, so profiles that built before keep building. Returns
    /// the profile with edid: references resolved.
    /// </summary>
    public static (FollowerProfile Profile, IReadOnlyList<ResolvedReference> Resolved) Gate(
        CommandContext ctx, string json, string source, CatalogDb? catalog, string? example = null)
    {
        var report = Lint(ctx, json, catalog, unknownPropertiesFail: false, out _, out _);
        if (report.NeedsCatalogue) throw ctx.MissingCatalogue(ctx.DbPath, $"{source} uses edid: references");

        foreach (var w in report.Warnings)
        {
            ctx.Err.WriteLine($"warning[{w.Code}] {Pointer(w.Path)}: {w.Message} {w.Fix}");
            ctx.Findings.Add(new CliFinding("warning", w.Code, $"{w.Message} {w.Fix}", w.Path));
        }
        if (report.Failures.Count > 0)
        {
            ctx.Err.WriteLine($"{source}: {report.Failures.Count} problem(s); nothing was built.");
            foreach (var f in report.Failures)
            {
                ctx.Err.WriteLine($"  FAIL {f.Code} at {Pointer(f.Path)}: {f.Message}");
                ctx.Err.WriteLine($"       fix: {f.Fix}");
                ctx.Findings.Add(new CliFinding("error", f.Code, $"{f.Message} {f.Fix}", f.Path));
            }
            var first = report.Failures[0];
            throw new CliException(ExitCodes.GateFailed, "validation-failed",
                $"{source}: {report.Failures.Count} problem(s) found before building; first at {Pointer(first.Path)}: {first.Message}",
                first.Fix,
                example ?? $"fforge character validate --file {Quote(source)} --json",
                new { failures = report.Failures, warnings = report.Warnings });
        }
        foreach (var r in report.Resolved)
            ctx.Log.Information("Resolved {Reference} at {Pointer} to {FormKey}", r.Reference, r.Pointer, r.FormKey);
        return (report.Profile!, report.Resolved);
    }

    public static string Pointer(string p) => p.Length == 0 ? "/" : p;

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}
