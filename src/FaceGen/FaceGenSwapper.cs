using System.Text.Json;
using FollowerForge.Domain;
using Serilog;

namespace FollowerForge.FaceGen;

/// <summary>
/// FaceGen dirty-swap: copies a RaceMenu CharGen head export into the follower's FaceGen
/// slots and rewrites the head's tint texture path to the new facetint location. Non-destructive
/// (unknown NIF blocks preserved, no optimization). Falls back to a Creation Kit handoff report
/// when conversion cannot be done safely.
/// </summary>
public sealed class FaceGenSwapper(ILogger log)
{
    /// <summary>Resolves a Data-relative texture path against the asset index (loose + BSA).</summary>
    public delegate (bool Resolved, string? Container) TextureResolver(string relPath);

    /// <summary>
    /// Returns a readable local copy of a Data-relative mesh ("meshes\..."), loose or unpacked from
    /// its archive, or null when the load order does not provide it.
    /// </summary>
    public delegate string? MeshResolver(string dataRelativePath);

    /// <summary>
    /// One head part the follower wears (including parts pulled in through ExtraParts), so the
    /// exported head can be compared with the part's original mesh.
    /// </summary>
    /// <param name="Type">HDPT type as Mutagen names it: Hair, Face, Eyes, FacialHair, Misc, Scars, Eyebrows.</param>
    /// <param name="ModelPath">The part's mesh, relative to the meshes folder as the record stores it.</param>
    /// <param name="Plugin">Plugin that defines the part, for messages.</param>
    public sealed record HeadPartSource(string FormKey, string? EditorId, string? Type, string? ModelPath, string? Plugin);

    public sealed record Request(
        string SourceNifPath,
        string? SourceDdsPath,
        string PluginName,          // e.g. "FF_AriaForge.esp" (folder name, with extension)
        uint NpcFormId,             // e.g. 0x800
        string DataRoot,            // staging Data root to write meshes/ + textures/
        string ActorEditorId,
        string NpcFormKey,
        // Package-relative folder for the handoff report. Null keeps it at the package root.
        string? ReportFolder = null,
        IReadOnlyList<HeadPartSource>? HeadParts = null,
        // The preset's hair colour as RaceMenu stores it (0xAARRGGBB, alpha unused).
        uint? HairColorArgb = null);

    public FaceGenResult Swap(Request req, TextureResolver? resolver = null, MeshResolver? meshResolver = null)
    {
        var findings = new List<ValidationFinding>();
        var formIdHex = req.NpcFormId.ToString("X8");

        var faceGeomRel = Path.Combine("meshes", "actors", "character", "facegendata", "facegeom",
            req.PluginName, formIdHex + ".nif");
        var faceTintRel = Path.Combine("textures", "actors", "character", "facegendata", "facetint",
            req.PluginName, formIdHex + ".dds");
        var faceGeomAbs = Path.Combine(req.DataRoot, faceGeomRel);
        var faceTintAbs = Path.Combine(req.DataRoot, faceTintRel);
        // Path stored inside the NIF is Data-relative with backslashes and no leading slash.
        var faceTintNifPath = faceTintRel.Replace('/', '\\');

        if (!File.Exists(req.SourceNifPath))
            return Handoff(req, "Source CharGen NIF not found: " + req.SourceNifPath, faceGeomRel, faceTintRel, findings);

        try
        {
            using var head = new NifHeadFile();
            head.Load(req.SourceNifPath);

            var shapes = head.Shapes();
            if (shapes.Count == 0)
                return Handoff(req, "NIF contains no shapes (not a valid head export)", faceGeomRel, faceTintRel, findings);

            var shapeNames = shapes.Select(head.ShapeName).ToList();
            var parts = req.HeadParts ?? [];

            // SMP parts first: bone names, transforms and the physics path are fixed before anything
            // reads or writes the shapes.
            SmpHeadRepair.Run(head, parts, meshResolver, findings, log);
            var hairShapes = HairShapes(head, shapes, parts);
            ReportHairShapes(hairShapes, parts, findings);
            ApplyHairColor(head, shapes, req.HairColorArgb, findings);

            // Head geometry sanity: a real head export has a high-vertex head shape.
            var maxVerts = shapes.Max(head.VertexCount);
            if (maxVerts < 100)
                findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_LOW_VERTS",
                    $"Highest shape vertex count is {maxVerts}; this may not be a head mesh"));

