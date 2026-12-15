using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.ModManagers;
using FollowerForge.SkyrimRecords;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Skyrim;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// Regression cover for the 4.0.1 report: an MO2 user saw only mod-placed spots in the Places
/// list, no vanilla interiors or map markers, and zero places with just the vanilla masters
/// loaded. The MO2 plugin view held hardlinks to the plugins but no string archives, so every
/// localized name (cell and map marker) read back null.
/// </summary>
[Collection("builds")]
public sealed class Mo2LocationTests : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();
    private readonly string _ws = Path.Combine(Path.GetTempPath(), "ff_mo2loc_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_ws)) Directory.Delete(_ws, recursive: true); }
        catch (IOException) { }
    }

    private static readonly string[] Masters =
        ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"];

    private EnvironmentSnapshot Mo2Env(string root, string data, IEnumerable<string> loadOrder)
    {
        var instance = Path.Combine(_ws, "mo2");
        var profile = Path.Combine(instance, "profiles", "Test");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(Path.Combine(instance, "mods"));
        Directory.CreateDirectory(Path.Combine(instance, "overwrite"));
        var names = loadOrder.ToList();
        File.WriteAllLines(Path.Combine(profile, "loadorder.txt"), names);
        File.WriteAllLines(Path.Combine(profile, "plugins.txt"), names.Select(n => "*" + n));
        File.WriteAllLines(Path.Combine(profile, "modlist.txt"), []);
        return new EnvironmentSnapshot
        {
            Manager = ModManagerKind.Mo2,
            ManagerLabel = "Mod Organizer 2",
            GameRootPath = root,
            GameDataPath = data,
            PluginDataPath = Path.Combine(instance, "view"),
            InstancePath = instance,
            StagingPath = Path.Combine(instance, "mods"),
            ProfilesPath = Path.Combine(instance, "profiles"),
            RuntimePluginsTxtPath = Path.Combine(_ws, "runtime-plugins.txt"),
            ActiveProfileId = "Test",
            ActiveProfileReason = "test",
            Mo2ModPriority = [],
            Mo2OverwritePath = Path.Combine(instance, "overwrite"),
        };
    }

    [Fact]
    public void RealGame_Mo2VanillaOnly_IndexesBaseGameInteriorsAndMapMarkers()
    {
        var root = GameRootResolver.Find();
        var data = root is null ? null : Path.Combine(root, "Data");
        if (data is null || !File.Exists(Path.Combine(data, "Skyrim.esm")))
        {
            Console.WriteLine("MO2 location scan: NOT RUN (no Skyrim SE install found).");
            return;
        }

        var env = Mo2Env(root!, data, Masters);
        var library = new LocationLibraryBuilder(Log).Build(env, Path.Combine(_ws, "locations.json"));

        Assert.True(library.Locations.Count > 500,
            $"only {library.Locations.Count} places from the five base-game masters");
        var interiors = library.Locations.Where(l => l.Kind == LocationKind.Interior).ToList();
        Assert.True(interiors.Count > 400, $"only {interiors.Count} interior places");
        var mare = Assert.Single(interiors, l => l.Name == "The Bannered Mare" && l.CellEditorId == "WhiterunBanneredMare");
        Assert.Equal("Skyrim.esm", mare.RequiredPlugin);
        Assert.True(library.Locations.Count(l => l.Source == LocationSource.MapMarker) > 300,
            "base-game map markers are missing");
        Assert.Contains(library.Locations, l => l.Category == LocationCategory.Inn);
        Assert.Equal(library.Locations.Count,
            library.Locations.Select(l => l.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void RealGame_Mo2ProfileWithoutMastersInLoadOrder_StillIndexesThem()
    {
        var root = GameRootResolver.Find();
        var data = root is null ? null : Path.Combine(root, "Data");
        if (data is null || !File.Exists(Path.Combine(data, "Skyrim.esm")))
        {
            Console.WriteLine("MO2 location scan (missing masters): NOT RUN (no Skyrim SE install found).");
            return;
        }

        // A profile/tool that leaves the base masters out of loadorder.txt: the game still loads
        // them, so the catalogue and location library must too.
        var env = Mo2Env(root!, data, []);
        var entries = new LoadOrderBuilder(Log).BuildEntryList(env).Entries;
        Assert.Equal(Masters.Length, entries.Count);
        Assert.All(entries, e => Assert.True(e.Enabled));
        Assert.Equal(Masters, entries.Select(e => e.PluginFileName).ToArray());

        var library = new LocationLibraryBuilder(Log).Build(env, Path.Combine(_ws, "locations.json"));
        Assert.Contains(library.Locations, l => l.Name == "The Bannered Mare" && l.Kind == LocationKind.Interior);
        Assert.True(library.Locations.Count(l => l.Source == LocationSource.MapMarker) > 300);
    }

    [Fact]
    public void Mo2PathResolver_ResolvePlugins_PicksHighestPriorityModThenData()
    {
        var instance = Path.Combine(_ws, "mo2r");
        var mods = Path.Combine(instance, "mods");
        var data = Path.Combine(_ws, "game", "Data");
        Directory.CreateDirectory(Path.Combine(mods, "Low"));
        Directory.CreateDirectory(Path.Combine(mods, "High"));
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(mods, "Low", "Shared.esp"), "low");
        File.WriteAllText(Path.Combine(mods, "High", "Shared.esp"), "high");
        File.WriteAllText(Path.Combine(mods, "Low", "OnlyLow.esp"), "onlylow");
        File.WriteAllText(Path.Combine(data, "Skyrim.esm"), "data");
        var env = new EnvironmentSnapshot
        {
            Manager = ModManagerKind.Mo2,
            ManagerLabel = "Mod Organizer 2",
            GameRootPath = Path.Combine(_ws, "game"),
            GameDataPath = data,
            PluginDataPath = Path.Combine(instance, "view"),
            InstancePath = instance,
            StagingPath = mods,
            ProfilesPath = Path.Combine(instance, "profiles"),
            RuntimePluginsTxtPath = Path.Combine(_ws, "runtime.txt"),
            Mo2ModPriority = ["Low", "High"],
        };

        var resolved = Mo2PathResolver.ResolvePlugins(env, ["Shared.esp", "OnlyLow.esp", "Skyrim.esm", "Absent.esp"]);

        Assert.Equal(Path.Combine(mods, "High", "Shared.esp"), resolved["Shared.esp"]);
        Assert.Equal(Path.Combine(mods, "Low", "OnlyLow.esp"), resolved["OnlyLow.esp"]);
        Assert.Equal(Path.Combine(data, "Skyrim.esm"), resolved["Skyrim.esm"]);
        Assert.False(resolved.ContainsKey("Absent.esp"));
    }

    [Fact]
    public void LoadOrderBuilder_AddsImplicitMastersMissingFromLoadOrderTxt()
    {
        var game = Path.Combine(_ws, "game2");
        var data = Path.Combine(game, "Data");
        var profiles = Path.Combine(_ws, "profiles2");
        var profile = Path.Combine(profiles, "Test");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(profile);
        // Header-only stand-ins so PluginExists is true without a real game install.
        WriteHeaderOnly(data, ModKey.FromFileName("Skyrim.esm"));
        WriteHeaderOnly(data, ModKey.FromFileName("Update.esm"));
        WriteHeaderOnly(Path.Combine(data), ModKey.FromFileName("Mod.esp"));
        File.WriteAllLines(Path.Combine(profile, "loadorder.txt"), ["Mod.esp"]);
        File.WriteAllLines(Path.Combine(profile, "plugins.txt"), ["*Mod.esp"]);
        var env = new EnvironmentSnapshot
        {
            Manager = ModManagerKind.Vortex,
            ManagerLabel = "Vortex",
            GameRootPath = game,
            GameDataPath = data,
            PluginDataPath = data,
            InstancePath = Path.Combine(_ws, "vortex2"),
            StagingPath = Path.Combine(_ws, "vortex2", "mods"),
            ProfilesPath = profiles,
            RuntimePluginsTxtPath = Path.Combine(_ws, "runtime2.txt"),
            ActiveProfileId = "Test",
        };

        var entries = new LoadOrderBuilder(Log).BuildEntryList(env).Entries;

        Assert.Equal(["Skyrim.esm", "Update.esm", "Mod.esp"], entries.Select(e => e.PluginFileName).ToArray());
        Assert.Equal([0, 1, 2], entries.Select(e => e.Index).ToArray());
        Assert.All(entries, e => Assert.True(e.Enabled));
    }

    private static void WriteHeaderOnly(string directory, ModKey modKey)
    {
        Directory.CreateDirectory(directory);
        var mod = new SkyrimMod(modKey, VanillaForms.Release);
        mod.WriteToBinary(
            Path.Combine(directory, modKey.FileName.String),
            new BinaryWriteParameters { MastersListContent = MastersListContentOption.NoCheck });
    }
}
