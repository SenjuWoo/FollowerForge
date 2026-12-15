using FollowerForge.Domain;

namespace FollowerForge.ModManagers;

/// <summary>
/// Resolves files inside an MO2 instance the way the game would: enabled mods in
/// <see cref="EnvironmentSnapshot.Mo2ModPriority"/> order (last wins), then game Data.
/// </summary>
public static class Mo2PathResolver
{
    public const string OverwriteToken = "__mo2_overwrite__";

    public static string? ResolvePlugin(EnvironmentSnapshot env, string pluginFileName)
    {
        foreach (var modDir in EnumerateModDirsHighestFirst(env))
        {
            var candidate = Path.Combine(modDir, pluginFileName);
            if (File.Exists(candidate)) return candidate;
        }
        var inData = Path.Combine(env.GameDataPath, pluginFileName);
        return File.Exists(inData) ? inData : null;
    }

    /// <summary>
    /// Resolves many plugins at once: the highest-priority enabled mod folder holding each file,
    /// otherwise game Data. One pass over the mod folders instead of one per plugin.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ResolvePlugins(
        EnvironmentSnapshot env, IEnumerable<string> pluginFileNames)
    {
        var wanted = new HashSet<string>(pluginFileNames, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (env.Manager == ModManagerKind.Mo2)
        {
            // Lowest first, so a later (higher-priority) mod overwrites an earlier one.
            foreach (var (_, dir) in EnumerateModDirsLowestFirst(env))
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(file);
                    if (wanted.Contains(name) && IsPluginFile(name)) result[name] = file;
                }
            }
        }
        foreach (var name in wanted)
        {
            if (result.ContainsKey(name)) continue;
            var inData = Path.Combine(env.GameDataPath, name);
            if (File.Exists(inData)) result[name] = inData;
        }
        return result;
    }

    private static bool IsPluginFile(string name) =>
        name.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the plugin is available to the active manager the same way the game would see it.
    /// Vortex: deployed game Data. MO2: enabled mod folders / overwrite, then game Data.
    /// </summary>
    public static bool PluginIsInstalled(EnvironmentSnapshot env, string pluginFileName) =>
        env.Manager == ModManagerKind.Mo2
            ? ResolvePlugin(env, pluginFileName) is not null
            : File.Exists(Path.Combine(env.GameDataPath, pluginFileName));

    /// <summary>Data-relative file (e.g. meshes\…\x.nif) → absolute winning path, or null.</summary>
    public static string? ResolveRelative(EnvironmentSnapshot env, string dataRelativePath)
    {
        var rel = dataRelativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart('\\');
        foreach (var modDir in EnumerateModDirsHighestFirst(env))
        {
            var candidate = Path.Combine(modDir, rel);
            if (File.Exists(candidate)) return candidate;
        }
        var inData = Path.Combine(env.GameDataPath, rel);
        return File.Exists(inData) ? inData : null;
    }

    /// <summary>Mod directories from highest priority to lowest (for first-hit-wins scans).</summary>
    public static IEnumerable<string> EnumerateModDirsHighestFirst(EnvironmentSnapshot env)
    {
        if (env.Manager != ModManagerKind.Mo2) yield break;

        for (var i = env.Mo2ModPriority.Count - 1; i >= 0; i--)
        {
            var name = env.Mo2ModPriority[i];
            if (string.Equals(name, OverwriteToken, StringComparison.Ordinal))
            {
                var overwrite = ResolveOverwriteDir(env);
                if (overwrite is not null) yield return overwrite;
                continue;
            }
            var dir = Path.Combine(env.StagingPath, name);
            if (Directory.Exists(dir)) yield return dir;
        }
    }

    /// <summary>Enabled mod folders lowest → highest (for reverse-overwrite asset indexing).</summary>
    public static IEnumerable<(string ModName, string Dir)> EnumerateModDirsLowestFirst(EnvironmentSnapshot env)
    {
        if (env.Manager != ModManagerKind.Mo2) yield break;

        foreach (var name in env.Mo2ModPriority)
        {
            if (string.Equals(name, OverwriteToken, StringComparison.Ordinal))
            {
                var overwrite = ResolveOverwriteDir(env);
                if (overwrite is not null) yield return ("overwrite", overwrite);
                continue;
            }
            var dir = Path.Combine(env.StagingPath, name);
            if (Directory.Exists(dir)) yield return (name, dir);
        }
    }

    /// <summary>
    /// Uses <see cref="EnvironmentSnapshot.Mo2OverwritePath"/> when discovery set it from
    /// Settings/overwrite_directory; otherwise InstancePath\overwrite.
    /// </summary>
    public static string? ResolveOverwriteDir(EnvironmentSnapshot env)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(env.Mo2OverwritePath))
            candidates.Add(env.Mo2OverwritePath!);
        if (!string.IsNullOrWhiteSpace(env.InstancePath))
            candidates.Add(Path.Combine(env.InstancePath, "overwrite"));

        foreach (var path in candidates)
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (Directory.Exists(full)) return full;
            }
            catch (Exception)
            {
                // ignore bad paths
            }
        }
        return null;
    }
}
