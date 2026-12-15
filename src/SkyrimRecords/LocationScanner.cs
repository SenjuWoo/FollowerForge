using FollowerForge.Domain;
using FollowerForge.ModManagers;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Serilog;

namespace FollowerForge.SkyrimRecords;

/// <summary>
/// Builds the spawn-location library from three sources:
/// <list type="bullet">
/// <item>every installed plugin that places its OWN NPC somewhere (evidence the spot works);</item>
/// <item>the base game's named interiors, at the point a traveller arrives through the door;</item>
/// <item>the base game's named map markers (fast-travel spots) in the outdoor worldspaces.</item>
/// </list>
/// The base game is read from its five masters once; all door refs and map markers there sit in
/// persistent groups, so the outdoor temporary cells (most of the file) are never walked.
/// </summary>
public sealed class LocationScanner(ILogger log)
{
    private sealed record RawPlacement(
        FormKey Cell, string? CellName, string? CellEditorId, FormKey? Worldspace,
        float X, float Y, float Z, float RotZ, string Plugin, LocationKind Kind, FormKey? CellLocation,
        string? WorldspaceName = null, (short X, short Y)? Grid = null);

    private sealed record CellInfo(FormKey Key, string? Name, string? EditorId, bool Interior, FormKey? Location);

    private sealed record Door(FormKey Ref, FormKey Cell, FormKey Destination, P3Float Position, P3Float Rotation);

    private sealed record Marker(
        FormKey Ref, FormKey Worldspace, FormKey PersistentCell, string Name, MapMarker.MarkerType Type,
        P3Float Position, P3Float Rotation, FormKey? Heading);

    private sealed record LocationRecord(string? Name, IReadOnlyList<FormKey> Keywords, FormKey? Parent);

    private sealed record Spot(P3Float Position, float RotZ, LocationSource Source, bool FromExterior);

    /// <summary>Everything read from the base-game masters and the load order's LCTN records.</summary>
    private sealed class GameData
    {
        public readonly Dictionary<FormKey, CellInfo> Cells = new();
        public readonly Dictionary<FormKey, Door> Doors = new();
        public readonly Dictionary<FormKey, FormKey> RefCell = new();
        public readonly Dictionary<FormKey, (FormKey Ref, P3Float Position, float RotZ)> Residents = new();
        public readonly Dictionary<FormKey, Marker> Markers = new();
        public readonly Dictionary<FormKey, (P3Float Position, P3Float Rotation, FormKey Base)> PersistentRefs = new();
        public readonly Dictionary<FormKey, FormKey> PersistentCells = new();
        public readonly Dictionary<FormKey, string?> WorldspaceNames = new();
        public readonly Dictionary<FormKey, LocationRecord> Locations = new();
        public readonly Dictionary<FormKey, FormKey> MarkerLocations = new();
        public readonly Dictionary<FormKey, string> KeywordEditorIds = new();
        public readonly Dictionary<(FormKey Worldspace, int X, int Y), FormKey> GridLocations = new();
    }

    /// <summary>Width of one exterior cell in world units.</summary>
    private const float CellSize = 4096f;

    /// <summary>XMarkerHeading: the fast-travel arrival marker a map marker links to.</summary>
    private static readonly FormKey XMarkerHeading = FormKey.Factory("000034:Skyrim.esm");

    /// <param name="cellNameLookup">FormKey → winning display name (from the catalogue), for cells whose override drops the name.</param>
    /// <param name="pluginSourceMods">Plugin file name → Vortex staging mod folder.</param>
    public IReadOnlyList<SpawnLocation> Scan(
        LoadOrderBuilder.BuiltLoadOrder loadOrder,
        Func<string, string?>? cellNameLookup = null,
        IReadOnlyDictionary<string, string>? pluginSourceMods = null)
    {
        var mods = loadOrder.LoadOrder.ListedOrder
            .Select(listing => listing.Mod)
            .Where(mod => mod is not null)
            .Select(mod => mod!)
            .ToList();
        return ScanMods(mods, cellNameLookup, pluginSourceMods);
    }

    /// <summary>Scans plugins given in load order (lowest priority first).</summary>
    public IReadOnlyList<SpawnLocation> ScanMods(
        IReadOnlyList<ISkyrimModGetter> modsInLoadOrder,
        Func<string, string?>? cellNameLookup = null,
        IReadOnlyDictionary<string, string>? pluginSourceMods = null)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var raw = new List<RawPlacement>();
        var game = new GameData();
        var scanned = 0;
        var baseMasters = 0;

        foreach (var mod in modsInLoadOrder)
        {
            var pluginName = mod.ModKey.FileName.String;
            try
            {
                // LCTN records from every plugin, last one wins, so a mod that re-parents or
                // re-tags a location is honoured.
                CollectLocations(mod, game);
                if (IsHarvestedMaster(pluginName))
                {
                    CollectBaseGame(mod, game);
                    baseMasters++;
                    continue;
                }
                if (IsBaseGame(pluginName)) continue;
                scanned++;
                CollectInteriors(mod, pluginName, raw);
                CollectExteriors(mod, pluginName, raw, game);
            }
            catch (Exception ex)
            {
                // A malformed plugin must never abort the whole scan.
                log.Warning("Location scan skipped {Plugin}: {Error}", pluginName, ex.Message);
            }
        }

