using System.Text.Json.Serialization;

namespace FollowerForge.Domain;

public enum LocationKind { Interior, Exterior }

/// <summary>
/// What kind of place a spawn point is, read from the game's own location keywords
/// (LocTypeInn, LocTypeFarm ...) with the map-marker icon as a second opinion.
/// Serialized by name, so adding a value never shifts the meaning of a stored library.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LocationCategory>))]
public enum LocationCategory
{
    Other,
    Inn,
    City,
    Town,
    Farm,
    House,
    PlayerHome,
    Shop,
    Temple,
    Castle,
    Guild,
    Camp,
    Fort,
    Dungeon,
    Cave,
    Mine,
    Ruin,
    Landmark,
    Wilderness,
}

/// <summary>Where a library entry's coordinates came from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LocationSource>))]
public enum LocationSource
{
    /// <summary>A mod places its own NPC here: the strongest evidence that the spot works.</summary>
    ModPlacement,
    /// <summary>The point a traveller arrives at when entering the cell through its door.</summary>
    DoorArrival,
    /// <summary>A named map marker (the fast-travel spot) in an outdoor worldspace.</summary>
    MapMarker,
    /// <summary>Where one of the base game's own residents stands in that cell.</summary>
    ResidentNpc,
}

/// <summary>
/// A follower spawn point. Mod-placed NPCs prove a spot works; the base game adds its named
/// interiors (entered through their doors) and its named map markers.
/// The point of the library: the user picks a place by name ("The Bannered Mare") instead of
/// typing coordinates.
/// </summary>
public sealed record SpawnLocation
{
    /// <summary>Stable slug, e.g. "whiterun-the-bannered-mare". Used by profiles.</summary>
    public required string Id { get; init; }
    /// <summary>Friendly place name, e.g. "The Bannered Mare".</summary>
    public required string Name { get; init; }
    /// <summary>Broader area for grouping/search, e.g. "Whiterun" or "Skyrim".</summary>
    public string? Area { get; init; }
    public required LocationKind Kind { get; init; }

    /// <summary>Kind of place; Other when nothing in the game data says.</summary>
    public LocationCategory Category { get; init; } = LocationCategory.Other;
    /// <summary>
    /// A dungeon, lair or hostile camp. Kept in the library, hidden by default so nobody drops
    /// a follower into a bandit camp by accident.
    /// </summary>
    public bool Hostile { get; init; }
    public LocationSource Source { get; init; } = LocationSource.ModPlacement;

    /// <summary>Cell the spot is in ("123ABC:Skyrim.esm").</summary>
    public required string CellFormKey { get; init; }
    /// <summary>Worldspace for exterior placements.</summary>
    public string? WorldspaceFormKey { get; init; }
    public string? CellEditorId { get; init; }

    /// <summary>
    /// Exterior grid square, when the spot is an ordinary outdoor cell. Null means the spot is
    /// in the worldspace's persistent cell already.
    /// </summary>
    public int? GridX { get; init; }
    public int? GridY { get; init; }

    /// <summary>
    /// The worldspace's persistent cell, for a spot in an outdoor grid cell. The follower is
    /// written there as a persistent reference at world coordinates — the engine's own way of
    /// storing persistent refs anywhere in a worldspace — never into the temporary grid cell.
    /// </summary>
    public string? PersistentCellFormKey { get; init; }

    /// <summary>
    /// True when FollowerForge can place a follower here: any interior, a spot already in a
    /// persistent cell, or a grid spot whose worldspace persistent cell is known.
    /// </summary>
    public bool Placeable => Kind == LocationKind.Interior || GridX is null || PersistentCellFormKey is not null;

    /// <summary>The cell the follower's reference is actually written into.</summary>
    [JsonIgnore]
    public string PlacementCellFormKey =>
        GridX is not null && PersistentCellFormKey is { Length: > 0 } persistent
            ? persistent
            : CellFormKey;

    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    /// <summary>Z rotation in radians, as stored by the engine.</summary>
    public float RotationZ { get; init; }

    /// <summary>
    /// Plugin that owns the cell the reference is written into — the only master a follower
    /// needs to spawn here. Usually Skyrim.esm, so most entries add no new dependency.
    /// </summary>
    public required string RequiredPlugin { get; init; }

    /// <summary>Plugins observed placing their own NPC at this spot (the evidence).</summary>
    public IReadOnlyList<string> ProvenByPlugins { get; init; } = [];
    /// <summary>Vortex staging mods behind those plugins, when known.</summary>
    public IReadOnlyList<string> ProvenByMods { get; init; } = [];
    /// <summary>How many distinct mods place an NPC here — a decent proxy for "good spot".</summary>
    public int Popularity { get; init; }

    public string Display => Area is { Length: > 0 } a && !Name.Contains(a, StringComparison.OrdinalIgnoreCase)
        ? $"{Name} ({a})"
        : Name;
}

/// <summary>The serialized library plus provenance about how it was produced.</summary>
public sealed record LocationLibrary
{
    /// <summary>
    /// Bumped whenever the scanner learns something an older library cannot carry. A stored
    /// library older than this is ignored and rescanned. Libraries written before the field
    /// existed read as 0.
    /// 2: base-game interiors and map markers, categories, hostile flag, outdoor grid spots.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; init; }
    public required string GeneratedAtUtc { get; init; }
    public required int ScannedPlugins { get; init; }
    public required IReadOnlyList<SpawnLocation> Locations { get; init; }
}
