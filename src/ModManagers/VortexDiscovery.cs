using FollowerForge.Domain;
using Serilog;

namespace FollowerForge.ModManagers;

/// <summary>
/// Read-only discovery of the Vortex + Skyrim SE environment. Nothing here writes anything.
/// </summary>
public sealed class VortexDiscovery(ILogger log)
{
    public const string GameId = "skyrimse";

    /// <summary>Well-known default game location. Only one of several candidates — see
    /// <see cref="GameRootResolver"/>, because plenty of people keep Steam off C:.</summary>
    public static string DefaultGameRoot => GameRootResolver.DefaultGameRoot;

    /// <param name="gameRootOverride">Explicit game root (CLI --game-path); wins over defaults.</param>
    /// <param name="selection">
    /// Manual paths from Settings → Vortex setup (Vortex folder, optional staging folder and game
    /// root), or null for automatic detection under %APPDATA%\Vortex.
    /// </param>
    public EnvironmentSnapshot Discover(string? gameRootOverride = null, VortexUserSelection? selection = null)
    {
        var warnings = new List<string>();

        var vortexGamePath = ResolveVortexFolder(selection?.VortexFolder);
        if (!Directory.Exists(vortexGamePath))
            throw new DirectoryNotFoundException(
                $"Vortex game folder not found: {vortexGamePath}. Choose your Skyrim SE Vortex folder "
                + "(the one with profiles\\ and mods\\) in Settings → Vortex setup.");

        string? configuredStaging = string.IsNullOrWhiteSpace(selection?.StagingFolder)
            ? null
            : Path.GetFullPath(selection.StagingFolder.Trim().Trim('"'));
        var stagingPath = configuredStaging ?? Path.Combine(vortexGamePath, "mods");
        if (configuredStaging is not null && !Directory.Exists(configuredStaging))
            warnings.Add($"The staging folder you chose does not exist: {configuredStaging}");
        var profilesPath = Path.Combine(vortexGamePath, "profiles");

        var gameRoot = ResolveGameRoot(gameRootOverride ?? selection?.GameRoot, warnings);
        var dataPath = Path.Combine(gameRoot, "Data");

        var runtimePluginsTxt = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Skyrim Special Edition", "plugins.txt");

        // Deployment manifest header: authoritative staging/target cross-check.
        string? method = null;
        long deployTime = 0;
        var manifestPath = DeploymentManifest.Locate(dataPath);
        if (manifestPath is null)
        {
            warnings.Add($"No {DeploymentManifest.FileName} in {dataPath} — is the modpack deployed?");
        }
        else
        {
            var header = DeploymentManifest.ReadHeader(manifestPath);
            method = header.DeploymentMethod;
            deployTime = header.DeploymentTimeUtcMs;
            if (header.GameId is not null && !string.Equals(header.GameId, GameId, StringComparison.OrdinalIgnoreCase))
                warnings.Add($"Deployment manifest gameId '{header.GameId}' != '{GameId}'.");
            if (header.StagingPath is not null &&
                !PathsEqual(header.StagingPath, stagingPath))
            {
                // A staging folder chosen in Vortex setup wins over the deployed manifest; the
                // automatic value (APPDATA\Vortex\skyrimse\mods) may be wrong for custom setups,
                // where the manifest records the real one.
                if (configuredStaging is not null)
                {
                    warnings.Add($"Manifest stagingPath '{header.StagingPath}' differs from the staging folder you chose "
                        + $"({stagingPath}) — using the chosen one.");
                }
                else
                {
                    warnings.Add($"Manifest stagingPath '{header.StagingPath}' differs from '{stagingPath}' — using manifest value.");
                    stagingPath = header.StagingPath;
                }
            }
            if (header.TargetPath is not null && !PathsEqual(header.TargetPath, dataPath))
                warnings.Add($"Manifest targetPath '{header.TargetPath}' differs from resolved Data path '{dataPath}'.");
        }

        var (activeProfile, reason) = ActiveProfileDetector.Detect(profilesPath, runtimePluginsTxt, warnings);

        var enabledCount = 0;
        var loadOrderCount = 0;
        if (activeProfile is not null)
        {
            var profDir = Path.Combine(profilesPath, activeProfile);
            var pluginsTxt = Path.Combine(profDir, "plugins.txt");
            if (File.Exists(pluginsTxt))
                enabledCount = PluginLists.ParsePluginsTxt(pluginsTxt).Count(e => e.Enabled);
            var loadOrderTxt = Path.Combine(profDir, "loadorder.txt");
            if (File.Exists(loadOrderTxt))
                loadOrderCount = PluginLists.ParseLoadOrderTxt(loadOrderTxt).Count;
        }

        var stagingModCount = Directory.Exists(stagingPath)
            ? Directory.EnumerateDirectories(stagingPath).Count()
            : 0;

        var snapshot = new EnvironmentSnapshot
        {
            Manager = ModManagerKind.Vortex,
            ManagerLabel = "Vortex",
            GameRootPath = gameRoot,
            GameDataPath = dataPath,
            PluginDataPath = dataPath,
            InstancePath = vortexGamePath,
            StagingPath = stagingPath,
            ProfilesPath = profilesPath,
            RuntimePluginsTxtPath = runtimePluginsTxt,
            ActiveProfileId = activeProfile,
            ActiveProfileReason = reason,
            DeploymentMethod = method,
            DeploymentTimeUtcMs = deployTime,
            EnabledPluginCount = enabledCount,
            LoadOrderCount = loadOrderCount,
            StagingModCount = stagingModCount,
            Warnings = warnings,
        };

        log.Information("Environment: game={Game}, profile={Profile}, {Enabled} enabled plugins, {Mods} staging mods",
            gameRoot, activeProfile, enabledCount, stagingModCount);
        return snapshot;
    }

    /// <summary>Builds the write guard for a snapshot: game + staging + whole Vortex tree.</summary>
    public static WriteGuard CreateGuard(EnvironmentSnapshot env)
    {
        var guard = new WriteGuard();
        guard.Protect(env.GameRootPath);
        guard.Protect(env.StagingPath);
        guard.Protect(env.InstancePath);
        return guard;
    }

    /// <summary>
    /// The Vortex Skyrim SE data folder: the chosen folder itself, or its skyrimse subfolder when
    /// the Vortex root was picked, or %APPDATA%\Vortex\skyrimse when nothing was chosen.
    /// </summary>
    private static string ResolveVortexFolder(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vortex", GameId);

        var full = Path.GetFullPath(configured.Trim().Trim('"'));
        var nested = Path.Combine(full, GameId);
        if (!string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(full)), GameId,
                StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(nested))
            return nested;
        return full;
    }

    private string ResolveGameRoot(string? overridePath, List<string> warnings)
    {
        if (overridePath is not null && !GameRootResolver.HasData(overridePath))
            throw new DirectoryNotFoundException($"The game folder has no Data folder: {overridePath}");

        var found = GameRootResolver.Find(overridePath);
        if (found is not null) return found;

        throw new DirectoryNotFoundException(
            "Could not find Skyrim Special Edition on any drive (checked every Steam library). "
            + "Choose your Skyrim SE folder in Settings → Vortex setup, pass --game-path, or set "
            + "FFORGE_GAME_PATH to the folder containing SkyrimSE.exe.");
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
                      Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                      StringComparison.OrdinalIgnoreCase);
}
