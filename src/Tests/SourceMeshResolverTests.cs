using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.FaceGen;
using FollowerForge.SkyrimRecords;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// The SMP repair is only as good as the meshes it can find. Against the real game and catalogue:
/// a vanilla hair, its ExtraParts, and its mesh unpacked from the base-game BSA must all resolve.
/// Skipped when there is no Skyrim SE install or no catalogue.
/// </summary>
public sealed class SourceMeshResolverTests
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();

    [Fact]
    public void RealGame_AVanillaHairAndItsExtraParts_ResolveToReadableMeshes()
    {
        var root = ModManagers.GameRootResolver.Find();
        var data = root is null ? null : Path.Combine(root, "Data");
        if (data is null || !File.Exists(Path.Combine(data, "Skyrim.esm")) || !File.Exists(CatalogBuilder.DefaultDbPath))
        {
            Console.WriteLine("Source mesh resolver live check: NOT RUN (no game or no catalogue).");
            return;
        }

        CatalogDb catalog;
        try { catalog = new CatalogDb(CatalogBuilder.DefaultDbPath, Log); }
        catch (Exception ex) when (CatalogDb.IsCacheFailure(ex)) { return; }
        using var _ = catalog;

        var hair = catalog.SearchRecords(IndexedRecordType.HeadPart, "HairFemaleNord01", 20, "Skyrim.esm")
            .FirstOrDefault(r => string.Equals(r.EditorId, "HairFemaleNord01", StringComparison.OrdinalIgnoreCase));
        if (hair is null) return;   // a catalogue built without base-game records

        var env = new EnvironmentSnapshot
        {
            Manager = ModManagerKind.Vortex,
            ManagerLabel = "Vortex",
            GameRootPath = root!,
            GameDataPath = data,
            PluginDataPath = data,
            InstancePath = Path.Combine(Path.GetTempPath(), "ff_none"),
            StagingPath = Path.Combine(Path.GetTempPath(), "ff_none", "mods"),
            ProfilesPath = Path.Combine(Path.GetTempPath(), "ff_none", "profiles"),
            RuntimePluginsTxtPath = Path.Combine(Path.GetTempPath(), "ff_none", "plugins.txt"),
        };
        using var records = new RecordResolver(data, Log);
        var parts = SourceMeshResolver.DescribeHeadParts(
            new AppearanceSpec { HeadParts = [new RecordRef(hair.FormKey)] },
            key => records.ResolveHeadPart(key, k => catalog.GetRecord(k)?.WinningPlugin));

        // The hair and at least its hairline, which vanilla hairs pull in through ExtraParts.
        Assert.True(parts.Count >= 2, $"expected the hair plus its extra parts, got {parts.Count}");
        Assert.Equal("Hair", parts[0].Type);

        string? unpacked;
        using (var meshes = new SourceMeshResolver(env, catalog, Log))
        {
            foreach (var part in parts.Where(p => !string.IsNullOrWhiteSpace(p.ModelPath)))
            {
                var path = meshes.Resolve(Path.Combine("meshes", part.ModelPath!));
                Assert.True(path is not null, $"{part.EditorId}: {part.ModelPath} did not resolve");
                using var nif = new NifHeadFile();
                nif.Load(path!);
                Assert.NotEmpty(nif.Shapes());
            }
            unpacked = meshes.Resolve(Path.Combine("meshes", parts[0].ModelPath!));
        }
        // An archive copy lives in a private temp folder that is gone once the resolver is.
        if (unpacked is not null && !unpacked.StartsWith(data, StringComparison.OrdinalIgnoreCase))
            Assert.False(File.Exists(unpacked));
    }
}