        log.Information(
            "Location scan read {Masters} base-game masters ({Doors} doors, {Markers} map markers, {Cells} cells) "
            + "and {Count} plugins ({Raw} custom-NPC placements) in {Ms} ms",
            baseMasters, game.Doors.Count, game.Markers.Count, game.Cells.Count, scanned, raw.Count,
            started.ElapsedMilliseconds);
        if (baseMasters == 0)
            log.Warning("Location scan read no base-game masters (Skyrim.esm and its DLCs); vanilla interiors and map markers are missing from the library.");
        else if (game.Cells.Count > 0 && game.Markers.Count == 0 && game.Cells.Values.All(c => string.IsNullOrWhiteSpace(c.Name)))
            log.Warning("Location scan found no readable cell or map-marker names; the plugin string tables (.strings files or string archives) could not be read.");
        return Aggregate(raw, game, cellNameLookup, pluginSourceMods);
    }

    // ------------------------------------------------------------------ collection

    private static void CollectLocations(ISkyrimModGetter mod, GameData game)
    {
        foreach (var location in mod.Locations)
        {
            game.Locations[location.FormKey] = new LocationRecord(
                location.Name?.String,
                location.Keywords?.Select(k => k.FormKey).ToList() ?? [],
                location.ParentLocation.IsNull ? null : location.ParentLocation.FormKey);
            if (!location.WorldLocationMarkerRef.IsNull)
                game.MarkerLocations[location.WorldLocationMarkerRef.FormKey] = location.FormKey;
        }
    }

    private static void CollectBaseGame(ISkyrimModGetter mod, GameData game)
    {
        foreach (var keyword in mod.Keywords)
            if (!string.IsNullOrEmpty(keyword.EditorID))
                game.KeywordEditorIds[keyword.FormKey] = keyword.EditorID;

        foreach (var block in mod.Cells.Records)
            foreach (var sub in block.SubBlocks)
                foreach (var cell in sub.Cells)
                {
                    RememberCell(cell, interior: true, game);
                    // Load doors are always persistent; temporary refs are skipped on purpose.
                    foreach (var placed in cell.Persistent)
                    {
                        switch (placed)
                        {
                            case IPlacedObjectGetter obj:
                                RememberDoor(obj, cell.FormKey, game);
                                break;
                            case IPlacedNpcGetter npc when npc.Placement is { } p:
                                // Deterministic fallback spot: the resident with the lowest FormID.
                                if (!game.Residents.TryGetValue(cell.FormKey, out var known)
                                    || npc.FormKey.ID < known.Ref.ID)
                                    game.Residents[cell.FormKey] = (npc.FormKey, p.Position, p.Rotation.Z);
                                break;
                        }
                    }
                }

        foreach (var ws in mod.Worldspaces)
        {
            if (ws.Name?.String is { Length: > 0 } wsName) game.WorldspaceNames[ws.FormKey] = wsName;
            else game.WorldspaceNames.TryAdd(ws.FormKey, Humanize(ws.EditorID));

            if (ws.TopCell is { } top)
            {
                game.PersistentCells[ws.FormKey] = top.FormKey;
                RememberCell(top, interior: false, game);
                foreach (var obj in top.Persistent.OfType<IPlacedObjectGetter>())
                {
                    RememberDoor(obj, top.FormKey, game);
                    if (obj.Placement is { } p)
                        game.PersistentRefs[obj.FormKey] = (p.Position, p.Rotation, obj.Base.FormKey);
                    if (obj.MapMarker is { } marker && marker.Name?.String is { Length: > 0 } markerName
                        && obj.Placement is { } mp)
                    {
                        // The un-keyworded linked ref of a map marker is its fast-travel heading.
                        var heading = obj.LinkedReferences
                            .Where(l => l.KeywordOrReference.IsNull && !l.Reference.IsNull)
                            .Select(l => (FormKey?)l.Reference.FormKey)
                            .FirstOrDefault();
                        game.Markers[obj.FormKey] = new Marker(obj.FormKey, ws.FormKey, top.FormKey, markerName,
                            marker.Type, mp.Position, mp.Rotation, heading);
                    }
                }
            }

            // Exterior grid cells: their own persistent group is normally empty in shipped masters,
            // but a door that does sit there must still resolve.
            foreach (var block in ws.SubCells)
                foreach (var sub in block.Items)
                    foreach (var cell in sub.Items)
                    {
                        RememberCell(cell, interior: false, game);
                        if (cell.Grid?.Point is { } grid && !cell.Location.IsNull)
                            game.GridLocations[(ws.FormKey, grid.X, grid.Y)] = cell.Location.FormKey;
                        foreach (var obj in cell.Persistent.OfType<IPlacedObjectGetter>())
                            RememberDoor(obj, cell.FormKey, game);
                    }
        }
    }

    private static void RememberCell(ICellGetter cell, bool interior, GameData game)
    {
        game.Cells.TryGetValue(cell.FormKey, out var earlier);
        // An override (Update.esm, a DLC) replaces what it carries and inherits what it omits.
        game.Cells[cell.FormKey] = new CellInfo(
            cell.FormKey,
            FirstNonEmpty(cell.Name?.String, earlier?.Name),
            FirstNonEmpty(cell.EditorID, earlier?.EditorId),
            interior,
            cell.Location.IsNull ? earlier?.Location : cell.Location.FormKey);
    }

    private static void RememberDoor(IPlacedObjectGetter obj, FormKey cell, GameData game)
    {
        if (obj.TeleportDestination is not { } teleport || teleport.Door.IsNull) return;
        game.RefCell[obj.FormKey] = cell;
        game.Doors[obj.FormKey] = new Door(obj.FormKey, cell, teleport.Door.FormKey, teleport.Position, teleport.Rotation);
    }

    private static void CollectInteriors(ISkyrimModGetter mod, string pluginName, List<RawPlacement> raw)
    {
        foreach (var block in mod.Cells.Records)
            foreach (var sub in block.SubBlocks)
                foreach (var cell in sub.Cells)
                    foreach (var placed in cell.Persistent.Concat(cell.Temporary).OfType<IPlacedNpcGetter>())
                    {
                        if (!IsOwnNpc(placed, mod.ModKey)) continue;
                        var p = placed.Placement;
                        raw.Add(new RawPlacement(
                            cell.FormKey, cell.Name?.String, cell.EditorID, null,
                            p?.Position.X ?? 0, p?.Position.Y ?? 0, p?.Position.Z ?? 0, p?.Rotation.Z ?? 0,
                            pluginName, LocationKind.Interior,
                            cell.Location.IsNull ? null : cell.Location.FormKey));
                    }
    }

    private static void CollectExteriors(ISkyrimModGetter mod, string pluginName, List<RawPlacement> raw, GameData game)
    {
        foreach (var ws in mod.Worldspaces)
        {
            // The worldspace override often keeps its name; fall back to a readable EditorID.
            var wsName = FirstNonEmpty(ws.Name?.String, Humanize(ws.EditorID));

            // Persistent refs live in the worldspace's persistent (top) cell...
            if (ws.TopCell is { } top)
            {
                // Every plugin that carries a persistent cell names the same FormKey; the first
                // one seen is enough to place grid spots of a mod-added worldspace.
                game.PersistentCells.TryAdd(ws.FormKey, top.FormKey);
                AddFrom(top, ws.FormKey, wsName);
            }
            // ...but many follower mods place into an ordinary exterior subcell instead.
            foreach (var block in ws.SubCells)
                foreach (var sub in block.Items)
                    foreach (var cell in sub.Items)
                        AddFrom(cell, ws.FormKey, wsName);

            void AddFrom(ICellGetter cell, FormKey worldspace, string? worldspaceName)
            {
                foreach (var placed in cell.Persistent.Concat(cell.Temporary).OfType<IPlacedNpcGetter>())
                {
                    if (!IsOwnNpc(placed, mod.ModKey)) continue;
                    var p = placed.Placement;
                    var grid = cell.Grid?.Point is { } pt ? ((short)pt.X, (short)pt.Y) : ((short, short)?)null;
                    raw.Add(new RawPlacement(
                        cell.FormKey, cell.Name?.String, cell.EditorID, worldspace,
                        p?.Position.X ?? 0, p?.Position.Y ?? 0, p?.Position.Z ?? 0, p?.Rotation.Z ?? 0,
                        pluginName, LocationKind.Exterior,
                        cell.Location.IsNull ? null : cell.Location.FormKey,
                        worldspaceName, grid));
                }
            }
        }
    }

    /// <summary>True when the placed actor's base NPC is defined by this same plugin (a custom NPC).</summary>
    private static bool IsOwnNpc(IPlacedNpcGetter placed, ModKey modKey) =>
        !placed.Base.IsNull && placed.Base.FormKey.ModKey == modKey;

    // ------------------------------------------------------------------ aggregation

    private IReadOnlyList<SpawnLocation> Aggregate(
        List<RawPlacement> raw, GameData game, Func<string, string?>? cellNameLookup,
        IReadOnlyDictionary<string, string>? pluginSourceMods)
    {
        var result = new List<SpawnLocation>();
        var modCells = new HashSet<FormKey>();
        var arrivals = ArrivalPoints(game);

        foreach (var group in raw.GroupBy(r => r.Cell))
        {
            modCells.Add(group.Key);
            var first = group.First();
            var plugins = group.Select(g => g.Plugin).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Representative spot: the placement closest to the group's centre, so a single
            // outlier (someone hiding an NPC in a corner) never becomes the default.
            var cx = group.Average(g => g.X);
            var cy = group.Average(g => g.Y);
            var rep = group.OrderBy(g => (g.X - cx) * (g.X - cx) + (g.Y - cy) * (g.Y - cy)).First();

            var cellKey = first.Cell.ToString();
            var wsName = group.Select(g => g.WorldspaceName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            game.Cells.TryGetValue(first.Cell, out var baseCell);
            var locationKey = first.CellLocation ?? baseCell?.Location;
            var locationName = first.CellLocation is { } lk ? cellNameLookup?.Invoke(lk.ToString()) : null;

            var name = FirstNonEmpty(
                group.Select(g => g.CellName).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)),
                cellNameLookup?.Invoke(cellKey),
                baseCell?.Name,
                Humanize(first.CellEditorId),
                // Nameless exterior: identify it by its location/worldspace and map grid rather
                // than calling every outdoor cell "Wilderness".
                first.Kind == LocationKind.Exterior ? ExteriorName(locationName, wsName, first.Grid) : null,
                "Unnamed interior")!;

            // The id keeps the formula earlier versions used, so profiles saved against an older
            // library still find their place after a rescan.
            var idArea = FirstNonEmpty(locationName, wsName, ResolveArea(first, cellNameLookup));
            var (category, hostile) = Classify(locationKey, null, game);

            // A grid spot is written into the worldspace's persistent cell; that cell's owner is
            // then the master the follower needs.
            string? persistentCell = null;
            var requiredPlugin = first.Cell.ModKey.FileName.String;
            if (first.Kind == LocationKind.Exterior && first.Grid is not null && first.Worldspace is { } ws
                && game.PersistentCells.TryGetValue(ws, out var top))
            {
                persistentCell = top.ToString();
                requiredPlugin = top.ModKey.FileName.String;
            }

            result.Add(new SpawnLocation
            {
                Id = Slug(name, idArea, first.Cell),
                Name = name,
                Area = FirstNonEmpty(DeriveArea(locationKey, game), idArea),
                Kind = first.Kind,
                Category = category,
                Hostile = hostile,
                Source = LocationSource.ModPlacement,
                CellFormKey = cellKey,
                WorldspaceFormKey = first.Worldspace?.ToString(),
                CellEditorId = first.CellEditorId,
                X = rep.X, Y = rep.Y, Z = rep.Z, RotationZ = rep.RotZ,
                GridX = first.Grid?.X, GridY = first.Grid?.Y,
                PersistentCellFormKey = persistentCell,
                RequiredPlugin = requiredPlugin,
                ProvenByPlugins = plugins,
                ProvenByMods = plugins
                    .Select(p => pluginSourceMods is not null && pluginSourceMods.TryGetValue(p, out var m) ? m : null)
                    .Where(m => m is not null).Select(m => m!).Distinct().ToList(),
                Popularity = plugins.Count,
            });
        }

        var doorSpots = 0;
        var residentSpots = 0;
        foreach (var cell in game.Cells.Values.Where(c => c.Interior).OrderBy(c => c.Key.ID).ThenBy(c => c.Key.ModKey.FileName.String))
        {
            if (modCells.Contains(cell.Key)) continue;   // a mod's own placement is better evidence
            if (string.IsNullOrWhiteSpace(cell.Name) || IsJunkInterior(cell.EditorId, cell.Name)) continue;

            Spot? spot = arrivals.TryGetValue(cell.Key, out var arrival) ? arrival
                : game.Residents.TryGetValue(cell.Key, out var resident)
                    ? new Spot(resident.Position, resident.RotZ, LocationSource.ResidentNpc, false)
                    : null;
            if (spot is null) continue;
            if (spot.Source == LocationSource.DoorArrival) doorSpots++; else residentSpots++;

            var cellKey = cell.Key.ToString();
            var name = FirstNonEmpty(cellNameLookup?.Invoke(cellKey), cell.Name)!;
            var idArea = FirstNonEmpty(
                cell.Location is { } lk ? cellNameLookup?.Invoke(lk.ToString()) : null,
                cell.Location is { } lk2 && game.Locations.TryGetValue(lk2, out var own) ? own.Name : null);
            var (category, hostile) = Classify(cell.Location, null, game);

            result.Add(new SpawnLocation
            {
                Id = Slug(name, idArea, cell.Key),
                Name = name,
                Area = FirstNonEmpty(DeriveArea(cell.Location, game), idArea),
                Kind = LocationKind.Interior,
                Category = category,
                Hostile = hostile,
                Source = spot.Source,
                CellFormKey = cellKey,
                CellEditorId = cell.EditorId,
                X = spot.Position.X, Y = spot.Position.Y, Z = spot.Position.Z, RotationZ = spot.RotZ,
                RequiredPlugin = cell.Key.ModKey.FileName.String,
            });
        }

        var headings = 0;
        foreach (var marker in game.Markers.Values.OrderBy(m => m.Ref.ID).ThenBy(m => m.Ref.ModKey.FileName.String))
        {
            var (position, rotation) = (marker.Position, marker.Rotation);
            // Fast travel sets the player down at the marker's heading when it has one; that spot is
            // on the ground and faces into the place, so it is the better spawn point.
            if (marker.Heading is { } headingKey
                && game.PersistentRefs.TryGetValue(headingKey, out var heading)
                && heading.Base == XMarkerHeading
                && Distance(heading.Position, marker.Position) < 4096f)
            {
                (position, rotation) = (heading.Position, heading.Rotation);
                headings++;
            }

            game.MarkerLocations.TryGetValue(marker.Ref, out var markerLocation);
            FormKey? locationKey = markerLocation.IsNull ? null : markerLocation;
            // Not every marker is named by a location; the outdoor cell it stands in usually is.
            var grid = (marker.Worldspace, (int)MathF.Floor(marker.Position.X / CellSize), (int)MathF.Floor(marker.Position.Y / CellSize));
            if (locationKey is null && game.GridLocations.TryGetValue(grid, out var cellLocation)) locationKey = cellLocation;
            var (category, hostile) = Classify(locationKey, marker.Type, game);
            var area = FirstNonEmpty(DeriveArea(locationKey, game), game.WorldspaceNames.GetValueOrDefault(marker.Worldspace));

            result.Add(new SpawnLocation
            {
                Id = Slug(marker.Name, area, marker.Ref),
                Name = marker.Name,
                Area = area,
                Kind = LocationKind.Exterior,
                Category = category,
                Hostile = hostile,
                Source = LocationSource.MapMarker,
                CellFormKey = marker.PersistentCell.ToString(),
                WorldspaceFormKey = marker.Worldspace.ToString(),
                X = position.X, Y = position.Y, Z = position.Z, RotationZ = rotation.Z,
                RequiredPlugin = marker.PersistentCell.ModKey.FileName.String,
            });
        }

        var ordered = UniqueIds(result
            .OrderBy(l => CategoryRank(l.Category))
            .ThenByDescending(l => l.Popularity)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.CellFormKey, StringComparer.OrdinalIgnoreCase));

        log.Information(
            "Location library: {Count} places ({Interior} interior, {Exterior} exterior). Sources: {Mod} mod placements, "
            + "{Door} door arrivals, {Resident} resident spots, {Markers} map markers ({Headings} at their fast-travel heading). "
            + "Hostile: {Hostile}",
            ordered.Count, ordered.Count(l => l.Kind == LocationKind.Interior), ordered.Count(l => l.Kind == LocationKind.Exterior),
            modCells.Count, doorSpots, residentSpots, game.Markers.Count, headings, ordered.Count(l => l.Hostile));
        log.Information("Location categories: {Categories}", string.Join(", ", ordered
            .GroupBy(l => l.Category).OrderBy(g => CategoryRank(g.Key))
            .Select(g => $"{g.Key} {g.Count()}")));
        return ordered;
    }

    /// <summary>
    /// A door's XTEL holds where the traveller appears after using THAT door, next to the door it
    /// leads to — so the arrival point lies in the destination door's cell. Verified on
    /// Skyrim.esm: both Whiterun doors into WhiterunBanneredMare land 73 and 85 units from the
    /// inn's own entrance doors. Per interior, the arrival from an outdoor door (the main
    /// entrance) wins over one from another interior.
    /// </summary>
    private static Dictionary<FormKey, Spot> ArrivalPoints(GameData game)
    {
        var arrivals = new Dictionary<FormKey, Spot>();
        foreach (var door in game.Doors.Values.OrderBy(d => d.Ref.ID).ThenBy(d => d.Ref.ModKey.FileName.String))
        {
            if (!game.RefCell.TryGetValue(door.Destination, out var destinationCell)) continue;
            if (!game.Cells.TryGetValue(destinationCell, out var destination) || !destination.Interior) continue;
            var fromExterior = game.Cells.TryGetValue(door.Cell, out var source) && !source.Interior;
            if (arrivals.TryGetValue(destinationCell, out var known) && (known.FromExterior || !fromExterior)) continue;
            arrivals[destinationCell] = new Spot(door.Position, door.Rotation.Z, LocationSource.DoorArrival, fromExterior);
        }
        return arrivals;
    }

    /// <summary>Two different places can slug alike; a suffix keeps every id unique and stable.</summary>
    private static List<SpawnLocation> UniqueIds(IEnumerable<SpawnLocation> locations)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<SpawnLocation>();
        foreach (var location in locations)
        {
            var id = location.Id;
            for (var n = 2; !seen.Add(id); n++) id = $"{location.Id}-{n}";
            list.Add(id == location.Id ? location : location with { Id = id });
        }
        return list;
    }

    // ------------------------------------------------------------------ categories

    /// <summary>
    /// Keyword → category, most specific first: an inn is also a habitation, a player home is also
    /// a house, a bandit mine is also a dungeon. EditorIDs read from Skyrim.esm's KYWD records.
    /// </summary>
    private static readonly (string Keyword, LocationCategory Category)[] KeywordCategories =
    [
        ("LocTypePlayerHouse", LocationCategory.PlayerHome),
        ("LocTypeInn", LocationCategory.Inn),
        ("LocTypeStore", LocationCategory.Shop),
        ("LocTypeTemple", LocationCategory.Temple),
        ("LocTypeCastle", LocationCategory.Castle),
        ("LocTypeGuild", LocationCategory.Guild),
        ("LocTypeFarm", LocationCategory.Farm),
        ("LocTypeLumberMill", LocationCategory.Farm),
        ("LocTypeMine", LocationCategory.Mine),
        ("LocTypeOrcStronghold", LocationCategory.Town),
        ("LocTypeMilitaryFort", LocationCategory.Fort),
        ("LocTypeMilitaryCamp", LocationCategory.Camp),
        ("LocTypeBanditCamp", LocationCategory.Camp),
        ("LocTypeForswornCamp", LocationCategory.Camp),
        ("LocTypeGiantCamp", LocationCategory.Camp),
        ("LocTypeAnimalDen", LocationCategory.Cave),
        ("LocTypeFalmerHive", LocationCategory.Cave),
        ("LocTypeDraugrCrypt", LocationCategory.Ruin),
        ("LocTypeDragonPriestLair", LocationCategory.Ruin),
        ("LocTypeDwarvenAutomatons", LocationCategory.Ruin),
        ("LocTypeVampireLair", LocationCategory.Dungeon),
        ("LocTypeWarlockLair", LocationCategory.Dungeon),
        ("LocTypeWerewolfLair", LocationCategory.Dungeon),
        ("LocTypeHagravenNest", LocationCategory.Dungeon),
        ("LocTypeSprigganGrove", LocationCategory.Wilderness),
        ("LocTypeDragonLair", LocationCategory.Landmark),
        ("LocTypeShipwreck", LocationCategory.Landmark),
        ("LocTypeShip", LocationCategory.Landmark),
        ("LocTypeCemetery", LocationCategory.Landmark),
        ("LocTypeHouse", LocationCategory.House),
        ("LocTypeDwelling", LocationCategory.House),
        ("LocTypeStewardsDwelling", LocationCategory.House),
        ("LocTypeDungeon", LocationCategory.Dungeon),
        ("LocTypeCity", LocationCategory.City),
        ("LocTypeTown", LocationCategory.Town),
        ("LocTypeSettlement", LocationCategory.Town),
    ];

    /// <summary>Location keywords that mean something in there will attack a newcomer.</summary>
    private static readonly HashSet<string> HostileKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "LocTypeDungeon", "LocTypeClearable", "LocTypeBanditCamp", "LocTypeForswornCamp", "LocTypeGiantCamp",
        "LocTypeAnimalDen", "LocTypeFalmerHive", "LocTypeDraugrCrypt", "LocTypeDragonPriestLair",
        "LocTypeDragonLair", "LocTypeDwarvenAutomatons", "LocTypeVampireLair", "LocTypeWarlockLair",
        "LocTypeWerewolfLair", "LocTypeHagravenNest", "LocTypeSprigganGrove",
    };

    /// <summary>
    /// Category and hostility from the location's own keywords, then its parents (a room without
    /// tags of its own inherits from the house or city it belongs to), then the map-marker icon.
    /// </summary>
    private static (LocationCategory Category, bool Hostile) Classify(
        FormKey? location, MapMarker.MarkerType? markerType, GameData game)
    {
        LocationCategory? category = null;
        var hostile = false;
        var depth = 0;
        for (var key = location; key is { } k && depth < 4 && game.Locations.TryGetValue(k, out var record); depth++)
        {
            var keywords = record.Keywords
                .Select(kw => game.KeywordEditorIds.GetValueOrDefault(kw))
                .Where(e => e is not null)
                .Select(e => e!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A hold is a region, not a place: stop before it so every farm in a hold that once
            // held a bandit camp does not inherit anything from it.
            if (keywords.Contains("LocTypeHold")) break;
            hostile |= keywords.Overlaps(HostileKeywords);
            category ??= KeywordCategories.Where(kc => keywords.Contains(kc.Keyword))
                .Select(kc => (LocationCategory?)kc.Category).FirstOrDefault();
            key = record.Parent;
        }

        if (category is null && markerType is { } type)
        {
            category = MarkerCategory(type);
            // The icon only speaks for hostility when no location record exists at all: High
            // Hrothgar's location carries no hostile tag, its icon is the same as a bandit fort's.
            if (location is not { } known || !game.Locations.ContainsKey(known))
                hostile |= HostileMarker(type);
        }
        return (category ?? LocationCategory.Other, hostile);
    }

    /// <summary>The city, town or hold a place belongs to, from its parent LCTN chain.</summary>
    private static string? DeriveArea(FormKey? location, GameData game)
    {
        string? hold = null;
        var depth = 0;
        for (var key = location; key is { } k && depth < 8 && game.Locations.TryGetValue(k, out var record); depth++)
        {
            var keywords = record.Keywords
                .Select(kw => game.KeywordEditorIds.GetValueOrDefault(kw))
                .Where(e => e is not null)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // The place's own city name would only repeat it ("Whiterun (Whiterun)"); its hold may
            // be its own location when the outdoor cell belongs to the hold directly.
            if (depth > 0 && (keywords.Contains("LocTypeCity") || keywords.Contains("LocTypeTown") || keywords.Contains("LocTypeSettlement")))
                if (!string.IsNullOrWhiteSpace(record.Name)) return record.Name;
            if (keywords.Contains("LocTypeHold") && !string.IsNullOrWhiteSpace(record.Name)) hold ??= record.Name;
            key = record.Parent;
        }
        return hold;
    }

    private static LocationCategory MarkerCategory(MapMarker.MarkerType type) => type switch
    {
        MapMarker.MarkerType.City => LocationCategory.City,
        MapMarker.MarkerType.Town or MapMarker.MarkerType.Settlement or MapMarker.MarkerType.OrcStronghold
            or MapMarker.MarkerType.Docks or MapMarker.MarkerType.RavenRock or MapMarker.MarkerType.TelMithryn
            => LocationCategory.Town,
        MapMarker.MarkerType.Farm or MapMarker.MarkerType.WoodMill or MapMarker.MarkerType.WheatMill
            or MapMarker.MarkerType.Stable => LocationCategory.Farm,
        MapMarker.MarkerType.Shack => LocationCategory.House,
        MapMarker.MarkerType.Cave => LocationCategory.Cave,
        MapMarker.MarkerType.Camp or MapMarker.MarkerType.GiantCamp or MapMarker.MarkerType.ImperialCamp
            or MapMarker.MarkerType.StormcloakCamp => LocationCategory.Camp,
        MapMarker.MarkerType.Fort or MapMarker.MarkerType.ImperialTower => LocationCategory.Fort,
        MapMarker.MarkerType.Mine or MapMarker.MarkerType.Smelter => LocationCategory.Mine,
        MapMarker.MarkerType.NordicRuins or MapMarker.MarkerType.DwemerRuin or MapMarker.MarkerType.NordicTower
            or MapMarker.MarkerType.NordicDwelling or MapMarker.MarkerType.TempleOfMiraak
            or MapMarker.MarkerType.CastleKarstaag => LocationCategory.Ruin,
        MapMarker.MarkerType.Grove or MapMarker.MarkerType.Clearing or MapMarker.MarkerType.Pass
            or MapMarker.MarkerType.Rock => LocationCategory.Wilderness,
        MapMarker.MarkerType.RiftenCastle or MapMarker.MarkerType.WindhelmCastle or MapMarker.MarkerType.WhiterunCastle
            or MapMarker.MarkerType.SolitudeCastle or MapMarker.MarkerType.MarkarthCastle
            or MapMarker.MarkerType.WinterholdCastle or MapMarker.MarkerType.MorthalCastle
            or MapMarker.MarkerType.FalkreathCastle or MapMarker.MarkerType.DawnstarCastle => LocationCategory.Castle,
        MapMarker.MarkerType.RiftenCapitol or MapMarker.MarkerType.WindhelmCapitol or MapMarker.MarkerType.WhiterunCapitol
            or MapMarker.MarkerType.SolitudeCapitol or MapMarker.MarkerType.MarkarthCapitol
            or MapMarker.MarkerType.WinterholdCapitol or MapMarker.MarkerType.MorthalCapitol
            or MapMarker.MarkerType.FalkreathCapitol or MapMarker.MarkerType.DawnstarCapitol => LocationCategory.City,
        MapMarker.MarkerType.None => LocationCategory.Other,
        _ => LocationCategory.Landmark,
    };

    /// <summary>Marker icons that, without location data to say otherwise, mean enemies inside.</summary>
    private static bool HostileMarker(MapMarker.MarkerType type) => type is
        MapMarker.MarkerType.Cave or MapMarker.MarkerType.Camp or MapMarker.MarkerType.Fort
        or MapMarker.MarkerType.NordicRuins or MapMarker.MarkerType.DwemerRuin or MapMarker.MarkerType.DragonLair
        or MapMarker.MarkerType.GiantCamp or MapMarker.MarkerType.NordicTower or MapMarker.MarkerType.NordicDwelling
        or MapMarker.MarkerType.TempleOfMiraak or MapMarker.MarkerType.CastleKarstaag;

    /// <summary>Lower ranks list first: the places people actually want a follower to wait in.</summary>
    public static int CategoryRank(LocationCategory category) => category switch
    {
        LocationCategory.Inn => 0,
        LocationCategory.City => 1,
        LocationCategory.Town => 2,
        LocationCategory.Farm => 3,
        LocationCategory.House => 4,
        LocationCategory.PlayerHome => 5,
        LocationCategory.Shop => 6,
        LocationCategory.Temple => 7,
        LocationCategory.Castle => 8,
        LocationCategory.Guild => 9,
        LocationCategory.Landmark => 10,
        LocationCategory.Wilderness => 11,
        LocationCategory.Camp => 12,
        LocationCategory.Fort => 13,
        LocationCategory.Mine => 14,
        LocationCategory.Cave => 15,
        LocationCategory.Ruin => 16,
        LocationCategory.Dungeon => 17,
        _ => 18,
    };

    // ------------------------------------------------------------------ naming helpers

    private static string? ResolveArea(RawPlacement p, Func<string, string?>? lookup)
    {
        if (p.CellLocation is { } loc && lookup?.Invoke(loc.ToString()) is { Length: > 0 } locName)
            return locName;
        if (p.Worldspace is { } ws && lookup?.Invoke(ws.ToString()) is { Length: > 0 } wsName)
            return wsName;
        return null;
    }

    /// <summary>Readable identity for an outdoor cell that carries no name of its own.</summary>
    private static string ExteriorName(string? locationName, string? worldspaceName, (short X, short Y)? grid)
    {
        var place = FirstNonEmpty(locationName, worldspaceName) ?? "Wilderness";
        // The persistent cell of a worldspace has no grid square; everything else does.
        return grid is { } g ? $"{place} — outdoors ({g.X}, {g.Y})" : $"{place} — outdoors";
    }

    /// <summary>
    /// Test, QA and storage cells carry names too; they are reachable only through the console.
    /// The list was checked against what the five masters actually contain ("Quick Test Cell",
    /// Update.esm's "Creation Club Cell" placeholders, merchant "Holding Cell"s).
    /// </summary>
    private static bool IsJunkInterior(string? editorId, string? name) =>
        string.IsNullOrWhiteSpace(editorId)
        || editorId.StartsWith("aaa", StringComparison.OrdinalIgnoreCase)
        || editorId.StartsWith("zz", StringComparison.OrdinalIgnoreCase)
        || editorId.Contains("Test", StringComparison.Ordinal)
        || editorId.Contains("Placeholder", StringComparison.OrdinalIgnoreCase)
        || editorId.StartsWith("QA", StringComparison.Ordinal)
        || (name?.Contains("Holding Cell", StringComparison.OrdinalIgnoreCase) ?? false)
        || (name?.Contains("Test Cell", StringComparison.OrdinalIgnoreCase) ?? false)
        || editorId.StartsWith("Dummy", StringComparison.OrdinalIgnoreCase)
        || editorId.Contains("Warehouse", StringComparison.OrdinalIgnoreCase)
        || editorId.Contains("HoldingCell", StringComparison.OrdinalIgnoreCase);

    private static float Distance(P3Float a, P3Float b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>"RoriksteadFrostfruitInn" → "Rorikstead Frostfruit Inn" (last-resort naming).</summary>
    private static string? Humanize(string? editorId)
    {
        if (string.IsNullOrWhiteSpace(editorId)) return null;
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < editorId.Length; i++)
        {
            if (i > 0 && char.IsUpper(editorId[i]) && !char.IsUpper(editorId[i - 1])) sb.Append(' ');
            sb.Append(editorId[i]);
        }
        return sb.ToString();
    }

    private static string Slug(string name, string? area, FormKey record)
    {
        // Skip the area prefix when it just repeats the place name ("The Bannered Mare" in the
        // location "The Bannered Mare") so ids stay readable.
        var redundant = string.IsNullOrWhiteSpace(area)
            || name.Contains(area, StringComparison.OrdinalIgnoreCase)
            || area.Contains(name, StringComparison.OrdinalIgnoreCase);
        var basis = redundant ? name : $"{area}-{name}";
        var chars = basis.ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var slug = new string(chars);
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        slug = slug.Trim('-');
        if (slug.Length == 0) slug = "location";
        // The record id keeps ids unique when two places share a name (e.g. several "Bandit Camp").
        return $"{slug}-{record.ID:x6}";
    }

    /// <summary>The five masters whose places are harvested directly.</summary>
    private static bool IsHarvestedMaster(string plugin) =>
        PluginLists.ImplicitBaseMasters.Contains(plugin, StringComparer.OrdinalIgnoreCase);

    /// <summary>Plugins that never count as mod evidence (they place thousands of vanilla NPCs).</summary>
    private static bool IsBaseGame(string plugin) =>
        IsHarvestedMaster(plugin)
        || plugin.StartsWith("cc", StringComparison.OrdinalIgnoreCase)
        || plugin.Equals("_ResourcePack.esl", StringComparison.OrdinalIgnoreCase);
}
