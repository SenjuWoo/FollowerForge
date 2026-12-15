using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;
using FollowerForge.ModManagers;
using FollowerForge.SkyrimRecords;

namespace FollowerForge.Cli.Commands;

public sealed record ListData(int Total, int NeedsRebuild, IReadOnlyList<LibraryEntry> Followers, IReadOnlyList<string> Problems);

public sealed record RebuiltFollower(string Name, bool Success, int Errors, int Warnings, string OutputDirectory, string? ZipPath);
public sealed record RebuildData(int Succeeded, int Failed, IReadOnlyList<RebuiltFollower> Followers);

public sealed record PackData(string ZipPath, IReadOnlyList<string> Followers, int Files, int Merged);

public sealed record RepairData(
    bool Changed,
    string? OutputPath,
    IReadOnlyList<string> Changes,
    IReadOnlyList<string> Unresolved,
    bool GateOk,
    bool WorldspacesRepaired);

/// <summary>list, rebuild, pack, repair: the followers a user has already built.</summary>
public static class LibraryCommands
{
    private static IReadOnlyList<string> Roots(CommandContext ctx) =>
        ctx.Get("builds") is { } dir
            ? [dir]
            : FollowerLibrary.BuildRoots(AppUserSettings.Load().WorkspaceRoot);

    /// <summary>list [--builds DIR] — the followers this user has built, and which need a rebuild.</summary>
    public static int List(CommandContext ctx)
    {
        var problems = new List<string>();
        var entries = FollowerLibrary.Scan(Roots(ctx), problems);
        var o = ctx.Out;
        foreach (var e in entries)
            o.WriteLine($"{(e.NeedsRebuild ? "[REBUILD]" : "[ok]     ")} {Text.Trim(e.Name, 28),-28} {e.PluginName,-26} "
                        + $"{e.BuiltUtc:yyyy-MM-dd}  {e.FolderPath}");
        foreach (var p in problems)
        {
            o.WriteLine($"WARNING: {p}");
            ctx.Findings.Add(new CliFinding("warning", "profile-unreadable", p));
        }
        o.WriteLine($"\n{entries.Count} follower(s), {entries.Count(e => e.NeedsRebuild)} built before 3.8.0 "
                    + "(speed multiplier 0) — run 'rebuild' to fix them.");
        ctx.Data = new ListData(entries.Count, entries.Count(e => e.NeedsRebuild), entries, problems);
        return ExitCodes.Ok;
    }

    /// <summary>
    /// rebuild [--builds DIR] [--only-needed] [--zip] — rebuilds every follower found, each into the
    /// folder it was found in, from its own rebuild-profile.json.
    /// </summary>
    public static int Rebuild(CommandContext ctx)
    {
        var entries = FollowerLibrary.Scan(Roots(ctx));
        if (ctx.Has("only-needed")) entries = entries.Where(e => e.NeedsRebuild).ToList();
        if (entries.Count == 0)
        {
            ctx.Out.WriteLine("No built followers found.");
            ctx.Data = new RebuildData(0, 0, []);
            return ctx.Fail(ExitCodes.MissingPrerequisite, "no-followers", "No built followers found.",
                "Point at the folder that holds them with --builds DIR.", "fforge rebuild --builds \"D:\\Followers\"");
        }

        var env = ctx.DiscoverEnvironment();
        var workspace = ctx.Get("out") ?? AppUserSettings.DefaultWorkspaceRoot;
        var catalog = ctx.TryOpenCatalogue();
        try
        {
            var result = new BatchBuilder(ctx.Log).Rebuild(entries, env, workspace, catalog);
            var o = ctx.Out;
            o.WriteLine();
            o.WriteLine($"=== Rebuilt {result.Succeeded}/{result.Items.Count} ===");
            var followers = new List<RebuiltFollower>();
            foreach (var item in result.Items)
            {
                o.WriteLine($"  [{(item.Success ? "OK " : "FAIL")}] {item.Name}  ({item.Errors} err, {item.Warnings} warn)  {item.OutputDirectory}");
                string? zip = null;
                if (item.Success && ctx.Has("zip"))
                {
                    zip = new VortexPackager(ctx.Log).Package(item.OutputDirectory, item.Name);
                    o.WriteLine($"         zip: {zip}");
                }
                followers.Add(new RebuiltFollower(item.Name, item.Success, item.Errors, item.Warnings, item.OutputDirectory, zip));
            }
            ctx.Data = new RebuildData(result.Succeeded, result.Failed, followers);
            return result.Failed == 0
                ? ExitCodes.Ok
                : ctx.Fail(ExitCodes.BuildFailed, "build-failed", $"{result.Failed} of {result.Items.Count} followers failed to rebuild.",
                    "Rebuild the failing one alone for its findings: fforge build --profile <its rebuild-profile.json> --json");
        }
        finally { catalog?.Dispose(); }
    }

