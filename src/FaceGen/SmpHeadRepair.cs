using System.Text.RegularExpressions;
using FollowerForge.Domain;
using Serilog;

namespace FollowerForge.FaceGen;

/// <summary>
/// Repairs what a RaceMenu head export loses when the head carries Faster HDT-SMP parts (SMP hair,
/// SMP heads), so the export works as an NPC's FaceGen head.
///
/// What goes wrong, read from the hdtSMP64 and skee64 sources:
/// <list type="number">
/// <item>While SMP is running it renames the extra bones a part brings with a prefix
/// (<c>hdtSSEPhysics_AutoRename_Head_XXXXXXXX </c>). Exported from the live player, those names
/// match nothing on the NPC.</item>
/// <item>The export creates one bare node per skin bone (name and flags only) flat under the root:
/// no transform, no parent, no extra data. Physics bones end up at the origin, which is what
/// stretches an SMP head and leaves SMP hair hanging wrong.</item>
/// <item>SMP finds a FaceGen head's physics through the "HDT Skinned Mesh Physics Object" string on
/// the scanned root node. The export never copies it, so the hair has no physics at all.</item>
/// </list>
/// The fix reads each head part's original mesh and restores the physics path, the bone transforms
/// and the bone hierarchy — the same correction the SMP FaceGen tool applies to Creation Kit output.
/// </summary>
internal static class SmpHeadRepair
{
    /// <summary>The NiStringExtraData name hdtSMP64 looks for on the root of a scanned model.</summary>
    public const string PhysicsDataName = "HDT Skinned Mesh Physics Object";

    // hdtSMP64 formats the prefix as "hdtSSEPhysics_AutoRename_{Head|Armor}_{:08X} " — note the
    // trailing space before the original bone name.
    private static readonly Regex RuntimePrefix =
        new(@"^hdtSSEPhysics_AutoRename_(Head|Armor)_[0-9A-Fa-f]{8} ", RegexOptions.CultureInvariant);

    public sealed record Outcome(int Renamed, int BonesRestored, string? PhysicsPath);

    public static Outcome Run(NifHeadFile head, IReadOnlyList<FaceGenSwapper.HeadPartSource> parts,
        FaceGenSwapper.MeshResolver? meshes, List<ValidationFinding> findings, ILogger log)
    {
        var renamed = UndoRuntimeRenames(head, findings);

        if (meshes is null || parts.Count == 0)
            return new Outcome(renamed, 0, null);

        var sources = new List<(FaceGenSwapper.HeadPartSource Part, NifHeadFile Nif)>();
        var unreadable = new List<FaceGenSwapper.HeadPartSource>();
        try
        {
            foreach (var part in parts)
            {
                if (string.IsNullOrWhiteSpace(part.ModelPath)) continue;
                var local = meshes(MeshRelativePath(part.ModelPath));
                if (local is null)
                {
                    unreadable.Add(part);
                    continue;
                }
                try
                {
                    var nif = new NifHeadFile();
                    nif.Load(local);
                    sources.Add((part, nif));
                }
                catch (Exception ex)
                {
                    log.Warning("FaceGen: could not read {Part} mesh {Path}: {Error}", Label(part), local, ex.Message);
                    unreadable.Add(part);
                }
            }

            var physics = RestorePhysicsPath(head, sources, findings);
            var restored = RestoreBones(head, sources, findings, log);
            ReportUnreadableSmpParts(head, renamed, sources, unreadable, findings);
            return new Outcome(renamed, restored, physics);
        }
        finally
        {
            foreach (var (_, nif) in sources) nif.Dispose();
        }
    }

