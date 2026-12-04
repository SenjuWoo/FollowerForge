using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.SkyrimRecords;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Serilog;

namespace FollowerForge.Tests;

[Collection("builds")]
public sealed class LocationTests : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();
    private readonly string _ws = Path.Combine(Path.GetTempPath(), "ff_loc_" + Guid.NewGuid().ToString("N"));

    // Per-instance fake roots. A shared temp path let parallel test classes write the same fake game
    // folder, which failed one test at random and made the publish gate unreliable.
    private EnvironmentSnapshot FakeEnv() => new()
    {
        Manager = ModManagerKind.Vortex,
        ManagerLabel = "Vortex",
        GameRootPath = Path.Combine(_ws, "game"),
        GameDataPath = Path.Combine(_ws, "game", "Data"),
        PluginDataPath = Path.Combine(_ws, "game", "Data"),
        InstancePath = Path.Combine(_ws, "vortex"),
        StagingPath = Path.Combine(_ws, "vortex", "mods"),
        ProfilesPath = Path.Combine(_ws, "vortex", "profiles"),
        RuntimePluginsTxtPath = Path.Combine(_ws, "runtime.txt"),
    };

    private static SpawnLocation BanneredMare() => new()
    {
        Id = "the-bannered-mare-01605e",
        Name = "The Bannered Mare",
        Area = "Whiterun",
        Kind = LocationKind.Interior,
        CellFormKey = "01605E:Skyrim.esm",
        RequiredPlugin = "Skyrim.esm",
        X = 170, Y = -535, Z = 69,
        Popularity = 7,
    };

    /// <summary>
    /// Interior cells sit in blocks derived from their own FormID. These four expectations were
    /// read out of real Skyrim.esm cells, so a regression here means placements land in the
    /// wrong group and the game would not find the follower.
    /// </summary>
    [Theory]
    [InlineData(0x013870u, 4, 8)]   // RoriksteadFrostfruitInn
    [InlineData(0x015239u, 5, 8)]   // Morvunskar01
    [InlineData(0x0152AAu, 8, 9)]   // Ustengrav02
    [InlineData(0x01605Eu, 6, 0)]   // WhiterunBanneredMare
    public void InteriorBlocks_MatchRealSkyrimCells(uint formId, int block, int subBlock)
    {
        var (b, s) = CellPlacer.InteriorBlocks(formId);
        Assert.Equal(block, b);
        Assert.Equal(subBlock, s);
    }

    /// <summary>
    /// The no-location default is written into WhiterunWorld's persistent cell, so the numbers
    /// are world coordinates. GildergreenXMarkerREF (02158F) is the plaza at
    /// (24775.6, -4061.4, -2968). The inner main gate (01B1F3) is at
    /// (19367.3, -7433.1, -3547.4). A spot 4100 units past the tree is empty worldspace:
    /// the sandbox package's run speed then plays in place, and she is not in the city
    /// when the player changes cells.
    /// </summary>
    [Fact]
    public void DefaultWhiterunSpot_StandsOnThePlazaInFrontOfTheGildergreen()
    {
        const float treeX = 24775.639f;
        const float treeY = -4061.3545f;
        const float treeZ = -2968f;
        var (x, y, z) = VanillaForms.WhiterunDefaultPos;
        var dx = x - treeX;
        var dy = y - treeY;
        var horizontal = MathF.Sqrt(dx * dx + dy * dy);
        Assert.InRange(horizontal, 80f, 600f);
        Assert.InRange(z - treeZ, -80f, 40f);
    }

    [Fact]
    public void PlaceInInterior_CreatesBlockStructureWithSinglePersistentRef()
    {
        var mod = new SkyrimMod(ModKey.FromFileName("FF_Loc.esp"), SkyrimRelease.SkyrimSE) { IsSmallMaster = true };
        var npc = mod.Npcs.AddNew("FF_Loc_NPC");
        var placed = new PlacedNpc(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            Base = new FormLinkNullable<INpcGetter>(npc.FormKey),
        };

        CellPlacer.Place(mod, BanneredMare(), placed);

        var block = Assert.Single(mod.Cells.Records);
        Assert.Equal(6, block.BlockNumber);
        var sub = Assert.Single(block.SubBlocks);
        Assert.Equal(0, sub.BlockNumber);
        var cell = Assert.Single(sub.Cells);
        Assert.Equal(FormKey.Factory("01605E:Skyrim.esm"), cell.FormKey);
        // Exactly our reference — the room's own contents must never be copied in.
        Assert.Single(cell.Persistent);
        Assert.Empty(cell.Temporary);
    }

    [Fact]
    public void Compile_UsesLocationCoordinates()
    {
        var profile = new FollowerProfile
        {
            Name = "Loc Test",
            PluginName = "FF_LocTest.esp",
            Race = new RecordRef(VanillaForms.NordRace.ToString()),
            VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
            Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
            Placement = new PlacementSpec { LocationId = "the-bannered-mare-01605e" },
        };

        var result = new FollowerCompiler(Log).Compile(profile, BanneredMare());

        var placed = result.Mod.Cells.Records
            .SelectMany(b => b.SubBlocks)
            .SelectMany(s => s.Cells)
            .SelectMany(c => c.Persistent)
            .OfType<IPlacedNpcGetter>()
            .Single();
        Assert.Equal(170, placed.Placement!.Position.X);
        Assert.Equal(-535, placed.Placement.Position.Y);
        Assert.Equal(result.Mod.Npcs.First().FormKey, placed.Base.FormKey);
    }

    /// <summary>
    /// A profile that names only the Whiterun cell has said where she loads, not where she
    /// stands. Studio's own default profile is exactly that shape, and 0,0,0 is the worldspace
    /// origin — the far corner of the map, which reads in game as a follower who is not there,
    /// or who runs on the spot because her sandbox has nowhere to walk.
    /// </summary>
    [Fact]
    public void Compile_WhiterunCellWithoutCoordinates_LandsOnThePlaza()
    {
        var profile = new FollowerProfile
        {
            Name = "Cell Only",
            PluginName = "FF_CellOnly.esp",
            Race = new RecordRef(VanillaForms.NordRace.ToString()),
            VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
            Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
            Placement = new PlacementSpec
            {
                Cell = new RecordRef(VanillaForms.WhiterunWorldPersistentCell.ToString()),
            },
        };

        var result = new FollowerCompiler(Log).Compile(profile, location: null);

        var placed = result.Mod.Worldspaces.Single().TopCell!.Persistent
            .OfType<IPlacedNpcGetter>().Single();
        var (x, y, z) = VanillaForms.WhiterunDefaultPos;
        Assert.Equal(x, placed.Placement!.Position.X, 3);
        Assert.Equal(y, placed.Placement.Position.Y, 3);
        Assert.Equal(z, placed.Placement.Position.Z, 3);
    }

    [Fact]
    public void Compile_WhiterunCellWithCoordinates_KeepsThem()
    {
        var profile = new FollowerProfile
        {
            Name = "Cell With Spot",
            PluginName = "FF_CellWithSpot.esp",
            Race = new RecordRef(VanillaForms.NordRace.ToString()),
            VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
            Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
            Placement = new PlacementSpec
            {
                Cell = new RecordRef(VanillaForms.WhiterunWorldPersistentCell.ToString()),
                X = 100, Y = -200, Z = 300,
            },
        };

        var result = new FollowerCompiler(Log).Compile(profile, location: null);

        var placed = result.Mod.Worldspaces.Single().TopCell!.Persistent
            .OfType<IPlacedNpcGetter>().Single();
        Assert.Equal(100, placed.Placement!.Position.X, 3);
        Assert.Equal(-200, placed.Placement.Position.Y, 3);
        Assert.Equal(300, placed.Placement.Position.Z, 3);
    }

    [Fact]
    public void Compile_ManualCellPlacement_DoesNotHardcodeWhiterun()
    {
        // Manual Cell + XYZ without LocationId must place into the specified interior cell,
        // not WhiterunWorld's persistent cell (the 3.2.7/3.2.8 bug).
        var profile = new FollowerProfile
        {
            Name = "Manual Cell",
            PluginName = "FF_ManualCell.esp",
            Race = new RecordRef(VanillaForms.NordRace.ToString()),
            VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
            Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
            Placement = new PlacementSpec
            {
                Cell = new RecordRef("01605E:Skyrim.esm"),
                X = 12, Y = 34, Z = 56,
            },
        };

        var result = new FollowerCompiler(Log).Compile(profile, location: null);

        Assert.Empty(result.Mod.Worldspaces);
        var cell = result.Mod.Cells.Records
            .SelectMany(b => b.SubBlocks)
            .SelectMany(s => s.Cells)
            .Single();
        Assert.Equal(FormKey.Factory("01605E:Skyrim.esm"), cell.FormKey);
        Assert.Equal(44, cell.FormVersion);
        var placed = Assert.Single(cell.Persistent.OfType<IPlacedNpcGetter>());
        Assert.Equal(12, placed.Placement!.Position.X);
        Assert.Equal(34, placed.Placement.Position.Y);
        Assert.Equal(56, placed.Placement.Position.Z);
    }

    [Fact]
    public void Compile_ManualExteriorWithWorldspace_UsesThatWorldspace()
    {
        var solstheim = FormKey.Factory("000800:Dragonborn.esm");
        var solstheimCell = FormKey.Factory("000801:Dragonborn.esm");
        var profile = new FollowerProfile
        {
            Name = "Solstheim Spot",
            PluginName = "FF_Solstheim.esp",
            Race = new RecordRef(VanillaForms.NordRace.ToString()),
            VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
            Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
            Placement = new PlacementSpec
            {
                Cell = new RecordRef(solstheimCell.ToString()),
                Worldspace = new RecordRef(solstheim.ToString()),
                X = 1000, Y = 2000, Z = 300,
            },
        };

        var result = new FollowerCompiler(Log).Compile(profile, location: null);

        var ws = Assert.Single(result.Mod.Worldspaces);
        Assert.Equal(solstheim, ws.FormKey);
        Assert.NotNull(ws.TopCell);
        Assert.Equal(solstheimCell, ws.TopCell!.FormKey);
        Assert.Equal(44, ws.TopCell.FormVersion);
        var placed = Assert.Single(ws.TopCell.Persistent.OfType<IPlacedNpcGetter>());
        Assert.Equal(1000, placed.Placement!.Position.X);
    }

    [Fact]
    public void CopyOfCell_ForcesFormVersion44EvenWhenSourceIsOlder()
    {
        // Simulate a Skyrim.esm-era cell (FormVersion 40) used as the placement source.
        var sourceMod = new SkyrimMod(ModKey.FromFileName("Skyrim.esm"), SkyrimRelease.SkyrimSE);
        var sourceCell = new Cell(FormKey.Factory("01605E:Skyrim.esm"), SkyrimRelease.SkyrimSE)
        {
            FormVersion = 40,
            EditorID = "WhiterunBanneredMare",
        };
        var outMod = new SkyrimMod(ModKey.FromFileName("FF_Fv.esp"), SkyrimRelease.SkyrimSE) { IsSmallMaster = true };
        var placed = new PlacedNpc(outMod.GetNextFormKey(), SkyrimRelease.SkyrimSE);
        CellPlacer.PlaceInInterior(outMod, sourceCell.FormKey, placed, sourceCell);

        var cell = outMod.Cells.Records.SelectMany(b => b.SubBlocks).SelectMany(s => s.Cells).Single();
        Assert.Equal(44, cell.FormVersion);
        Assert.Equal("WhiterunBanneredMare", cell.EditorID);
    }

    [Fact]
    public void Build_UnknownLocationId_FailsLoudlyInsteadOfSilentlyMovingTheFollower()
    {
        var profile = new FollowerProfile
        {
            Name = "Bad Location",
            PluginName = "FF_BadLocation.esp",
            Race = new RecordRef(VanillaForms.NordRace.ToString()),
            VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
            Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
            Placement = new PlacementSpec { LocationId = "no-such-place-999999" },
        };

        var result = new FollowerBuilder(Log).Build(profile, FakeEnv(), _ws);

        Assert.False(result.Success);
        Assert.Contains(result.Validation.Findings,
            f => f.Code is "LOCATION_UNKNOWN" or "LOCATION_NO_LIBRARY");
    }

    [Fact]
    public void Library_RoundTripsAndSearches()
    {
        var path = Path.Combine(_ws, "locations.json");
        Directory.CreateDirectory(_ws);
        var library = new LocationLibrary
        {
            SchemaVersion = LocationLibrary.CurrentSchemaVersion,
            GeneratedAtUtc = DateTime.UtcNow.ToString("O"),
            ScannedPlugins = 2,
            Locations = [BanneredMare(), BanneredMare() with { Id = "sleeping-giant-0133c6", Name = "Sleeping Giant Inn", Area = "Riverwood" }],
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(library, ProfileIo.Options));

        var loaded = LocationLibraryBuilder.Load(path);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Locations.Count);

        Assert.Single(LocationLibraryBuilder.Search(loaded, "sleeping"));
        Assert.Single(LocationLibraryBuilder.Search(loaded, "whiterun"));   // matches by Area
        Assert.Equal(2, LocationLibraryBuilder.Search(loaded, null).Count);
    }

    // ---------------- base-game harvest (synthetic masters) ----------------

    private static readonly FormKey TestWorld = FormKey.Factory("00003C:Skyrim.esm");
    private static readonly FormKey TestWorldTop = FormKey.Factory("000D74:Skyrim.esm");

    /// <summary>
    /// A tiny "Skyrim.esm": an inn reached from outside and from its own cellar, a farm marker with
    /// a fast-travel heading, an unlinked cave marker, and the location records that tag them.
    /// </summary>
    private static (SkyrimMod Master, SkyrimMod Mod) SyntheticLoadOrder()
    {
        var master = new SkyrimMod(ModKey.FromFileName("Skyrim.esm"), SkyrimRelease.SkyrimSE);
        var inn = master.Keywords.AddNew("LocTypeInn");
        var city = master.Keywords.AddNew("LocTypeCity");
        var dungeon = master.Keywords.AddNew("LocTypeDungeon");

        var cityLocation = master.Locations.AddNew("FFCityLocation");
        cityLocation.Name = "Whiterun";
        cityLocation.Keywords = [city.ToLink()];
        var innLocation = master.Locations.AddNew("FFInnLocation");
        innLocation.Name = "The Drunken Horker";
        innLocation.Keywords = [inn.ToLink()];
        innLocation.ParentLocation.SetTo(cityLocation);
        var cryptLocation = master.Locations.AddNew("FFCryptLocation");
        cryptLocation.Name = "Old Crypt";
        cryptLocation.Keywords = [dungeon.ToLink()];

        // Interior cells: the inn, its cellar, a crypt and a QA cell that must be ignored.
        var innCell = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        { EditorID = "FFDrunkenHorker", Name = "The Drunken Horker", Flags = Cell.Flag.IsInteriorCell };
        innCell.Location.SetTo(innLocation);
        var cellar = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        { EditorID = "FFDrunkenHorkerCellar", Name = "Horker Cellar", Flags = Cell.Flag.IsInteriorCell };
        var crypt = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        { EditorID = "FFOldCrypt", Name = "Old Crypt", Flags = Cell.Flag.IsInteriorCell };
        crypt.Location.SetTo(cryptLocation);
        var qa = new Cell(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        { EditorID = "QASmokeCell", Name = "QA Smoke", Flags = Cell.Flag.IsInteriorCell };

        var world = new Worldspace(TestWorld, SkyrimRelease.SkyrimSE) { EditorID = "Tamriel", Name = "Skyrim" };
        var top = new Cell(TestWorldTop, SkyrimRelease.SkyrimSE);
        world.TopCell = top;
        master.Worldspaces.Add(world);

        PlacedObject Door(Cell inCell, P3Float at)
        {
            var door = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
            { Placement = new Placement { Position = at } };
            inCell.Persistent.Add(door);
            return door;
        }
        static void Link(PlacedObject from, PlacedObject to, P3Float arrival, float rotZ) =>
            from.TeleportDestination = new TeleportDestination
            {
                Door = to.ToLink<IPlacedObjectGetter>(),
                Position = arrival,
                Rotation = new P3Float(0, 0, rotZ),
            };

        var innFront = Door(innCell, new P3Float(-128, -1152, 120));
        var street = Door(top, new P3Float(20000, -8000, -3500));
        var innStairs = Door(innCell, new P3Float(400, 400, 0));
        var cellarStairs = Door(cellar, new P3Float(0, 0, -200));
        var cryptGate = Door(crypt, new P3Float(10, 10, 10));
        var hillside = Door(top, new P3Float(50000, 50000, 2000));
        var qaDoor = Door(qa, new P3Float(0, 0, 0));
        var qaExit = Door(top, new P3Float(1, 1, 1));
        // Street door → inn: arrival next to the inn's front door. Cellar stairs → inn: a second
        // arrival that must lose to the outdoor one.
        Link(street, innFront, new P3Float(-125, -1101, 68), 1.5f);
        Link(innFront, street, new P3Float(20000, -7900, -3500), 0);
        Link(cellarStairs, innStairs, new P3Float(390, 390, 0), 3f);
        Link(innStairs, cellarStairs, new P3Float(5, 5, -200), 0);
        Link(hillside, cryptGate, new P3Float(20, 20, 10), 0);
        Link(cryptGate, hillside, new P3Float(50000, 49900, 2000), 0);
        // Load doors always come in linked pairs; the arrival side is found through the pair.
        Link(qaExit, qaDoor, new P3Float(0, 0, 0), 0);
        Link(qaDoor, qaExit, new P3Float(1, 1, 1), 0);

        // Map markers: a farm with a fast-travel heading, and a cave nobody tagged.
        var heading = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Position = new P3Float(30100, -15000, -4600), Rotation = new P3Float(0, 0, 2f) },
        };
        heading.Base.SetTo(FormKey.Factory("000034:Skyrim.esm"));
        var farm = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Position = new P3Float(30000, -15000, -4500) },
            MapMarker = new MapMarker { Name = "Pelagia Farm", Type = MapMarker.MarkerType.Farm },
        };
        farm.LinkedReferences.Add(new LinkedReferences { Reference = heading.ToLink<IPlacedGetter>() });
        var cave = new PlacedObject(master.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Position = new P3Float(-60000, 70000, 900) },
            MapMarker = new MapMarker { Name = "Wolf Den", Type = MapMarker.MarkerType.Cave },
        };
        top.Persistent.Add(heading);
        top.Persistent.Add(farm);
        top.Persistent.Add(cave);

        foreach (var interior in new[] { innCell, cellar, crypt, qa })
        {
            var (b, s) = CellPlacer.InteriorBlocks(interior.FormKey.ID);
            var block = master.Cells.Records.FirstOrDefault(x => x.BlockNumber == b)
                ?? new CellBlock { BlockNumber = b, GroupType = GroupTypeEnum.InteriorCellBlock };
            if (!master.Cells.Records.Contains(block)) master.Cells.Records.Add(block);
            var sub = block.SubBlocks.FirstOrDefault(x => x.BlockNumber == s)
                ?? new CellSubBlock { BlockNumber = s, GroupType = GroupTypeEnum.InteriorCellSubBlock };
            if (!block.SubBlocks.Contains(sub)) block.SubBlocks.Add(sub);
            sub.Cells.Add(interior);
        }

        // A mod that places its own NPC in an ordinary outdoor grid cell of the same worldspace.
        var mod = new SkyrimMod(ModKey.FromFileName("FF_Grid.esp"), SkyrimRelease.SkyrimSE);
        var npc = mod.Npcs.AddNew("FFGridNpc");
        var gridCell = new Cell(FormKey.Factory("00ABCD:Skyrim.esm"), SkyrimRelease.SkyrimSE)
        {
            EditorID = "FFRiverbank",
            Grid = new CellGrid { Point = new P2Int(4, -3) },
        };
        var actor = new PlacedNpc(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE)
        {
            Placement = new Placement { Position = new P3Float(17000, -11000, -3000) },
        };
        actor.Base.SetTo(npc);
        gridCell.Temporary.Add(actor);
        var modWorld = new Worldspace(TestWorld, SkyrimRelease.SkyrimSE) { EditorID = "Tamriel" };
        modWorld.SubCells.Add(new WorldspaceBlock
        {
            BlockNumberX = 0, BlockNumberY = -1,
            Items = { new WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = -1, Items = { gridCell } } },
        });
        mod.Worldspaces.Add(modWorld);
        return (master, mod);
    }

    private static IReadOnlyList<SpawnLocation> ScanSynthetic()
    {
        var (master, mod) = SyntheticLoadOrder();
        return new LocationScanner(Log).ScanMods([master, mod]);
    }

    [Fact]
    public void BaseGameInterior_SpawnsAtTheArrivalPointOfItsOutdoorDoor()
    {
        var spots = ScanSynthetic();

        var inn = Assert.Single(spots, l => l.Name == "The Drunken Horker");
        Assert.Equal(LocationKind.Interior, inn.Kind);
        Assert.Equal(LocationSource.DoorArrival, inn.Source);
        // The street door's XTEL, not the cellar's: the main entrance wins.
        Assert.Equal(-125, inn.X);
        Assert.Equal(-1101, inn.Y);
        Assert.Equal(1.5f, inn.RotationZ);
        Assert.Equal("Skyrim.esm", inn.RequiredPlugin);
        // Reached only from the inn, still a place: the arrival from another interior counts.
        Assert.Single(spots, l => l.Name == "Horker Cellar");
        Assert.DoesNotContain(spots, l => l.Name == "QA Smoke");
    }

    [Fact]
    public void Categories_ComeFromLocationKeywords_ThenTheMarkerIcon()
    {
        var spots = ScanSynthetic();

        var inn = spots.Single(l => l.Name == "The Drunken Horker");
        Assert.Equal(LocationCategory.Inn, inn.Category);
        Assert.Equal("Whiterun", inn.Area);       // parent LCTN with LocTypeCity
        Assert.False(inn.Hostile);

        var crypt = spots.Single(l => l.Name == "Old Crypt");
        Assert.Equal(LocationCategory.Dungeon, crypt.Category);
        Assert.True(crypt.Hostile);

        var cave = spots.Single(l => l.Name == "Wolf Den");
        Assert.Equal(LocationCategory.Cave, cave.Category);
        Assert.True(cave.Hostile);                // untagged marker: the icon decides

        // Inns first; hostile places last in the list and out of a default search.
        Assert.Equal("The Drunken Horker", spots[0].Name);
        var library = new LocationLibrary
        {
            SchemaVersion = LocationLibrary.CurrentSchemaVersion,
            GeneratedAtUtc = "x", ScannedPlugins = 2, Locations = spots,
        };
        Assert.DoesNotContain(LocationLibraryBuilder.Search(library, null, 100), l => l.Hostile);
        Assert.Contains(LocationLibraryBuilder.Search(library, null, 100, includeHostile: true), l => l.Hostile);
        Assert.Equal("Pelagia Farm",
            Assert.Single(LocationLibraryBuilder.Search(library, null, 100, LocationCategory.Farm)).Name);
    }

    [Fact]
    public void MapMarker_SpawnsAtItsFastTravelHeading_InThePersistentCell()
    {
        var farm = Assert.Single(ScanSynthetic(), l => l.Name == "Pelagia Farm");

        Assert.Equal(LocationSource.MapMarker, farm.Source);
        Assert.Equal(LocationCategory.Farm, farm.Category);
        Assert.Equal(LocationKind.Exterior, farm.Kind);
        Assert.Equal(TestWorldTop.ToString(), farm.CellFormKey);
        Assert.Equal(TestWorld.ToString(), farm.WorldspaceFormKey);
        Assert.Null(farm.GridX);
        Assert.True(farm.Placeable);
        Assert.Equal(30100, farm.X);              // the heading, not the marker itself
        Assert.Equal(2f, farm.RotationZ);
    }

    [Fact]
    public void OutdoorGridSpot_IsPlaceable_AndWrittenIntoTheWorldspacePersistentCell()
    {
        var grid = Assert.Single(ScanSynthetic(), l => l.Source == LocationSource.ModPlacement);
        Assert.Equal(4, grid.GridX);
        Assert.Equal("00ABCD:Skyrim.esm", grid.CellFormKey);
        Assert.Equal(TestWorldTop.ToString(), grid.PersistentCellFormKey);
        Assert.Equal(TestWorldTop.ToString(), grid.PlacementCellFormKey);
        Assert.True(grid.Placeable);

        var mod = new SkyrimMod(ModKey.FromFileName("FF_GridOut.esp"), SkyrimRelease.SkyrimSE) { IsSmallMaster = true };
        var placed = new PlacedNpc(mod.GetNextFormKey(), SkyrimRelease.SkyrimSE);
        CellPlacer.Place(mod, grid, placed, new Cell(TestWorldTop, SkyrimRelease.SkyrimSE));

        var ws = Assert.Single(mod.Worldspaces);
        Assert.Equal(TestWorld, ws.FormKey);
        Assert.Equal(TestWorldTop, ws.TopCell!.FormKey);
        Assert.Same(placed, Assert.Single(ws.TopCell.Persistent));
        Assert.Empty(ws.SubCells);                // never a temporary grid cell group

        // An old library's grid spot (no persistent cell recorded) stays refused.
        Assert.False((grid with { PersistentCellFormKey = null }).Placeable);
    }

    [Fact]
    public void Library_FromAnOlderScanner_IsRescannedNotLoaded()
    {
        Directory.CreateDirectory(_ws);
        var path = Path.Combine(_ws, "old-locations.json");
        // Shape written by 3.9.0: no SchemaVersion, no categories.
        File.WriteAllText(path, """
            {"GeneratedAtUtc":"2026-11-13T00:00:00Z","ScannedPlugins":3,"Locations":[
             {"Id":"the-bannered-mare-01605e","Name":"The Bannered Mare","Kind":"Interior",
              "CellFormKey":"01605E:Skyrim.esm","RequiredPlugin":"Skyrim.esm","Placeable":true}]}
            """);
        Assert.Null(LocationLibraryBuilder.Load(path));

        File.WriteAllText(path, "{ not json");
        Assert.Null(LocationLibraryBuilder.Load(path));

        var current = new LocationLibrary
        {
            SchemaVersion = LocationLibrary.CurrentSchemaVersion,
            GeneratedAtUtc = "x", ScannedPlugins = 1,
            Locations = [BanneredMare() with { Category = LocationCategory.Inn }],
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(current, ProfileIo.Options));
        var loaded = LocationLibraryBuilder.Load(path);
        Assert.NotNull(loaded);
        Assert.Equal(LocationCategory.Inn, loaded!.Locations.Single().Category);
        Assert.Contains("\"Category\": \"Inn\"", File.ReadAllText(path));
    }

    // ---------------- real game (skipped cleanly when absent) ----------------

    /// <summary>
    /// Scans only the five base-game masters of the real install (never the user's full load order
    /// or the stored library), then builds a follower at a farm and runs the normal validators.
    /// </summary>
    [Fact]
    public void RealGame_LibraryHasTheBaseGamePlaces_AndAFarmFollowerValidates()
    {
        var root = ModManagers.GameRootResolver.Find();
        var data = root is null ? null : Path.Combine(root, "Data");
        if (data is null || !File.Exists(Path.Combine(data, "Skyrim.esm")))
        {
            Console.WriteLine("Locations live scan: NOT RUN (no Skyrim SE install found).");
            return;
        }

        var masters = new[] { "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm" }
            .Select(name => Path.Combine(data, name))
            .Where(File.Exists)
            .Select(path => SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE))
            .ToList();
        try
        {
            var spots = new LocationScanner(Log).ScanMods(masters);

            var mare = Assert.Single(spots, l => l.Name == "The Bannered Mare" && l.Kind == LocationKind.Interior);
            Assert.Single(spots, l => l.Name == "The Bee and Barb" && l.Kind == LocationKind.Interior);
            Assert.Contains(spots, l => l.Name == "High Hrothgar");
            Assert.True(spots.Count(l => l.Category == LocationCategory.Farm) >= 10,
                $"only {spots.Count(l => l.Category == LocationCategory.Farm)} farms");
            Assert.Equal(spots.Count, spots.Select(l => l.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            // The id earlier versions gave the inn, so profiles saved against them still resolve.
            Assert.Equal("the-bannered-mare-01605e", mare.Id);
            Assert.Equal(LocationCategory.Inn, mare.Category);

            // XTEL semantics on real data: the arrival point lies inside the inn, next to one of
            // its own entrance doors.
            Assert.Equal(LocationSource.DoorArrival, mare.Source);
            var innCell = masters[0].Cells.Records.SelectMany(b => b.SubBlocks).SelectMany(s => s.Cells)
                .Single(c => c.FormKey == FormKey.Factory(mare.CellFormKey));
            var nearestDoor = innCell.Persistent.OfType<IPlacedObjectGetter>()
                .Where(r => r.TeleportDestination is not null && r.Placement is not null)
                .Min(r => MathF.Sqrt(MathF.Pow(r.Placement!.Position.X - mare.X, 2)
                    + MathF.Pow(r.Placement.Position.Y - mare.Y, 2)));
            Assert.InRange(nearestDoor, 0f, 300f);

            var farm = spots.First(l => l.Category == LocationCategory.Farm && l.Source == LocationSource.MapMarker && !l.Hostile);
            Console.WriteLine($"Locations live scan: RUN, {spots.Count} places, farm follower at {farm.Display}.");
            var env = FakeEnv() with { GameRootPath = root!, GameDataPath = data, PluginDataPath = data };
            var profile = new FollowerProfile
            {
                Name = "Farm Hand",
                PluginName = "FF_FarmHand.esp",
                Race = new RecordRef(VanillaForms.NordRace.ToString()),
                VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
                Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
                Placement = new PlacementSpec { LocationId = farm.Id },
            };

            var result = new FollowerBuilder(Log).Build(profile, env, _ws, location: farm);

            Assert.True(result.Success, string.Join("; ", result.Validation.Findings
                .Where(f => f.Severity == ValidationSeverity.Error).Select(f => $"{f.Code}: {f.Message}")));
            using var written = SkyrimMod.CreateFromBinaryOverlay(result.PluginPath, SkyrimRelease.SkyrimSE);
            var ws = Assert.Single(written.Worldspaces);
            Assert.Equal(farm.WorldspaceFormKey, ws.FormKey.ToString());
            Assert.Equal(farm.CellFormKey, ws.TopCell!.FormKey.ToString());
            Assert.Single(ws.TopCell.Persistent.OfType<IPlacedNpcGetter>());
        }
        finally
        {
            foreach (var master in masters) master.Dispose();
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_ws)) Directory.Delete(_ws, recursive: true); }
        catch (IOException) { }
    }
}