    /// <summary>pack --out FILE.zip --follower DIR [--follower DIR …] | --builds DIR</summary>
    public static int Pack(CommandContext ctx)
    {
        var zip = ctx.Get("out")!;
        if (!zip.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw CliException.Usage("bad-value", $"--out must name a .zip file, not '{zip}'.", null,
                "fforge pack --out MyFollowers.zip --builds \"D:\\Followers\"");
        var folders = ctx.All("follower").ToList();
        if (folders.Count == 0 && ctx.Get("builds") is { } builds)
            folders = FollowerLibrary.Scan([builds]).Select(e => e.FolderPath).ToList();
        if (folders.Count == 0)
            throw CliException.Usage("missing-option", "Name the followers with --follower DIR (repeatable) or --builds DIR.",
                "'fforge list' shows the folders of every follower you have built.",
                "fforge pack --out MyFollowers.zip --follower \"D:\\Followers\\Aria\" --follower \"D:\\Followers\\Lydia\"");
        try
        {
            var result = new FollowerPackager(ctx.Log).Pack(folders, zip);
            ctx.Out.WriteLine($"Pack     : {result.ZipPath}");
            foreach (var f in result.Followers) ctx.Out.WriteLine($"  - {f}");
            ctx.Out.WriteLine($"Files    : {result.Files} ({result.Merged} merged)");
            ctx.Data = new PackData(result.ZipPath, result.Followers, result.Files, result.Merged);
            return ExitCodes.Ok;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException)
        {
            throw new CliException(ExitCodes.BuildFailed, "pack-failed", ex.Message,
                "Nothing was written. Pack followers with distinct plugin names, each from its own built folder.");
        }
    }

    /// <summary>repair --plugin FILE [--out DIR] — fixes what builds before 3.8.0 wrote wrong.</summary>
    public static int Repair(CommandContext ctx)
    {
        var plugin = ctx.RequireFile("plugin", "fforge repair --plugin FF_Aria.esp");
        var outDir = ctx.Get("out") ?? Path.Combine(AppUserSettings.DefaultWorkspaceRoot, "repaired");
        var o = ctx.Out;

        Func<Mutagen.Bethesda.Plugins.FormKey, Mutagen.Bethesda.Skyrim.IWorldspaceGetter?>? worldspaces = null;
        CellSourceResolver? resolver = null;
        try
        {
            var env = ctx.DiscoverEnvironmentRaw();
            resolver = new CellSourceResolver(FollowerBuilder.EnsurePluginReadRoot(env, ctx.Log), ctx.Log,
                mk => Mo2PathResolver.ResolvePlugin(env, mk.FileName.String));
            worldspaces = resolver.ResolveWorldspace;
        }
        catch (Exception ex)
        {
            // Repair works without a game; only worldspace records need one.
            var reason = ex.Message;
            o.WriteLine($"No game setup found ({reason}); worldspace records will not be repaired.");
            ctx.Findings.Add(new CliFinding("warning", "environment-not-found", $"No game setup found ({reason}); worldspace records were not repaired."));
        }

        try
        {
            var result = new PluginRepairer(ctx.Log).Repair(plugin, outDir, worldspaces);
            foreach (var c in result.Changes) o.WriteLine($"  fixed   {c}");
            foreach (var u in result.Unresolved) o.WriteLine($"  left    {u}");
            foreach (var f in result.Gate.Findings) o.WriteLine($"  [{f.Severity}] {f.Code}: {f.Message}");
            ctx.AddFindings(result.Gate.Findings);
            ctx.Data = new RepairData(result.Changed, result.OutputPath, result.Changes, result.Unresolved, !result.Gate.HasErrors,
                worldspaces is not null);
            if (!result.Changed)
            {
                o.WriteLine("Nothing to repair.");
                return ExitCodes.Ok;
            }
            o.WriteLine($"Repaired : {result.OutputPath}");
            o.WriteLine("Replace the plugin in your installed follower with this file. The original was not changed.");
            return result.Gate.HasErrors
                ? ctx.Fail(ExitCodes.GateFailed, "gate-failed", "The repaired plugin failed the ship gate.", "See the error findings.")
                : ExitCodes.Ok;
        }
        finally { resolver?.Dispose(); }
    }
}