    /// <summary>Head-part model paths are relative to the meshes folder; the resolver wants Data-relative.</summary>
    internal static string MeshRelativePath(string modelPath)
    {
        var path = modelPath.Replace('/', '\\').TrimStart('\\');
        return path.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase) ? path : Path.Combine("meshes", path);
    }

    /// <summary>Skeleton bones the engine supplies itself; FaceGen copies of them are never moved.</summary>
    internal static bool IsSkeletonBone(string name) =>
        name.Equals("NPC", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("NPC ", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("CME ", StringComparison.OrdinalIgnoreCase);

    private static int UndoRuntimeRenames(NifHeadFile head, List<ValidationFinding> findings)
    {
        var nodes = head.Nodes();
        var names = new HashSet<string>(nodes.Select(n => n.Name), StringComparer.Ordinal);
        var restored = 0;
        var collisions = new List<string>();
        foreach (var node in nodes)
        {
            var match = RuntimePrefix.Match(node.Name);
            if (!match.Success) continue;
            var original = node.Name[match.Length..];
            if (original.Length == 0) continue;
            // Two nodes may not share a name: bones are found by name, and re-pointing the skin from
            // one node to the other is not something this repair can do safely.
            if (names.Contains(original))
            {
                collisions.Add(original);
                continue;
            }
            head.RenameNode(node.Id, original);
            names.Remove(node.Name);
            names.Add(original);
            restored++;
        }

        if (restored > 0)
        {
            findings.Add(new ValidationFinding(ValidationSeverity.Info, "FACEGEN_SMP_RENAME_UNDONE",
                $"Restored the original names of {restored} physics bone(s) that Faster HDT-SMP had renamed "
                + "while the head was exported."));
        }
        if (restored > 0 || collisions.Count > 0)
        {
            findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_SMP_EXPORT",
                "This head was exported from RaceMenu while SMP physics was running on it, so its hair or "
                + "head bones came out under physics names. FollowerForge put the names back. If her hair "
                + "still sits or moves wrong in game, export the head again: in RaceMenu select the hair, "
                + "wait a few seconds for it to settle, then export — or briefly turn SMP physics off, "
                + "export, and turn it back on."));
        }
        if (collisions.Count > 0)
        {
            findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_SMP_RENAME_COLLISION",
                $"{collisions.Count} physics bone(s) could not be renamed back because a bone of the same name "
                + $"is already in the head ({string.Join(", ", collisions.Distinct().Take(5))}). Those parts may "
                + "hang still or stretch; re-export the head with SMP physics off."));
        }
        return restored;
    }

    private static string? RestorePhysicsPath(NifHeadFile head,
        List<(FaceGenSwapper.HeadPartSource Part, NifHeadFile Nif)> sources, List<ValidationFinding> findings)
    {
        var withPhysics = sources
            .Select(s => (s.Part, Path: s.Nif.StringExtraData(PhysicsDataName).FirstOrDefault(v => v.Length > 0)))
            .Where(s => s.Path is not null)
            .Select(s => (s.Part, Path: s.Path!))
            .ToList();
        if (withPhysics.Count == 0) return null;

        var existing = head.RootStringExtraData(PhysicsDataName).FirstOrDefault(v => v.Length > 0);
        if (existing is not null) return existing;

        // One root can carry one physics file as far as we know. Hair is what players notice, so
        // the hair's file wins when two parts disagree.
        var distinct = withPhysics.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        var chosen = distinct.FirstOrDefault(p => IsHairType(p.Part.Type));
        if (chosen.Path is null) chosen = distinct[0];

        head.AddRootStringExtraData(PhysicsDataName, chosen.Path);
        findings.Add(new ValidationFinding(ValidationSeverity.Info, "FACEGEN_SMP_PHYSICS_RESTORED",
            $"Added the SMP physics file of {Label(chosen.Part)} to her head ({chosen.Path}), so the physics "
            + "works on the follower the way it does on your character."));
        if (distinct.Count > 1)
        {
            findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_SMP_PHYSICS_CONFLICT",
                $"Two head parts bring different SMP physics files: {string.Join(" and ", distinct.Select(p => $"{Label(p.Part)} ({p.Path})"))}. "
                + $"Only {Label(chosen.Part)}'s was kept; the other part will not move with physics on the follower."));
        }
        return chosen.Path;
    }

    private static int RestoreBones(NifHeadFile head,
        List<(FaceGenSwapper.HeadPartSource Part, NifHeadFile Nif)> sources,
        List<ValidationFinding> findings, ILogger log)
    {
        if (sources.Count == 0) return 0;
        var sourceRoots = sources.Select(s => s.Nif.RootName()).ToHashSet(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var restored = 0;
        var fromParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in head.Nodes())
        {
            if (IsSkeletonBone(node.Name) || done.Contains(node.Name)) continue;
            var source = sources.FirstOrDefault(s => s.Nif.HasNode(node.Name));
            if (source.Nif is null) continue;
            if (Restore(node.Name, source.Nif, depth: 0))
            {
                restored++;
                fromParts.Add(Label(source.Part));
            }
        }

        if (restored > 0)
        {
            findings.Add(new ValidationFinding(ValidationSeverity.Info, "FACEGEN_SMP_BONES_RESTORED",
                $"Put {restored} bone(s) back where {string.Join(", ", fromParts)} places them (position and "
                + "parent bone), which the head export had flattened."));
            log.Information("FaceGen: restored {Count} bone transforms/parents from {Parts}", restored, string.Join(", ", fromParts));
        }
        return restored;

        // Gives a FaceGen node its original local transform and parent. Missing non-skeleton
        // parents are created first, top-down, from the same source mesh.
        bool Restore(string name, NifHeadFile src, int depth)
        {
            if (!done.Add(name) || depth > 32) return false;
            var srcParent = src.ParentName(name);
            if (srcParent is not null && sourceRoots.Contains(srcParent)) srcParent = null;

            string? targetParent;
            var transform = src.TransformToParent(name);
            if (srcParent is null)
            {
                targetParent = null;
            }
            else if (IsSkeletonBone(srcParent))
            {
                if (head.HasNode(srcParent))
                {
                    targetParent = srcParent;
                }
                else
                {
                    // The skeleton bone is not in the head: keep the node on the root, placed where
                    // the part puts it overall.
                    targetParent = null;
                    transform = src.TransformToRoot(name);
                }
            }
            else
            {
                if (!head.HasNode(srcParent))
                {
                    var grand = src.ParentName(srcParent);
                    if (grand is not null && sourceRoots.Contains(grand)) grand = null;
                    // Create the parent first, then let the normal path fix its own parent/transform.
                    head.AddNode(srcParent, src.TransformToParent(srcParent), grand is not null && head.HasNode(grand) ? grand : null);
                }
                Restore(srcParent, src, depth + 1);
                targetParent = srcParent;
            }

            head.SetParent(name, targetParent);
            head.SetTransformToParent(name, transform);
            return true;
        }
    }

    private static void ReportUnreadableSmpParts(NifHeadFile head, int renamed,
        List<(FaceGenSwapper.HeadPartSource Part, NifHeadFile Nif)> sources,
        List<FaceGenSwapper.HeadPartSource> unreadable, List<ValidationFinding> findings)
    {
        if (unreadable.Count == 0) return;
        // Evidence the head needs those meshes: bones SMP renamed, or bones no readable part explains.
        var unexplained = head.Nodes().Any(n => !IsSkeletonBone(n.Name) && !sources.Any(s => s.Nif.HasNode(n.Name)));
        if (renamed == 0 && !unexplained) return;

        findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_SMP_SOURCE_MISSING",
            $"Her head uses physics parts whose original meshes could not be read: {string.Join(", ", unreadable.Select(Label))}. "
            + "On the follower, SMP hair from these parts will hang stiff or sit in the wrong place. Install and enable "
            + "the hair/head mod that provides them, then rebuild her."));
    }

    internal static bool IsHairType(string? type) =>
        type is not null && type.Contains("Hair", StringComparison.OrdinalIgnoreCase)
        && !type.Contains("Facial", StringComparison.OrdinalIgnoreCase);

    internal static string Label(FaceGenSwapper.HeadPartSource part)
    {
        var name = part.EditorId ?? part.FormKey;
        return part.Plugin is { Length: > 0 } plugin ? $"'{name}' ({plugin})" : $"'{name}'";
    }
}
