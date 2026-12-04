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
        var profile = Profiles.Load(ctx, profilePath);
        // --face <ExportName> overrides the profile's CharGen appearance for a quick FaceGen build.
        if (ctx.Get("face") is { } faceName)
            profile = profile with { Appearance = profile.Appearance with { CharGenExportName = faceName } };

        CatalogDb? catalog = ctx.TryOpenCatalogue();
        try
        {
            var (resolvedProfile, resolved) = Profiles.ResolveReferences(ctx, profile, catalog, profilePath);
            profile = resolvedProfile;
            var env = ctx.DiscoverEnvironment();

            var result = new FollowerBuilder(ctx.Log).Build(profile, env, ctx.WorkspaceRoot, location: null, catalog);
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
                zip = new VortexPackager(ctx.Log).Package(result.OutputDirectory, Path.GetFileNameWithoutExtension(profile.PluginName));
                o.WriteLine($"Package  : {zip}");
            }
            DeterminismData? determinism = null;
            var exit = result.Success ? ExitCodes.Ok : ExitCodes.BuildFailed;
            if (result.Success && ctx.Has("verify-deterministic"))
            {
                var det = new DeterminismVerifier(ctx.Log).Verify(profile, env, location: null, catalog);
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
            var resolved = new List<FollowerProfile>();
            foreach (var p in profiles)
                resolved.Add(Profiles.ResolveReferences(ctx, p, catalog, p.Name).Profile);
            var env = ctx.DiscoverEnvironment();

            var result = new BatchBuilder(ctx.Log).Build(resolved, env, ctx.WorkspaceRoot, catalog);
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

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}

/// <summary>Profile loading shared by build, batch and the authoring commands.</summary>
internal static class Profiles
{
    /// <summary>Reads a profile; a JSON problem becomes a usage error with line, column and pointer.</summary>
    public static FollowerProfile Load(CommandContext ctx, string path)
    {
        var read = ProfileReader.Read(File.ReadAllText(path));
        if (read.Error is { } e)
            throw CliException.Usage(e.Code == "required-missing" ? "profile-incomplete" : "profile-invalid",
                $"{path}: {e.Message}", e.Fix, $"fforge character validate --file {Quote(path)}");
        foreach (var u in read.UnknownProperties)
            ctx.Findings.Add(new CliFinding("warning", u.Code, u.Message + " " + u.Fix, u.Path));
        return read.Profile!;
    }

    /// <summary>
    /// Rewrites edid: references to FormKeys when the profile has any. Needs the catalogue (exit 4
    /// with the fix when missing); an unresolved name fails the gate (exit 6) with every problem listed.
    /// </summary>
    public static (FollowerProfile Profile, IReadOnlyList<ResolvedReference> Resolved) ResolveReferences(
        CommandContext ctx, FollowerProfile profile, CatalogDb? catalog, string source)
    {
        if (!ProfileReferenceResolver.HasEditorIdReferences(profile)) return (profile, []);
        if (catalog is null) throw ctx.MissingCatalogue(ctx.DbPath, $"{source} uses edid: references");
        var resolution = new ProfileReferenceResolver(catalog).Resolve(profile);
        if (resolution.Success)
        {
            foreach (var r in resolution.Resolved)
                ctx.Log.Information("Resolved {Reference} at {Pointer} to {FormKey}", r.Reference, r.Pointer, r.FormKey);
            return (resolution.Profile, resolution.Resolved);
        }
        foreach (var p in resolution.Problems)
            ctx.Findings.Add(new CliFinding("error", p.Code, $"{p.Message} {p.Fix}", p.Pointer + "/FormKey"));
        var first = resolution.Problems[0];
        throw new CliException(ExitCodes.GateFailed, "references-unresolved",
            $"{source}: {resolution.Problems.Count} edid: reference(s) could not be resolved. First, at {first.Pointer}: {first.Message}",
            first.Fix,
            $"fforge character validate --file {Quote(source)}",
            new { problems = resolution.Problems });
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
}
