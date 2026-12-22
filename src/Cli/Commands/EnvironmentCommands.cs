using System.Text.Json;
using FollowerForge.AssetIndex;
using FollowerForge.Cli.Core;
using FollowerForge.Domain;
using FollowerForge.ModManagers;
using FollowerForge.SkyrimRecords;

namespace FollowerForge.Cli.Commands;

public sealed record EnvData(
    EnvironmentSnapshot Environment,
    int CharGenExportCount,
    IReadOnlyList<CharGenExport> CharGenExports,
    string? CharGenEmptyMessage,
    string? ReportPath);

public sealed record DetectData(
    int EnabledPlugins,
    bool CatalogueUsed,
    IReadOnlyList<FrameworkHit> Frameworks,
    IReadOnlyList<BodySystemHit> BodySystems,
    string Guidance);

public sealed record FacesData(int Usable, int Total, IReadOnlyList<CharGenExport> Exports);

/// <summary>env, detect, faces: what the game setup looks like.</summary>
public static class EnvironmentCommands
{
    // The legacy `env --json FILE` report keeps its exact format (PascalCase, indented).
    private static readonly JsonSerializerOptions LegacyReport = new() { WriteIndented = true };

    public static int Env(CommandContext ctx)
    {
        var env = ctx.DiscoverEnvironment();
        var o = ctx.Out;

        o.WriteLine();
        o.WriteLine("=== FollowerForge — Environment ===");
        o.WriteLine($"Manager          : {env.ManagerLabel}");
        o.WriteLine($"Game root        : {env.GameRootPath}");
        o.WriteLine($"Instance         : {env.InstancePath}");
        o.WriteLine($"Mods / staging   : {env.StagingPath}  ({env.StagingModCount} mods)");
        o.WriteLine($"Active profile   : {env.ActiveProfileId}  ({env.ActiveProfileReason})");
        o.WriteLine($"Deployment       : {env.DeploymentMethod}, {DateTimeOffset.FromUnixTimeMilliseconds(env.DeploymentTimeUtcMs):yyyy-MM-dd HH:mm} UTC");
        o.WriteLine($"Enabled plugins  : {env.EnabledPluginCount} (load order {env.LoadOrderCount})");
        if (env.Manager == ModManagerKind.Mo2)
            o.WriteLine($"Plugin view      : {env.PluginDataPath}");

        var chargen = new CharGenDiscovery(ctx.Log).Discover(env);
        o.WriteLine($"CharGen exports  : {chargen.Count} ({chargen.Count(c => c.JslotPath != null)} with preset, {chargen.Count(c => c.TintDdsPath != null)} with tint)");
        string? emptyMessage = null;
        if (chargen.Count == 0)
        {
            emptyMessage = new CharGenDiscovery(ctx.Log).EmptyCatalogueMessage(env);
            o.WriteLine(emptyMessage);
        }

        foreach (var w in env.Warnings)
        {
            o.WriteLine($"WARNING: {w}");
            ctx.Findings.Add(new CliFinding("warning", "environment-warning", w));
        }

        // `env --json FILE` (legacy) and `env --out-json FILE` also write the full report to a file.
        var reportPath = ctx.Get("out-json") ?? ctx.Get("json");
        if (reportPath is not null)
        {
            var guard = EnvironmentDiscovery.CreateGuard(env);
            guard.EnsureWritable(reportPath);
            var payload = new { Environment = env, CharGenExports = chargen };
            File.WriteAllText(reportPath, JsonSerializer.Serialize(payload, LegacyReport));
            o.WriteLine($"Report written: {reportPath}");
        }

        ctx.Data = new EnvData(env, chargen.Count, chargen, emptyMessage, reportPath);
        return env.Warnings.Count == 0 ? ExitCodes.Ok : ExitCodes.Warnings;
    }

    public static int Detect(CommandContext ctx)
    {
        var env = ctx.DiscoverEnvironment();
        var (entries, _) = new LoadOrderBuilder(ctx.Log).BuildEntryList(env);
        var enabled = entries.Where(e => e.Enabled).Select(e => e.PluginFileName).ToList();

        var db = ctx.TryOpenCatalogue();
        // Detection uses folder-prefix checks (e.g. BodySlide's CalienteTools\BodySlide tree).
        Func<string, bool> assetExists = db is null ? _ => false : db.AssetPathPrefixExists;
        var stagingMods = Directory.Exists(env.StagingPath)
            ? Directory.EnumerateDirectories(env.StagingPath).Select(Path.GetFileName).Where(n => n != null).Select(n => n!)
            : [];

        var report = SkyrimRecords.Detection.Detect(enabled, assetExists, stagingMods);
        var usedCatalogue = db is not null;
        db?.Dispose();

        var o = ctx.Out;
        o.WriteLine();
        o.WriteLine("=== Follower frameworks ===");
        if (report.Frameworks.Count == 0) o.WriteLine("  (none detected)");
        foreach (var f in report.Frameworks)
            o.WriteLine($"  {f.Framework}  [{f.Plugin}]  — {f.Integration}");
        o.WriteLine("=== Body systems ===");
        if (report.BodySystems.Count == 0) o.WriteLine("  (none detected)");
        foreach (var b in report.BodySystems)
            o.WriteLine($"  {b.System}  ({b.Evidence})");
        o.WriteLine(report.Guidance);

        ctx.Data = new DetectData(enabled.Count, usedCatalogue, report.Frameworks, report.BodySystems, report.Guidance);
        return ExitCodes.Ok;
    }

    public static int Faces(CommandContext ctx)
    {
        var env = ctx.DiscoverEnvironment();
        var discovery = new CharGenDiscovery(ctx.Log);
        var faces = discovery.Discover(env)
            .OrderBy(f => f.IsUsable ? 0 : 1)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var o = ctx.Out;
        o.WriteLine();
        foreach (var f in faces)
        {
            var verdict = f.Blocker is { } why ? $"CANNOT BUILD - {why}" : "ready";
            var notes = f.QualityNotes.Count > 0 ? "  |  " + string.Join("; ", f.QualityNotes.Take(2)) : "";
            o.WriteLine($"  {(f.IsUsable ? "[ok]  " : "[fail]")} {Text.Trim(f.Name, 34),-34} {verdict}{notes}");
        }
        o.WriteLine($"\n{faces.Count(f => f.IsUsable)} of {faces.Count} exports are usable.");
        if (faces.Count == 0)
        {
            var why = discovery.EmptyCatalogueMessage(env).ReplaceLineEndings(" ")
                + " Export the head in RaceMenu (Sculpt tab, Export Head), then run this again.";
            o.WriteLine(why);
            ctx.Findings.Add(new CliFinding("warning", "no-head-exports", why));
        }

        ctx.Data = new FacesData(faces.Count(f => f.IsUsable), faces.Count, faces);
        return ExitCodes.Ok;
    }
}

/// <summary>Small text helpers shared by the human renderers.</summary>
internal static class Text
{
    public static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
