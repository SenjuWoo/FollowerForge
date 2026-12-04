using System.Text.Json;
using System.Text.Json.Serialization;
using FollowerForge.AssetIndex;
using FollowerForge.Domain;
using FollowerForge.ModManagers;
using FollowerForge.SkyrimRecords;
using Serilog;

namespace FollowerForge.BuildPipeline;

/// <summary>
/// Produces and loads the spawn-location library: the list of named, already-proven places a
/// follower can be put, harvested from the installed mods.
/// </summary>
public sealed class LocationLibraryBuilder(ILogger log)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FollowerForge", "locations.json");

    public LocationLibrary Build(EnvironmentSnapshot env, string? outputPath = null, string? dbPath = null)
    {
        outputPath ??= DefaultPath;
        var guard = EnvironmentDiscovery.CreateGuard(env);
        guard.EnsureWritable(outputPath);

        dbPath ??= CatalogBuilder.DefaultDbPath;
        CatalogDb? catalog = File.Exists(dbPath) ? new CatalogDb(dbPath, log) : null;
        if (catalog is null)
            log.Warning("No catalogue at {Db}; place names will fall back to EditorIDs. Run 'FollowerForge.Cli.exe index' for best results.", dbPath);

        try
        {
            // Plugin → Vortex staging mod, so the library can say which mod proved each spot.
            var pluginSourceMods = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var manifest = DeploymentManifest.Locate(env.GameDataPath);
            if (manifest is not null)
            {
                foreach (var entry in DeploymentManifest.ReadFiles(manifest))
                {
                    if (!entry.RelPath.Contains('\\') && IsPluginFile(entry.RelPath))
                        pluginSourceMods[entry.RelPath] = entry.SourceMod;
                }
            }

            var built = new LoadOrderBuilder(log).Build(env);
            var locations = new LocationScanner(log).Scan(
                built,
                cellNameLookup: catalog is null ? null : fk => catalog.GetRecord(fk)?.DisplayName,
                pluginSourceMods: pluginSourceMods);

            var library = new LocationLibrary
            {
                SchemaVersion = LocationLibrary.CurrentSchemaVersion,
                GeneratedAtUtc = DateTime.UtcNow.ToString("O"),
                ScannedPlugins = built.Entries.Count(e => e.Enabled),
                Locations = locations,
            };

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            // Written beside the target and swapped in, so a build reading the library while a scan
            // finishes sees the old file or the new one, never half of one.
            var temp = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(library, Json));
            File.Move(temp, outputPath, overwrite: true);
            log.Information("Location library written: {Path} ({Count} places)", outputPath, locations.Count);
            return library;
        }
        finally
        {
            catalog?.Dispose();
        }
    }

    /// <summary>Drops a stale library so the next Load rebuilds it from the current mods.</summary>
    public static void Invalidate(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // A locked file just means the old library stays; not worth failing a build over.
        }
    }

    /// <summary>
    /// The stored library, or null when there is none, it cannot be read, or an older version of
    /// the scanner wrote it — every caller treats null as "scan again".
    /// </summary>
    public static LocationLibrary? Load(string? path = null)
    {
        path ??= DefaultPath;
        if (!File.Exists(path)) return null;
        try
        {
            var library = JsonSerializer.Deserialize<LocationLibrary>(File.ReadAllText(path), Json);
            return library is null || library.SchemaVersion < LocationLibrary.CurrentSchemaVersion ? null : library;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Half-written by another FollowerForge window, or damaged: a rescan replaces it.
            return null;
        }
    }

    /// <summary>
    /// Name/area/mod search over the library, in library order (inns, cities, towns, farms and
    /// houses first). Dungeons and hostile camps are left out unless <paramref name="includeHostile"/>.
    /// </summary>
    public static IReadOnlyList<SpawnLocation> Search(LocationLibrary library, string? text, int limit = 40,
        LocationCategory? category = null, bool includeHostile = false)
    {
        IEnumerable<SpawnLocation> q = library.Locations;
        if (!includeHostile) q = q.Where(l => !l.Hostile);
        if (category is { } wanted) q = q.Where(l => l.Category == wanted);
        if (!string.IsNullOrWhiteSpace(text))
        {
            q = q.Where(l =>
                l.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (l.Area?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
                || (l.CellEditorId?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
                // "farm", "inn" ... find every place of that kind, named so or not.
                || l.Category.ToString().Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)
                || l.ProvenByMods.Any(m => m.Contains(text, StringComparison.OrdinalIgnoreCase)));
        }
        return q.Take(limit).ToList();
    }

    private static bool IsPluginFile(string name) =>
        name.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
}