            // RaceMenu puts the tint DDS on BSShaderTextureSet slot 6 (NifSkope's 7th line),
            // usually under SKSE\Plugins\CharGen. Slot 7 is the specular map.
            var sourceDdsName = req.SourceDdsPath is not null
                ? Path.GetFileName(req.SourceDdsPath)
                : null;
            var shapeList = shapes.ToList();
            var views = new List<FaceTintLocator.ShapeView>(shapeList.Count);
            foreach (var shape in shapeList)
            {
                var slots = new string[NifHeadFile.SlotCount];
                for (uint i = 0; i < NifHeadFile.SlotCount; i++)
                    slots[i] = head.GetSlot(shape, i);
                views.Add(new FaceTintLocator.ShapeView(head.ShapeName(shape), head.VertexCount(shape), slots));
            }

            var tintHits = FaceTintLocator.Locate(views, sourceDdsName);
            if (tintHits.Count == 0)
            {
                // Still publish the mesh. Skipping the save is what leaves the follower with
                // no facegeom at all: no eyes, no hair shaders, and nothing for the tint to sit on.
                head.Save(faceGeomAbs);
                var tintWritten = CopyTint(req, faceTintAbs);
                return Handoff(req,
                    "Could not locate the face-tint texture reference in the export; unsafe to guess. The head mesh was still copied.",
                    faceGeomRel, faceTintRel, findings, meshWritten: true, tintWritten: tintWritten);
            }

