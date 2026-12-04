using FollowerForge.AssetIndex;
using FollowerForge.Domain;
using FollowerForge.FaceGen;
using FollowerForge.ModManagers;
using FollowerForge.SkyrimRecords;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Serilog;

namespace FollowerForge.BuildPipeline;

/// <summary>
/// Finds the original meshes of the follower's head parts, so the FaceGen step can compare an
/// exported head with what the hair or head mod actually ships. Loose files are read where they
/// are (game Data, or the winning MO2 mod); a mesh packed in a BSA is unpacked into a private
/// temporary folder that is deleted afterwards. Nothing is ever written to Data or a mod folder.
/// </summary>
internal sealed class SourceMeshResolver(EnvironmentSnapshot env, CatalogDb? catalog, ILogger log) : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "FollowerForge", "meshes", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public string? Resolve(string dataRelativePath)
    {
        var rel = dataRelativePath.Replace('/', '\\').TrimStart('\\');
        if (_cache.TryGetValue(rel, out var known)) return known;
        var found = Loose(rel) ?? FromArchive(rel);
        if (found is null) log.Information("FaceGen: head part mesh {Path} is not in the load order", rel);
        _cache[rel] = found;
        return found;
    }

    private string? Loose(string rel)
    {
        if (env.Manager == ModManagerKind.Mo2 && Mo2PathResolver.ResolveRelative(env, rel) is { } mo2) return mo2;
        var dataRoot = Path.GetFullPath(env.GameDataPath).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(dataRoot, rel));
        // A record path with ".." must never read outside Data.
        return candidate.StartsWith(dataRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate) ? candidate : null;
    }

    private string? FromArchive(string rel)
    {
        if (catalog?.GetAsset(rel) is not { Container: AssetContainerKind.Bsa } asset) return null;
        var bsa = env.Manager == ModManagerKind.Mo2
            ? Mo2PathResolver.ResolveRelative(env, asset.ContainerName)
            : Path.Combine(env.GameDataPath, asset.ContainerName);
        if (bsa is null || !File.Exists(bsa)) return null;
        try
        {
            var reader = Archive.CreateReader(GameRelease.SkyrimSE, bsa);
            var wanted = CatalogDb.NormalizeRelPath(rel);
            var entry = reader.Files.FirstOrDefault(f => CatalogDb.NormalizeRelPath(f.Path) == wanted);
            if (entry is null) return null;
            var target = Path.Combine(_temp, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = entry.AsStream())
            using (var output = File.Create(target))
                input.CopyTo(output);
            return target;
        }
        catch (Exception ex)
        {
            log.Warning("FaceGen: could not unpack {Path} from {Bsa}: {Error}", rel, asset.ContainerName, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// The follower's head parts with every ExtraParts entry they pull in, each once. A part whose
    /// record cannot be read is skipped; the FaceGen step reports what it could not compare.
    /// </summary>
    public static IReadOnlyList<FaceGenSwapper.HeadPartSource> DescribeHeadParts(
        AppearanceSpec appearance, Func<string, HeadPartFacts?> facts)
    {
        var result = new List<FaceGenSwapper.HeadPartSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(appearance.HeadParts.Select(p => p.FormKey));
        while (queue.Count > 0 && result.Count < 64)
        {
            var key = queue.Dequeue();
            if (!seen.Add(key)) continue;
            HeadPartFacts? part;
            try { part = facts(key); }
            catch (Exception) { continue; }
            if (part is null || part.Missing || part.RecordUnreadable) continue;
            var plugin = part.PartOverriddenBy ?? (key.Split(':') is [_, var file] ? file : null);
            result.Add(new FaceGenSwapper.HeadPartSource(key, part.EditorId, part.Type, part.ModelPath, plugin));
            foreach (var extra in part.ExtraParts ?? []) queue.Enqueue(extra);
        }
        return result;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning("Could not remove temporary mesh folder {Dir}: {Error}", _temp, ex.Message);
        }
    }
}
