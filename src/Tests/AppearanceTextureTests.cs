using System.Text.Json;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.SkyrimRecords;
using FollowerForge.Validation;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Assets;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Skyrim.Assets;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// The preset's face texture set has to reach the NPC record (FTST), even when the RaceMenu save
/// omitted actor.headTexture. The build then matches the preset's faceTextures paths to an
/// installed TextureSet by the paths the catalogue now stores for every TXST record.
/// </summary>
public sealed class AppearanceTextureTests : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ff_apptex_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static AssetLink<SkyrimTextureAssetType> Link(string path) => new(path);

    private static TextureSet Tex(string formKey, params (int Slot, string Path)[] paths)
    {
        var set = new TextureSet(FormKey.Factory(formKey), SkyrimRelease.SkyrimSE);
        foreach (var (slot, path) in paths)
        {
            switch (slot)
            {
                case 0: set.Diffuse = Link(path); break;
                case 1: set.NormalOrGloss = Link(path); break;
                case 2: set.EnvironmentMaskOrSubsurfaceTint = Link(path); break;
                case 3: set.GlowOrDetailMap = Link(path); break;
                case 4: set.Height = Link(path); break;
                case 5: set.Environment = Link(path); break;
                case 6: set.Multilayer = Link(path); break;
                case 7: set.BacklightMaskOrSpecular = Link(path); break;
                default: throw new ArgumentOutOfRangeException(nameof(paths));
            }
        }
        return set;
    }

    private static IndexedRecord Indexed(TextureSet set) => new()
    {
        FormKey = set.FormKey.ToString(),
        Type = IndexedRecordType.TextureSet,
        EditorId = "FF_TestFace",
        SourcePlugin = set.FormKey.ModKey.FileName.String,
        WinningPlugin = set.FormKey.ModKey.FileName.String,
        DetailJson = JsonSerializer.Serialize(TextureSetAnalyzer.Analyze(set)),
    };

    private CatalogDb Catalog(params IndexedRecord[] records)
    {
        Directory.CreateDirectory(_root);
        var db = new CatalogDb(Path.Combine(_root, "catalog-" + Guid.NewGuid().ToString("N") + ".db"), Log);
        db.ReplaceRecords(records);
        return db;
    }

    [Fact]
    public void TextureSetAnalyzer_StoresEveryTextureSlotNormalized_AndLeavesTheDecalBlockEmpty()
    {
        var detail = TextureSetAnalyzer.Analyze(Tex("000A06:FF_Tex.esp",
            (0, @"Actors\Character\DWRaces\TigerKhajiit\FemaleHead.DDS"),
            (1, @"Actors\Character\DWRaces\TigerKhajiit\femalehead_msn.dds"),
            (7, @"Actors/Character/DWRaces/TigerKhajiit/femalehead_sk.dds")));

        Assert.Equal(9, detail.Slots.Count);
        Assert.Equal(@"actors\character\dwraces\tigerkhajiit\femalehead.dds", detail.Slots[0]);
        Assert.Equal(@"actors\character\dwraces\tigerkhajiit\femalehead_msn.dds", detail.Slots[1]);
        Assert.Equal(@"actors\character\dwraces\tigerkhajiit\femalehead_sk.dds", detail.Slots[7]);
        Assert.Null(detail.Slots[2]);
        // Slot 8 is the decal's geometry/colour block, not a texture path.
        Assert.Null(detail.Slots[8]);
    }

    [Fact]
    public void Catalogue_PrefersTheExactComplexionOverASuperset_AndIgnoresUnrelatedSets()
    {
        using var db = Catalog(
            // Exact: only the three paths the preset lists.
            Indexed(Tex("0FFFFF:Skyrim.esm",
                (0, @"Actors\Character\Tiger\femalehead.dds"),
                (1, @"Actors\Character\Tiger\femalehead_msn.dds"),
                (7, @"Actors\Character\Tiger\femalehead_sk.dds"))),
            // Superset: same three plus an extra environment mask; lower FormKey, must lose.
            Indexed(Tex("000100:Skyrim.esm",
                (0, @"Actors\Character\Tiger\femalehead.dds"),
                (1, @"Actors\Character\Tiger\femalehead_msn.dds"),
                (2, @"Actors\Character\Tiger\femalehead_em.dds"),
                (7, @"Actors\Character\Tiger\femalehead_sk.dds"))),
            // Same diffuse only.
            Indexed(Tex("000200:Skyrim.esm",
                (0, @"Actors\Character\Tiger\femalehead.dds"))),
            Indexed(Tex("000300:Skyrim.esm",
                (0, @"Actors\Character\Other\femalehead.dds"))));

        var match = db.FindTextureSetByFaceTextures(
        [
            new FaceTextureRef(0, @"Actors\Character\Tiger\femalehead.dds"),
            new FaceTextureRef(1, @"Actors\Character\Tiger\femalehead_msn.dds"),
            new FaceTextureRef(7, @"Actors\Character\Tiger\femalehead_sk.dds"),
        ]);

        Assert.Equal("0FFFFF:Skyrim.esm", match?.FormKey);
        Assert.Null(db.FindTextureSetByFaceTextures([new FaceTextureRef(0, @"Actors\Character\Nobody\femalehead.dds")]));
    }

    [Fact]
    public void ResolveComplexion_UsesFaceTexturePaths_WhenThePresetOmittedItsComplexion()
    {
        using var db = Catalog(Indexed(Tex("051648:Skyrim.esm",
            (0, @"Actors\Character\HighPoly\femalehead.dds"),
            (1, @"Actors\Character\HighPoly\femalehead_msn.dds"),
            (7, @"Actors\Character\HighPoly\femalehead_sk.dds"))));
        var report = new ValidationReport();
        var appearance = new AppearanceSpec
        {
            TintLayers = [new TintLayerSpec(0, 0xFFB08060)],
            FaceTextures =
            [
                new FaceTextureRef(0, @"Actors\Character\HighPoly\femalehead.dds"),
                new FaceTextureRef(1, @"Actors\Character\HighPoly\femalehead_msn.dds"),
                new FaceTextureRef(7, @"Actors\Character\HighPoly\femalehead_sk.dds"),
            ],
        };

        var resolved = FollowerBuilder.ResolveComplexion(appearance, db, report);

        Assert.Equal("051648:Skyrim.esm", resolved.HeadTextureSet?.FormKey);
        Assert.Contains(report.Findings, f => f.Code == "FACE_HEAD_TEXTURE_FROM_PATHS"
            && f.Severity == ValidationSeverity.Info);
        Assert.DoesNotContain(report.Findings, f => f.Code == "FACE_HEAD_TEXTURE_UNRESOLVED");
    }

    [Fact]
    public void ResolveComplexion_KeepsANamedComplexion_WithoutSearchingThePaths()
    {
        using var db = Catalog(Indexed(Tex("051648:Skyrim.esm",
            (0, @"Actors\Character\HighPoly\femalehead.dds"))));
        var report = new ValidationReport();
        var appearance = new AppearanceSpec
        {
            HeadTextureSet = new RecordRef("051648:Skyrim.esm"),
            FaceTextures = [new FaceTextureRef(0, @"Actors\Character\Unrelated\femalehead.dds")],
        };

        var resolved = FollowerBuilder.ResolveComplexion(appearance, db, report);

        Assert.Equal("051648:Skyrim.esm", resolved.HeadTextureSet?.FormKey);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void ResolveComplexion_WarnsWhenTheNamedComplexionIsMissing_AndNothingMatchesThePaths()
    {
        using var db = Catalog(Indexed(Tex("000777:Skyrim.esm",
            (0, @"Actors\Character\Other\femalehead.dds"))));
        var report = new ValidationReport();
        var appearance = new AppearanceSpec
        {
            TintLayers = [new TintLayerSpec(0, 0xFFB08060)],
            HeadTextureSet = new RecordRef("0AAAAA:Skyrim.esm"),
            FaceTextures = [new FaceTextureRef(0, @"Actors\Character\Gone\femalehead.dds")],
        };

        var resolved = FollowerBuilder.ResolveComplexion(appearance, db, report);

        Assert.Null(resolved.HeadTextureSet);
        Assert.Contains(report.Findings, f => f.Code == "FACE_HEAD_TEXTURE_UNRESOLVED"
            && f.Severity == ValidationSeverity.Warning);
        Assert.DoesNotContain(report.Findings, f => f.Code == "FACE_HEAD_TEXTURE_FROM_PATHS");
    }
}