            if (tintHits.Any(h => !h.MatchedByPath))
            {
                var fallbackName = head.ShapeName(shapeList[tintHits[0].ShapeIndex]);
                findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_TINT_FALLBACK",
                    FaceGenGuidance.TintFallback(fallbackName)));
            }

            foreach (var hit in tintHits)
            {
                var shape = shapeList[hit.ShapeIndex];
                head.SetSlot(shape, hit.Slot, faceTintNifPath);
                log.Information("FaceGen: shape '{Shape}' slot {Slot} tint {Old} -> {New}",
                    head.ShapeName(shape), hit.Slot, hit.OldPath, faceTintNifPath);
            }

            // Write the FaceGeom NIF (non-destructive).
            head.Save(faceGeomAbs);

            if (!CopyTint(req, faceTintAbs))
            {
                findings.Add(new ValidationFinding(ValidationSeverity.Error, "FACEGEN_NO_TINT",
                    "No source tint DDS supplied; the follower will have a grey/untinted face"));
            }

            // Reopen + validate the generated NIF.
            var textures = new List<TextureResolution>();
            using (var check = new NifHeadFile())
            {
                check.Load(faceGeomAbs);
                var reopenShapes = check.Shapes();
                if (reopenShapes.Count != shapes.Count)
                    findings.Add(new ValidationFinding(ValidationSeverity.Error, "FACEGEN_SHAPE_MISMATCH",
                        $"Reopened NIF has {reopenShapes.Count} shapes, expected {shapes.Count}"));

                var tintOk = check.AllSlots().Any(s =>
                    s.Path.Equals(faceTintNifPath, StringComparison.OrdinalIgnoreCase));
                if (!tintOk)
                    findings.Add(new ValidationFinding(ValidationSeverity.Error, "FACEGEN_TINT_NOT_SET",
                        "Tint path was not persisted into the saved NIF"));

                // Resolve each distinct path once, but decide its severity from every slot that uses
                // it: a path first seen in an optional slot and later in a diffuse slot is a required
                // miss. Deduplicating before that decision reported it as harmless.
                var uses = new Dictionary<string, (bool Required, int Slot)>(StringComparer.OrdinalIgnoreCase);
                // Required textures used by a hair shape get their own message: a missing hair texture
                // is the "purple, blocky hair" players report, and the fix is the hair mod.
                var hairTextureUsers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (shape, slot, tex) in check.AllSlots())
                {
                    var shapeName = check.ShapeName(shape);
                    if (IsRequiredSlot(slot) && hairShapes.Contains(shapeName)) hairTextureUsers.TryAdd(tex, shapeName);
                }
                foreach (var (_, slot, tex) in check.AllSlots())
                {
                    if (uses.TryGetValue(tex, out var known))
                        uses[tex] = (known.Required || IsRequiredSlot(slot), known.Slot);
                    else
                        uses[tex] = (IsRequiredSlot(slot), (int)slot);
                }

                foreach (var (tex, use) in uses)
                {
                    if (tex.Equals(faceTintNifPath, StringComparison.OrdinalIgnoreCase))
                    {
                        textures.Add(new TextureResolution(tex, true, "generated (this package)"));
                        continue;
                    }
                    var (resolved, container) = resolver?.Invoke(tex) ?? (true, "not checked");
                    textures.Add(new TextureResolution(tex, resolved, container));
                    if (resolved) continue;

                    var hairUser = use.Required ? hairTextureUsers.GetValueOrDefault(tex) : null;
                    if (hairUser is not null)
                        findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_TEX_MISSING",
                            $"Her hair texture is missing, so in game the hair '{hairUser}' will look purple, blocky "
                            + $"or untextured. The hair mod{HairPluginNote(hairUser, parts)} that provides {tex} is "
                            + "not installed or not enabled; install/enable it and rebuild.", tex));
                    else if (use.Required)
                        findings.Add(new ValidationFinding(ValidationSeverity.Warning, "FACEGEN_TEX_MISSING",
                            $"Missing {SlotName((uint)use.Slot)} texture — this part of her will look wrong: {tex}", tex));
                    else
                        findings.Add(new ValidationFinding(ValidationSeverity.Info, "FACEGEN_TEX_OPTIONAL",
                            $"Optional {SlotName((uint)use.Slot)} texture not present (harmless): {tex}", tex));
                }
            }

            var hasError = findings.Any(f => f.Severity == ValidationSeverity.Error);
            // A finished face is a mesh that reopened clean *and* carries the tint path we wrote.
            // Everything else is reported as partial, never as success.
            var tintPersisted = findings.All(f => f.Code != "FACEGEN_TINT_NOT_SET");
            var tintPresent = findings.All(f => f.Code != "FACEGEN_NO_TINT");
            var status = hasError || !tintPersisted
                ? FaceGenStatus.Failed
                : tintPresent ? FaceGenStatus.Complete : FaceGenStatus.Partial;
            log.Information("FaceGen dirty-swap for {Plugin} {FormId}: {Status}",
                req.PluginName, formIdHex, FaceGenResult.Describe(status));

            return new FaceGenResult
            {
                Status = status,
                FaceGeomPath = faceGeomRel,
                FaceTintPath = faceTintRel,
                ShapeNames = shapeNames,
                Textures = textures,
                Findings = findings,
            };
        }
        catch (Exception ex)
        {
            log.Warning("FaceGen swap failed for {Plugin}: {Error}", req.PluginName, ex.Message);
            return Handoff(req, "FaceGen conversion threw: " + ex.Message, faceGeomRel, faceTintRel, findings);
        }
    }

    /// <summary>
    /// Shapes that draw her hair: named after a Hair head part, or (when no head part claims the
    /// shape) using the hair-tint shader or named like hair. Brows and beards use the hair-tint
    /// shader too, so a shape named after a non-hair part or named like facial hair is not hair.
    /// </summary>
    private static HashSet<string> HairShapes(NifHeadFile head, IReadOnlyList<nifly.NiShape> shapes,
        IReadOnlyList<HeadPartSource> parts)
    {
        var hairParts = parts.Where(p => SmpHeadRepair.IsHairType(p.Type) && p.EditorId is not null)
            .Select(p => p.EditorId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var otherParts = parts.Where(p => !SmpHeadRepair.IsHairType(p.Type) && p.EditorId is not null)
            .Select(p => p.EditorId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shape in shapes)
        {
            var name = head.ShapeName(shape);
            if (hairParts.Contains(name)
                || (!otherParts.Contains(name) && !LooksLikeFaceHair(name)
                    && (head.IsHairTint(shape) || name.Contains("hair", StringComparison.OrdinalIgnoreCase))))
                result.Add(name);
        }
        return result;
    }

    private static readonly string[] FaceHairWords = ["facial", "brow", "beard", "mustache", "moustache", "goatee", "lash"];

    private static bool LooksLikeFaceHair(string shapeName) =>
        FaceHairWords.Any(w => shapeName.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static void ReportHairShapes(HashSet<string> hairShapes, IReadOnlyList<HeadPartSource> parts,
        List<ValidationFinding> findings)
    {
        if (hairShapes.Count == 0) return;
        findings.Add(new ValidationFinding(ValidationSeverity.Info, "FACEGEN_HAIR_SHAPES",
            $"Her hair in the head mesh: {string.Join(", ", hairShapes.Order(StringComparer.OrdinalIgnoreCase).Select(n => n + HairPluginNote(n, parts)))}."));
    }

    private static string HairPluginNote(string shapeName, IReadOnlyList<HeadPartSource> parts) =>
        parts.FirstOrDefault(p => string.Equals(p.EditorId, shapeName, StringComparison.OrdinalIgnoreCase))
            is { Plugin: { Length: > 0 } plugin } ? $" ({plugin})" : "";

    /// <summary>
    /// The Creation Kit bakes an NPC's hair colour into each hair-tint shape of her FaceGen head.
    /// A RaceMenu export carries whatever the live hair shape held, so the preset's colour is
    /// written here to make the head and the record agree.
    /// </summary>
    private static void ApplyHairColor(NifHeadFile head, IReadOnlyList<nifly.NiShape> shapes, uint? argb,
        List<ValidationFinding> findings)
    {
        if (argb is not { } packed) return;
        var (r, g, b) = HairTintFromArgb(packed);
        var written = new List<string>();
        foreach (var shape in shapes)
        {
            var before = head.HairTint(shape);
            if (before is not { } old) continue;
            if (!head.SetHairTint(shape, r, g, b)) continue;
            var changed = Math.Abs(old.R - r) + Math.Abs(old.G - g) + Math.Abs(old.B - b) > 0.02f;
            written.Add(changed ? $"{head.ShapeName(shape)} (was #{ToHex(old.R, old.G, old.B)})" : head.ShapeName(shape));
        }
        if (written.Count == 0) return;
        findings.Add(new ValidationFinding(ValidationSeverity.Info, "FACEGEN_HAIR_TINT_SET",
            $"Hair colour #{packed & 0xFFFFFF:X6} written into the head's hair shading: {string.Join(", ", written)}."));
    }

    /// <summary>
    /// 0xAARRGGBB (RaceMenu's hairColor; alpha unused) as the NIF's 0..1 RGB hair tint.
    /// The head's hairTintColor is TWICE the HairColor record's RGB, measured on vanilla loose
    /// heads: Addvar's (26,28,28) is stored as 52,56,56 and Beirand's Chestnut (66,53,45) as
    /// 132,106,90. Writing the bytes raw made every preset's hair render darker than intended.
    /// </summary>
    internal static (float R, float G, float B) HairTintFromArgb(uint argb) =>
        (HairTintByte((argb >> 16) & 0xFF), HairTintByte((argb >> 8) & 0xFF), HairTintByte(argb & 0xFF));

    private static float HairTintByte(uint value) => Math.Min(1f, value * 2f / 255f);

    private static string ToHex(float r, float g, float b) =>
        $"{(int)MathF.Round(Math.Clamp(r, 0, 1) * 255):X2}{(int)MathF.Round(Math.Clamp(g, 0, 1) * 255):X2}{(int)MathF.Round(Math.Clamp(b, 0, 1) * 255):X2}";

    private static bool CopyTint(Request req, string faceTintAbs)
    {
        if (req.SourceDdsPath is null || !File.Exists(req.SourceDdsPath)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(faceTintAbs)!);
        File.Copy(req.SourceDdsPath, faceTintAbs, overwrite: true);
        return true;
    }

    /// <summary>
    /// BSShaderTextureSet slots. 0 (diffuse) and 1 (normal) are the ones a player sees missing;
    /// the rest are optional maps that head meshes commonly point at without the file existing.
    /// </summary>
    private static bool IsRequiredSlot(uint slot) => slot is 0 or 1;

    private static string SlotName(uint slot) => slot switch
    {
        0 => "diffuse",
        1 => "normal map",
        2 => "subsurface/glow",
        3 => "detail",
        4 => "environment",
        5 => "environment mask",
        6 => "tint",
        7 => "specular/backlight",
        _ => $"slot {slot}",
    };

    private FaceGenResult Handoff(Request req, string reason, string faceGeomRel, string faceTintRel,
        List<ValidationFinding> findings, bool meshWritten = false, bool tintWritten = false)
    {
        // Inside the package, not beside it: DataRoot is the staging dir and only files under it are
        // published, so a report written to ".." reached the user as a path that no longer existed.
        var handoffRel = req.ReportFolder is { Length: > 0 } folder
            ? Path.Combine(folder, "ck-handoff-report.json")
            : "ck-handoff-report.json";
        var handoffPath = Path.Combine(req.DataRoot, handoffRel);
        var reportPath = Path.GetFullPath(handoffPath);
        var handoff = new CkHandoff(
            req.PluginName, req.ActorEditorId, req.NpcFormKey, faceGeomRel, faceTintRel, reason,
            [
                $"Open {req.PluginName} in the Creation Kit.",
                $"Select the actor {req.ActorEditorId} and press Ctrl+F4.",
                $"Confirm the mesh appears at {faceGeomRel} and the tint at {faceTintRel}.",
                "Ctrl+F4 bakes the actor record (sliders and tint layers). It does not include a RaceMenu sculpt.",
            ]);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(handoffPath))!);
            File.WriteAllText(handoffPath, JsonSerializer.Serialize(handoff, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            log.Warning("Could not write CK handoff report: {Error}", ex.Message);
        }
        findings.Add(new ValidationFinding(
            ValidationSeverity.Warning, "FACEGEN_CK_HANDOFF",
            FaceGenGuidance.Handoff(req.PluginName, req.ActorEditorId, reason, faceGeomRel, faceTintRel,
                handoffRel)));
        log.Warning("FaceGen unsafe for {Plugin}; wrote CK handoff. Reason: {Reason}", req.PluginName, reason);
        var hasError = findings.Any(f => f.Severity == ValidationSeverity.Error);
        // A mesh on disk is a partial face: it renders, and the tint path is still the export's.
        // No mesh at all is a manual repair — the user has to supply or fix the export.
        var status = meshWritten ? FaceGenStatus.Partial : FaceGenStatus.NeedsManualRepair;
        return new FaceGenResult
        {
            Status = status,
            FaceGeomPath = faceGeomRel,
            FaceTintPath = tintWritten || !meshWritten ? faceTintRel : null,
            CkHandoffPath = handoffRel,
            Findings = findings,
        };
    }
}
