using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Cli.Core;
using FollowerForge.Domain;
using FollowerForge.ModManagers;
using FollowerForge.SkyrimRecords;
using Microsoft.Data.Sqlite;

namespace FollowerForge.Cli.Commands;

/// <param name="Status">ok, warn, fail or optional-missing.</param>
public sealed record DoctorCheck(string Group, string Name, string Status, string Detail, string? Fix);

public sealed record EmbeddedResource(string Name, long Bytes, string Sha256);

public sealed record DoctorData(
    string Version,
    int Failed,
    int Warnings,
    int OptionalMissing,
    IReadOnlyList<DoctorCheck> Checks,
    IReadOnlyList<EmbeddedResource> EmbeddedScripts);

/// <summary>
/// doctor: every health check in one run, split by cause, each failure with a one-line fix. Needs
/// no game to run and never throws: a check that crashes reports itself as failed.
/// </summary>
public static class Doctor
{
    public const string Toolchain = "Toolchain";
    public const string Game = "Game and mod manager";
    public const string Data = "FollowerForge data";

    public static int Run(CommandContext ctx)
    {
        var checks = new List<DoctorCheck>();
        var resources = new List<EmbeddedResource>();

        void Check(string group, string name, Func<DoctorCheck> probe)
        {
            try { checks.Add(probe()); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                checks.Add(new DoctorCheck(group, name, "fail", $"{ex.GetType().Name}: {ex.Message}",
                    "Unexpected; see the log for details."));
                ctx.Log.Warning(ex, "doctor check {Check} crashed", name);
            }
        }

        // ---- toolchain ------------------------------------------------------------------
        Check(Toolchain, "runtime", () => new DoctorCheck(Toolchain, "runtime", "ok",
            $"FollowerForge {AppVersion.Current} on {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture})",
            null));
        Check(Toolchain, "sqlite", () =>
        {
            // A real load of the native library on an in-memory database: no file is created.
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT sqlite_version()";
            return new DoctorCheck(Toolchain, "sqlite", "ok", $"SQLite {cmd.ExecuteScalar()} loaded (catalogue engine)", null);
        });
        Check(Toolchain, "niflycpp", () =>
        {
            var local = Path.Combine(AppContext.BaseDirectory, "niflycpp.dll");
            if ((File.Exists(local) && NativeLibrary.TryLoad(local, out var handle))
                || NativeLibrary.TryLoad("niflycpp", typeof(Doctor).Assembly, null, out handle))
            {
                NativeLibrary.Free(handle);
                return new DoctorCheck(Toolchain, "niflycpp", "ok", "niflycpp loaded (FaceGen head meshes)", null);
            }
            return new DoctorCheck(Toolchain, "niflycpp", "fail", $"niflycpp.dll did not load from {AppContext.BaseDirectory}",
                "Reinstall FollowerForge; the native NIF library is missing or blocked (and install the VC++ 2015-2022 x64 runtime).");
        });
        // Voice tools are optional: missing ones are reported, never failed.
        try
        {
            var voices = new VoiceModelCatalog(ctx.Get("xvasynth"));
            if (!voices.Installed)
                checks.Add(new DoctorCheck(Toolchain, "xvasynth", "optional-missing", $"not found at {voices.Root}",
                    "Optional, for spoken custom lines: install xVASynth (Steam) or pass --xvasynth DIR."));
            else
            {
                checks.Add(new DoctorCheck(Toolchain, "xvasynth", voices.Models.Count > 0 ? "ok" : "optional-missing",
                    $"{voices.Root} ({voices.Models.Count} Skyrim voice models)",
                    voices.Models.Count > 0 ? null : "Optional: download Skyrim voice models in xVASynth."));
                foreach (var (tool, path) in new[]
                         {
                             ("FaceFXWrapper", voices.FaceFxWrapper), ("FonixData.cdf", voices.FonixData),
                             ("xWMAEncode", voices.XwmaEncode), ("fuz_extractor", voices.FuzExtractor),
                         })
                    checks.Add(File.Exists(path)
                        ? new DoctorCheck(Toolchain, tool, "ok", path, null)
                        : new DoctorCheck(Toolchain, tool, "optional-missing", $"missing: {path}",
                            "Optional, for lip-sync: install xVASynth's lip_fuz plugin (FaceFXWrapper + FonixData.cdf)."));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            checks.Add(new DoctorCheck(Toolchain, "xvasynth", "optional-missing", $"could not be checked: {ex.Message}",
                "Optional: pass --xvasynth DIR."));
        }

        // ---- game and mod manager --------------------------------------------------------
        EnvironmentSnapshot? env = null;
        Check(Game, "discovery", () =>
        {
            try
            {
                env = ctx.DiscoverEnvironmentRaw();
                return new DoctorCheck(Game, "discovery", "ok", $"{env.ManagerLabel}", null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return new DoctorCheck(Game, "discovery", "fail", ex.Message,
                    "Point at your setup: --game-path <Skyrim Special Edition folder> (Vortex) or --mo2-instance <MO2 folder> --mo2-profile <name>.");
            }
        });
        if (env is { } e)
        {
            Check(Game, "game", () => File.Exists(Path.Combine(e.GameDataPath, "Skyrim.esm"))
                ? new DoctorCheck(Game, "game", "ok", e.GameRootPath, null)
                : new DoctorCheck(Game, "game", "fail", $"Skyrim.esm not found in {e.GameDataPath}",
                    "Pass --game-path with the folder that holds SkyrimSE.exe."));
            Check(Game, "manager", () => new DoctorCheck(Game, "manager", "ok",
                e.Manager == ModManagerKind.Mo2
                    ? $"MO2 instance {e.InstancePath}, profile {e.ActiveProfileId}"
                    : $"{e.ManagerLabel}, profile {e.ActiveProfileId} ({e.ActiveProfileReason}), staging {e.StagingPath}",
                null));
            Check(Game, "plugins", () => e.EnabledPluginCount > 0
                ? new DoctorCheck(Game, "plugins", "ok", $"{e.EnabledPluginCount} enabled (load order {e.LoadOrderCount})", null)
                : new DoctorCheck(Game, "plugins", "fail", "no enabled plugins",
                    "Deploy your mods in the mod manager (or pick the right --mo2-profile)."));
            if (e.Manager == ModManagerKind.Mo2)
                Check(Game, "plugin-view", () => Directory.Exists(e.PluginDataPath)
                    ? new DoctorCheck(Game, "plugin-view", "ok", e.PluginDataPath, null)
                    : new DoctorCheck(Game, "plugin-view", "fail", $"missing: {e.PluginDataPath}",
                        "Run any FollowerForge build once, or check that the MO2 mods folder is readable."));
            foreach (var w in e.Warnings)
                checks.Add(new DoctorCheck(Game, "environment", "warn", w, "See 'fforge env' for the full report."));
            Check(Game, "chargen", () =>
            {
                var discovery = new CharGenDiscovery(ctx.Log);
                var exports = discovery.Discover(e);
                return exports.Count > 0
                    ? new DoctorCheck(Game, "chargen", "ok",
                        $"{exports.Count} RaceMenu head export(s), {exports.Count(x => x.IsUsable)} usable", null)
                    : new DoctorCheck(Game, "chargen", "warn", "no RaceMenu head exports found",
                        discovery.EmptyCatalogueMessage(e).ReplaceLineEndings(" "));
            });
        }

        // ---- own data -------------------------------------------------------------------
        Check(Data, "catalogue", () =>
        {
            var path = ctx.DbPath;
            if (!File.Exists(path))
                return new DoctorCheck(Data, "catalogue", "fail", $"missing: {path}",
                    "Run 'fforge index' (needed for search, races, voices and edid: references).");
            var size = new FileInfo(path).Length;
            if (env is null)
                return new DoctorCheck(Data, "catalogue", "warn", $"{path} ({size / 1048576} MB); freshness unknown without a game setup",
                    "Fix discovery first, then 'fforge index --if-stale'.");
            try
            {
                return CatalogBuilder.IsFresh(env, path)
                    ? new DoctorCheck(Data, "catalogue", "ok", $"{path} ({size / 1048576} MB), up to date", null)
                    : new DoctorCheck(Data, "catalogue", "warn", $"{path} is older than your current deployment",
                        "Run 'fforge index --if-stale'.");
            }
            catch (Exception ex) when (CatalogDb.IsCacheFailure(ex))
            {
                return new DoctorCheck(Data, "catalogue", "fail", $"{path} is damaged ({ex.Message})",
                    "Run 'fforge index'; it moves the damaged file aside and rebuilds.");
            }
        });
        Check(Data, "location-library", () =>
        {
            var path = LocationLibraryBuilder.DefaultPath;
            if (!File.Exists(path))
                return new DoctorCheck(Data, "location-library", "warn", $"missing: {path}",
                    "Run 'fforge locations --scan' to place followers by name (Placement.LocationId).");
            try
            {
                var library = LocationLibraryBuilder.Load(path)!;
                return new DoctorCheck(Data, "location-library", "ok",
                    $"{library.Locations.Count} places from {library.ScannedPlugins} plugins, generated {library.GeneratedAtUtc}", null);
            }
            catch (System.Text.Json.JsonException ex)
            {
                return new DoctorCheck(Data, "location-library", "fail", $"{path} does not match the current schema ({ex.Message.Split(" Path:")[0]})",
                    "Run 'fforge locations --scan' to rebuild it.");
            }
        });
        Check(Data, "voice-coverage", () =>
        {
            var library = VoiceCoverageScanner.Load();
            return library is null
                ? new DoctorCheck(Data, "voice-coverage", "optional-missing", $"missing: {VoiceCoverageScanner.DefaultPath}",
                    "Optional: 'fforge voice-coverage --scan' shows which voices inherit extra dialogue.")
                : new DoctorCheck(Data, "voice-coverage", "ok",
                    $"{library.Voices.Count} voice types from {library.PluginsScanned} plugins, {library.BuiltUtc:yyyy-MM-dd}", null);
        });
        Check(Data, "embedded-scripts", () =>
        {
            var assembly = typeof(FollowerBuilder).Assembly;
            foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".pex", StringComparison.OrdinalIgnoreCase)).Order())
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                resources.Add(new EmbeddedResource(name, stream.Length, hash));
            }
            return resources.Count > 0
                ? new DoctorCheck(Data, "embedded-scripts", "ok",
                    string.Join(", ", resources.Select(r => $"{ShortName(r.Name)} {r.Sha256[..12]}")), null)
                : new DoctorCheck(Data, "embedded-scripts", "fail", "no compiled Papyrus scripts inside the build pipeline",
                    "Reinstall FollowerForge; this build is incomplete.");
        });
        Check(Data, "workspace", () =>
        {
            var root = AppUserSettings.Load().WorkspaceRoot ?? AppUserSettings.DefaultWorkspaceRoot;
            Directory.CreateDirectory(root);
            var probe = Path.Combine(root, $".doctor-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return new DoctorCheck(Data, "workspace", "ok", $"{root} (writable)", null);
        });
        Check(Data, "logs", () => new DoctorCheck(Data, "logs", "ok", CliLogging.LogDirectory, null));
        Check(Data, "settings", () =>
        {
            var problems = new List<string>();
            var path = AppUserSettings.SettingsPath();
            AppUserSettings.Load(warning: problems.Add);
            return problems.Count == 0
                ? new DoctorCheck(Data, "settings", "ok", File.Exists(path) ? path : $"{path} (not created yet; defaults apply)", null)
                : new DoctorCheck(Data, "settings", "warn", string.Join(" ", problems),
                    "Re-save the paths in the window's settings, or delete the file to use the defaults.");
        });

        var failed = checks.Count(c => c.Status == "fail");
        var warned = checks.Count(c => c.Status == "warn");
        var optional = checks.Count(c => c.Status == "optional-missing");
        Render(ctx.Out, checks, failed, warned, optional);
        foreach (var c in checks.Where(c => c.Status is "fail" or "warn"))
            ctx.Findings.Add(new CliFinding(c.Status == "fail" ? "error" : "warning", $"doctor-{c.Name}", $"{c.Detail}. Fix: {c.Fix}", c.Group));
        ctx.Data = new DoctorData(AppVersion.Current, failed, warned, optional, checks, resources);
        if (failed == 0) return ExitCodes.Ok;
        var first = checks.First(c => c.Status == "fail");
        return ctx.Fail(ExitCodes.MissingPrerequisite, "doctor-failed",
            $"{failed} check(s) failed; first: {first.Group} / {first.Name}: {first.Detail}", first.Fix, "fforge doctor");
    }

    private static string ShortName(string resource)
    {
        var parts = resource.Split('.');
        return parts.Length >= 2 ? parts[^2] : resource;
    }

    private static void Render(TextWriter o, List<DoctorCheck> checks, int failed, int warned, int optional)
    {
        o.WriteLine($"FollowerForge doctor {AppVersion.Current}");
        foreach (var group in checks.GroupBy(c => c.Group))
        {
            var mark = group.Any(c => c.Status == "fail") ? "[x]" : group.Any(c => c.Status == "warn") ? "[!]" : "[v]";
            o.WriteLine();
            o.WriteLine($"{mark} {group.Key}");
            foreach (var c in group)
            {
                var tag = c.Status switch { "ok" => "ok  ", "warn" => "warn", "fail" => "FAIL", _ => "opt " };
                o.WriteLine($"    {tag} {c.Name,-17} {c.Detail}");
                if (c.Fix is not null && c.Status != "ok") o.WriteLine($"         {"",-17} fix: {c.Fix}");
            }
        }
        o.WriteLine();
        o.WriteLine(failed == 0
            ? $"No issues that block a build. {warned} warning(s), {optional} optional item(s) missing."
            : $"{failed} check(s) failed, {warned} warning(s), {optional} optional item(s) missing.");
    }
}
