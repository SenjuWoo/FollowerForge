using FollowerForge.Domain;
using FollowerForge.FaceGen;
using nifly;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// RaceMenu head exports taken while Faster HDT-SMP runs carry renamed, flattened physics bones and
/// no physics path; exports also carry whatever hair tint the live shape held. These fixtures are
/// tiny NIFs written in a temp folder, standing in for the export and for the hair mod's own mesh.
/// </summary>
public sealed class SmpHeadRepairTests : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ff_smp_" + Guid.NewGuid().ToString("N"));

    private const string Plugin = "FF_Smp.esp";
    // The NiStringExtraData name hdtSMP64 reads on a model root; spelled out because it is the contract.
    private const string PhysicsName = "HDT Skinned Mesh Physics Object";
    private const string PhysicsXml = @"SKSE\Plugins\hdtSkinnedMeshConfigs\TestHair.xml";
    private const string HairModel = @"hair\testsmp\hair.nif";
    private const string Prefixed = "hdtSSEPhysics_AutoRename_Head_0A1B2C3D HairBone1";

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }

    // ------------------------------------------------------------------ fixtures

    private string WriteNif(string name, Action<NifFile> build)
    {
        var nif = new NifFile();
        nif.Create(NiVersion.getSSE());
        build(nif);
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, name);
        using var options = new NifSaveOptions { optimize = false, sortBlocks = false };
        if (nif.Save(path, options) != 0) throw new InvalidOperationException("could not write " + name);
        nif.Dispose();
        return path;
    }

    private static NiShape AddShape(NifFile nif, string name, int vertices)
    {
        var verts = new vectorVector3();
        var tris = new vectorTriangle();
        for (var i = 0; i < vertices; i++) verts.Add(new Vector3 { x = i, y = i * 0.5f, z = 100 + i * 0.25f });
        for (ushort i = 0; i < vertices - 2; i++)
            tris.Add(new Triangle { p1 = i, p2 = (ushort)(i + 1), p3 = (ushort)(i + 2) });
        return nif.CreateShapeFromData(name, verts, tris, new vectorVector2());
    }

    private static MatTransform At(float x, float y, float z) =>
        new() { translation = new Vector3 { x = x, y = y, z = z } };

    private static NiNode AddNode(NifFile nif, string name, MatTransform at, NiNode? parent = null) =>
        nif.AddNode(name, at, parent ?? nif.GetRootNode());

    private static void AddRootPhysics(NifFile nif, string xml) =>
        nif.AddStringExtraDataToNode((int)nif.GetHeader().GetBlockID(nif.GetRootNode()), PhysicsName, xml);

    /// <summary>A head export: a high-poly head plus a hair shape, with extra nodes as the test needs.</summary>
    private string WriteExport(Action<NifFile>? extra = null) => WriteNif("export.nif", nif =>
    {
        AddShape(nif, "FemaleHeadNord", 140);
        AddShape(nif, "TestSmpHair", 120);
        extra?.Invoke(nif);
    });

    private string WriteDds()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "tint.dds");
        var bytes = new byte[128];
        bytes[0] = (byte)'D'; bytes[1] = (byte)'D'; bytes[2] = (byte)'S'; bytes[3] = (byte)' ';
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static FaceGenSwapper.HeadPartSource HairPart(string? model = HairModel, string editorId = "TestSmpHair") =>
        new("000801:TestHair.esp", editorId, "Hair", model, "TestHair.esp");

    private string DataRoot => Path.Combine(_root, "data");

    private string OutputNif => Path.Combine(DataRoot, "meshes", "actors", "character", "facegendata", "facegeom",
        Plugin, "00000800.nif");

    private FaceGenResult Swap(string export, IReadOnlyList<FaceGenSwapper.HeadPartSource>? parts = null,
        FaceGenSwapper.MeshResolver? meshes = null, uint? hairArgb = null,
        FaceGenSwapper.TextureResolver? textures = null)
    {
        var req = new FaceGenSwapper.Request(
            SourceNifPath: export,
            SourceDdsPath: WriteDds(),
            PluginName: Plugin,
            NpcFormId: 0x800,
            DataRoot: DataRoot,
            ActorEditorId: "FF_Smp_NPC",
            NpcFormKey: "000800:FF_Smp.esp",
            HeadParts: parts,
            HairColorArgb: hairArgb);
        return new FaceGenSwapper(Log).Swap(req, textures ?? (_ => (true, "test")), meshes);
    }

    /// <summary>Resolves exactly one Data-relative mesh path to a fixture file.</summary>
    private static FaceGenSwapper.MeshResolver Serve(string dataRelative, string file) =>
        rel => rel.Equals(dataRelative, StringComparison.OrdinalIgnoreCase) ? file : null;

    private static string[] Codes(FaceGenResult r, string code) =>
        r.Findings.Where(f => f.Code == code).Select(f => f.Message).ToArray();

    private static List<(string Name, int Verts, IReadOnlyList<(float X, float Y, float Z)> Positions)> Geometry(string path)
    {
        using var nif = new NifHeadFile();
        nif.Load(path);
        return nif.Shapes().Select(s => (nif.ShapeName(s), (int)nif.VertexCount(s), nif.Vertices(s))).ToList();
    }

    // ------------------------------------------------------------------ SMP

    [Fact]
    public void A_bone_renamed_by_SMP_gets_its_name_back_and_the_geometry_is_untouched()
    {
        var export = WriteExport(nif => AddNode(nif, Prefixed, At(0, 0, 0)));
        var before = Geometry(export);

        var result = Swap(export);

        using var head = new NifHeadFile();
        head.Load(OutputNif);
        var names = head.Nodes().Select(n => n.Name).ToList();
        Assert.Contains("HairBone1", names);
        Assert.DoesNotContain(names, n => n.StartsWith("hdtSSEPhysics_AutoRename_", StringComparison.Ordinal));
        Assert.Single(Codes(result, "FACEGEN_SMP_RENAME_UNDONE"));
        Assert.Single(Codes(result, "FACEGEN_SMP_EXPORT"));
        Assert.Equal(ValidationSeverity.Warning, result.Findings.Single(f => f.Code == "FACEGEN_SMP_EXPORT").Severity);

        var after = Geometry(OutputNif);
        Assert.Equal(before.Select(g => (g.Name, g.Verts)), after.Select(g => (g.Name, g.Verts)));
        for (var i = 0; i < before.Count; i++) Assert.Equal(before[i].Positions, after[i].Positions);
    }

    [Fact]
    public void A_renamed_bone_whose_original_name_is_taken_is_left_and_reported()
    {
        var export = WriteExport(nif =>
        {
            AddNode(nif, "HairBone1", At(0, 0, 0));
            AddNode(nif, Prefixed, At(0, 0, 0));
        });

        var result = Swap(export);

        Assert.Single(Codes(result, "FACEGEN_SMP_RENAME_COLLISION"));
        Assert.Single(Codes(result, "FACEGEN_SMP_EXPORT"));
        Assert.Empty(Codes(result, "FACEGEN_SMP_RENAME_UNDONE"));
    }

    [Fact]
    public void The_hair_meshs_physics_path_is_copied_onto_the_head_root()
    {
        var export = WriteExport();
        var hairMesh = WriteNif("hair.nif", nif =>
        {
            AddShape(nif, "TestSmpHair", 120);
            AddRootPhysics(nif, PhysicsXml);
        });

        var result = Swap(export, [HairPart()], Serve(@"meshes\" + HairModel, hairMesh));

        using var head = new NifHeadFile();
        head.Load(OutputNif);
        Assert.Equal([PhysicsXml], head.RootStringExtraData(PhysicsName));
        Assert.Single(Codes(result, "FACEGEN_SMP_PHYSICS_RESTORED"));
    }

    [Fact]
    public void Two_parts_with_different_physics_keep_the_hairs_and_warn()
    {
        var export = WriteExport();
        var hairMesh = WriteNif("hair.nif", nif => { AddShape(nif, "TestSmpHair", 120); AddRootPhysics(nif, PhysicsXml); });
        var headMesh = WriteNif("smphead.nif", nif => { AddShape(nif, "SmpHead", 140); AddRootPhysics(nif, @"SKSE\Plugins\hdtSkinnedMeshConfigs\Head.xml"); });
        FaceGenSwapper.MeshResolver meshes = rel => rel switch
        {
            @"meshes\hair\testsmp\hair.nif" => hairMesh,
            @"meshes\actors\smphead.nif" => headMesh,
            _ => null,
        };
        var face = new FaceGenSwapper.HeadPartSource("000802:TestHead.esp", "SmpHead", "Face", @"actors\smphead.nif", "TestHead.esp");

        // Face first, so picking the hair is a decision and not list order.
        var result = Swap(export, [face, HairPart()], meshes);

        using var head = new NifHeadFile();
        head.Load(OutputNif);
        Assert.Equal([PhysicsXml], head.RootStringExtraData(PhysicsName));
        Assert.Single(Codes(result, "FACEGEN_SMP_PHYSICS_CONFLICT"));
    }

    [Fact]
    public void A_flattened_bone_is_put_back_under_its_parent_with_its_original_transform()
    {
        // The export: SMP bones flat on the root at the origin, the skeleton head bone where it was.
        var export = WriteExport(nif =>
        {
            AddNode(nif, "NPC Head [Head]", At(0, 0, 100));
            AddNode(nif, "HairBone1", At(0, 0, 0));
            AddNode(nif, "HairBone2", At(0, 0, 0));
        });
        // The hair mod's mesh: HairRoot > HairBone1, and HairBone2 under the skeleton head bone.
        var hairMesh = WriteNif("hair.nif", nif =>
        {
            AddShape(nif, "TestSmpHair", 120);
            var npcHead = AddNode(nif, "NPC Head [Head]", At(0, 0, 50));
            var hairRoot = AddNode(nif, "HairRoot", At(0, 2, 120));
            AddNode(nif, "HairBone1", At(0, 0, -5), hairRoot);
            AddNode(nif, "HairBone2", At(1, 0, 3), npcHead);
        });

        var result = Swap(export, [HairPart()], Serve(@"meshes\" + HairModel, hairMesh));

        using var head = new NifHeadFile();
        head.Load(OutputNif);
        Assert.Equal("HairRoot", head.ParentName("HairBone1"));
        Assert.Null(head.ParentName("HairRoot"));
        Assert.Equal(-5f, head.TransformToParent("HairBone1").translation.z, 3);
        Assert.Equal(115f, head.TransformToRoot("HairBone1").translation.z, 3);
        Assert.Equal(2f, head.TransformToRoot("HairBone1").translation.y, 3);

        Assert.Equal("NPC Head [Head]", head.ParentName("HairBone2"));
        Assert.Equal(1f, head.TransformToParent("HairBone2").translation.x, 3);
        // Skeleton bones belong to the engine: the export's copy stays where the export put it.
        Assert.Equal(100f, head.TransformToParent("NPC Head [Head]").translation.z, 3);

        Assert.Single(Codes(result, "FACEGEN_SMP_BONES_RESTORED"));
    }

    [Fact]
    public void An_SMP_head_whose_hair_mesh_cannot_be_read_is_reported()
    {
        var export = WriteExport(nif => AddNode(nif, Prefixed, At(0, 0, 0)));

        var result = Swap(export, [HairPart()], _ => null);

        var warning = Assert.Single(result.Findings, f => f.Code == "FACEGEN_SMP_SOURCE_MISSING");
        Assert.Equal(ValidationSeverity.Warning, warning.Severity);
        Assert.Contains("TestHair.esp", warning.Message);
    }

    [Fact]
    public void A_head_without_SMP_is_left_exactly_as_exported()
    {
        var export = WriteExport(nif => AddNode(nif, "NPC Head [Head]", At(0, 0, 100)));
        var plainHair = WriteNif("hair.nif", nif => AddShape(nif, "TestSmpHair", 120));
        var before = Geometry(export);

        var result = Swap(export, [HairPart()], Serve(@"meshes\" + HairModel, plainHair));

        Assert.DoesNotContain(result.Findings, f => f.Code.StartsWith("FACEGEN_SMP_", StringComparison.Ordinal));
        using var head = new NifHeadFile();
        head.Load(OutputNif);
        Assert.Equal(["NPC Head [Head]"], head.Nodes().Select(n => n.Name));
        Assert.Empty(head.RootStringExtraData(PhysicsName));
        Assert.Equal(100f, head.TransformToParent("NPC Head [Head]").translation.z, 3);
        var after = Geometry(OutputNif);
        Assert.Equal(before.Select(g => (g.Name, g.Verts)), after.Select(g => (g.Name, g.Verts)));
        for (var i = 0; i < before.Count; i++) Assert.Equal(before[i].Positions, after[i].Positions);
    }

    // ------------------------------------------------------------------ hair colour and textures

    /// <summary>
    /// RaceMenu stores hairColor as 0x00RRGGBB; the NIF's hair tint is 0..1 RGB at twice the
    /// HairColor record bytes (vanilla loose heads store 2x the record value: 26,28,28 -> 52,56,56).
    /// </summary>
    [Theory]
    [InlineData(0xFFFF0000u, 1f, 0f, 0f)]
    [InlineData(0xFF00FF00u, 0f, 1f, 0f)]
    [InlineData(0xFF0000FFu, 0f, 0f, 1f)]
    [InlineData(0x003C5032u, 120 / 255f, 160 / 255f, 100 / 255f)]
    [InlineData(0x00808000u, 1f, 1f, 0f)]
    public void The_presets_hair_colour_is_written_into_the_hair_tint_shader(uint argb, float r, float g, float b)
    {
        var export = WriteNif("export.nif", nif =>
        {
            AddShape(nif, "FemaleHeadNord", 140);
            var hair = AddShape(nif, "TestSmpHair", 120);
            var shader = Assert.IsType<BSLightingShaderProperty>(
                nif.GetHeader().GetBlockById(hair.ShaderPropertyRef().index), exactMatch: false);
            shader.SetShaderType(NifHeadFile.HairTintShaderType);
            shader.hairTintColor = new Vector3 { x = 0.5f, y = 0.5f, z = 0.5f };
        });

        var result = Swap(export, hairArgb: argb);

        using var head = new NifHeadFile();
        head.Load(OutputNif);
        var hairShape = head.Shapes().Single(s => head.ShapeName(s) == "TestSmpHair");
        var tint = head.HairTint(hairShape);
        Assert.NotNull(tint);
        Assert.Equal(r, tint.Value.R, 3);
        Assert.Equal(g, tint.Value.G, 3);
        Assert.Equal(b, tint.Value.B, 3);
        Assert.Single(Codes(result, "FACEGEN_HAIR_TINT_SET"));
        // The head shape has no hair shader and keeps none.
        Assert.Null(head.HairTint(head.Shapes().Single(s => head.ShapeName(s) == "FemaleHeadNord")));
    }

    /// <summary>
    /// Brows share the hair-tint shader: they take the hair colour like the Creation Kit gives them,
    /// but a missing brow texture is not a missing hair mod.
    /// </summary>
    [Fact]
    public void Brows_take_the_hair_colour_but_are_not_reported_as_hair()
    {
        const string gone = @"textures\actors\character\female\browsgone_d.dds";
        var export = WriteNif("export.nif", nif =>
        {
            AddShape(nif, "FemaleHeadNord", 140);
            var brows = AddShape(nif, "FemaleBrowsHuman06", 40);
            nif.SetTextureSlot(brows, gone, 0);
            var shader = Assert.IsType<BSLightingShaderProperty>(
                nif.GetHeader().GetBlockById(brows.ShaderPropertyRef().index), exactMatch: false);
            shader.SetShaderType(NifHeadFile.HairTintShaderType);
        });
        var browPart = new FaceGenSwapper.HeadPartSource("000803:Skyrim.esm", "FemaleBrowsHuman06", "Eyebrows", null, "Skyrim.esm");

        var result = Swap(export, [browPart], hairArgb: 0xFF112233,
            textures: tex => tex.Equals(gone, StringComparison.OrdinalIgnoreCase) ? (false, null) : (true, "test"));

        using var head = new NifHeadFile();
        head.Load(OutputNif);
        var tint = head.HairTint(head.Shapes().Single(s => head.ShapeName(s) == "FemaleBrowsHuman06"));
        Assert.Equal(0x22 / 255f, tint!.Value.R, 3);
        Assert.Single(Codes(result, "FACEGEN_HAIR_TINT_SET"));
        Assert.Empty(Codes(result, "FACEGEN_HAIR_SHAPES"));
        var missing = Assert.Single(result.Findings, f => f.Code == "FACEGEN_TEX_MISSING");
        Assert.DoesNotContain("purple", missing.Message);
    }

    [Fact]
    public void A_missing_hair_texture_says_which_hair_mod_to_install()
    {
        const string gone = @"textures\actors\character\hair\testsmp\hair_d.dds";
        var export = WriteNif("export.nif", nif =>
        {
            AddShape(nif, "FemaleHeadNord", 140);
            var hair = AddShape(nif, "TestSmpHair", 120);
            nif.SetTextureSlot(hair, gone, 0);
        });

        var result = Swap(export, [HairPart(model: null)],
            textures: tex => tex.Equals(gone, StringComparison.OrdinalIgnoreCase) ? (false, null) : (true, "test"));

        var missing = Assert.Single(result.Findings, f => f.Code == "FACEGEN_TEX_MISSING");
        Assert.Equal(ValidationSeverity.Warning, missing.Severity);
        Assert.Contains("purple", missing.Message);
        Assert.Contains("TestHair.esp", missing.Message);
        Assert.Contains(gone, missing.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Codes(result, "FACEGEN_HAIR_SHAPES"));
    }
}
