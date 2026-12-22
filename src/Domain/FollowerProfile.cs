namespace FollowerForge.Domain;

/// <summary>Asset/dependency strategy for a generated follower.</summary>
public enum OutputStrategy
{
    /// <summary>Reference installed records/files; add source plugins as masters; copy nothing shared.</summary>
    PackLocalReference = 0,
    /// <summary>Depend on a generated shared hub plugin + asset package.</summary>
    SharedHub = 1,
    /// <summary>Copy assets after explicit user permission declaration.</summary>
    PortableStandalone = 2,
}

/// <summary>How the follower's level scales.</summary>
public sealed record LevelScaling
{
    /// <summary>True = level scales with the player (PC Level Mult).</summary>
    public bool ScaleWithPlayer { get; init; } = true;
    /// <summary>Multiplier ×1000 as stored by the game (1.0 = match player). Used when scaling.</summary>
    public double PlayerLevelMult { get; init; } = 1.0;
    public short MinLevel { get; init; } = 10;
    /// <summary>0 = no cap.</summary>
    public short MaxLevel { get; init; } = 0;
    /// <summary>Fixed level when not scaling with the player.</summary>
    public short FixedLevel { get; init; } = 20;
}

/// <summary>AI stats (vanilla value ranges).</summary>
public sealed record AiValues
{
    /// <summary>0 unaggressive .. 3 frenzied.</summary>
    public byte Aggression { get; init; } = 0;
    /// <summary>0 cowardly .. 4 foolhardy.</summary>
    public byte Confidence { get; init; } = 3;
    /// <summary>0 helps nobody .. 2 helps friends and allies.</summary>
    public byte Assistance { get; init; } = 2;
    /// <summary>0 any crime .. 3 no crime.</summary>
    public byte Morality { get; init; } = 0;
    /// <summary>0..100.</summary>
    public byte Energy { get; init; } = 50;
}

/// <summary>A reference to one record in the modpack. Count is defaulted so older profile JSON still loads.</summary>
/// <param name="FormKey">"123ABC:Plugin.esp", or "edid:EditorID" / "edid:EditorID@Plugin.esp".</param>
/// <param name="Count">Stack size for inventory items and ammo; every other list ignores it.</param>
public sealed record RecordRef(string FormKey, int Count = 1)
{
    public override string ToString() => Count > 1 ? $"{FormKey} x{Count}" : FormKey;
}

/// <summary>Where the follower is placed in the world.</summary>
public sealed record PlacementSpec
{
    /// <summary>
    /// Preferred: an id from the spawn-location library ("whiterun-the-bannered-mare-016069").
    /// The user picks a place by name and the proven coordinates come with it.
    /// </summary>
    public string? LocationId { get; init; }

    /// <summary>FormKey of the CELL (interior) or worldspace persistent cell to place the ACHR in.</summary>
    public RecordRef? Cell { get; init; }
    /// <summary>
    /// Exterior only: FormKey of the WORLDSPACE that owns <see cref="Cell"/> (the worldspace
    /// top/persistent cell). Required for manual exterior placement outside WhiterunWorld.
    /// Interiors leave this null.
    /// </summary>
    public RecordRef? Worldspace { get; init; }
    /// <summary>Position in game units inside the cell or worldspace; read it from a record or `fforge locations`.</summary>
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    public float AngleZDeg { get; init; }

    /// <summary>
    /// Extra location ids. With any of these she starts at one of the listed places at random
    /// rather than always the same one — the Enemy-to-Ally idea, using our own script. Up to
    /// four are used.
    /// </summary>
    public IReadOnlyList<string> AlternateLocationIds { get; init; } = [];
}

/// <summary>How the follower's appearance is produced.</summary>
public sealed record AppearanceSpec
{
    /// <summary>Name of a CharGen export (preferred pipeline). Null = plain record-defined appearance.</summary>
    public string? CharGenExportName { get; init; }
    /// <summary>Explicit CharGen NIF path override (else resolved by export name).</summary>
    public string? CharGenNifPath { get; init; }
    /// <summary>Explicit face-tint DDS path override.</summary>
    public string? CharGenTintPath { get; init; }
    /// <summary>RaceMenu preset (.jslot) her tints, head parts and hair colour are read from.</summary>
    public string? JslotPath { get; init; }
    /// <summary>Head part FormKeys used when building without CharGen (vanilla-style face).</summary>
    public IReadOnlyList<RecordRef> HeadParts { get; init; } = [];

    /// <summary>
    /// RaceMenu's head-part slot for each entry in <see cref="HeadParts"/>, same order, or -1
    /// where the preset did not say. Skyrim applies one part per slot: a preset that names two
    /// hairs loses the second, and one that names none builds a bald follower while every screen
    /// reports success. Without the slot the build cannot tell a hair from a brow, so it cannot
    /// warn about either.
    /// </summary>
    public IReadOnlyList<int> HeadPartTypes { get; init; } = [];

    /// <summary>
    /// Shaped sliders in the preset's "bodyMorphs" block, counted during the same read as the
    /// rest of the appearance. Kept here rather than re-parsed by a second pass over the file.
    /// </summary>
    public int BodyMorphCount { get; init; }
    /// <summary>Body weight 0..100.</summary>
    public float Weight { get; init; } = 50f;
    /// <summary>RaceMenu's 19 NAM9 face-morph values. FLT_MAX means unused.</summary>
    public IReadOnlyList<float> FaceMorphs { get; init; } = [];
    /// <summary>RaceMenu's four NAMA face preset indices. uint.MaxValue means unused.</summary>
    public IReadOnlyList<uint> FacePresets { get; init; } = [];
    /// <summary>
    /// RaceMenu tint-layer metadata paired with the exported FaceTint DDS. The index is the
    /// RaceMenu tint slot (the entry's position in the race's tint-mask list, where 0 is always
    /// the skin tone); the build turns it into the mask's own TINP index for the NPC record.
    /// </summary>
    public IReadOnlyList<TintLayerSpec> TintLayers { get; init; } = [];
    /// <summary>
    /// Texture paths of the preset's face texture set, each with the slot it came from (0 diffuse,
    /// 1 normal, …). RaceMenu predates actor.headTexture or omits it for some presets; these paths
    /// then still name the complexion TextureSet to pin on the NPC record (FTST).
    /// </summary>
    public IReadOnlyList<FaceTextureRef> FaceTextures { get; init; } = [];
    /// <summary>RaceMenu hair colour as packed ARGB.</summary>
    public uint? HairColorArgb { get; init; }
    /// <summary>RGBA text like "D0A575FF" — face tint average for the NPC record (QNAM).</summary>
    public string? SkinToneRgba { get; init; }
    /// <summary>
    /// TXST the preset's face was built on (NPC record FTST). Left null the follower inherits her
    /// race's default complexion, which does not have to match the exported head — the usual
    /// cause of a skin-tone seam at the neck.
    /// </summary>
    public RecordRef? HeadTextureSet { get; init; }

    /// <summary>
    /// Head-part entries the preset referenced that could not be turned into a FormKey (no
    /// readable formIdentifier and no mods entry covering the raw formId's index). Such a part
    /// is silently absent from the built NPC — a dropped hair entry means a bald follower with
    /// every screen reporting success. Surfaced as a warning rather than dropped in silence.
    /// </summary>
    public int UnresolvedHeadParts { get; init; }

    /// <summary>
    /// Non-zero RaceMenu slider values in the preset (CME_/EFM_/SPG_). These move the head's
    /// nodes on a live actor and are not vertex data, so they reach a follower only in so far as
    /// they were baked into the exported head mesh.
    /// </summary>
    public int SliderCount { get; init; }

    /// <summary>
    /// Vertices the preset sculpts by hand. Sculpt is real geometry and always survives into an
    /// exported head; a preset with none carries its whole shape in sliders.
    /// </summary>
    public int SculptedVertices { get; init; }
}

/// <summary>One RaceMenu tint layer stored on the NPC record; Index is the RaceMenu tint slot.</summary>
public sealed record TintLayerSpec(ushort Index, uint ArgbColor);

/// <summary>One face texture path from a RaceMenu preset's faceTextures block.</summary>
public sealed record FaceTextureRef(int Index, string Path);

/// <summary>Combat style choice: reference an existing CSTY or clone it into the output plugin.</summary>
public sealed record CombatStyleChoice
{
    public required RecordRef Style { get; init; }
    /// <summary>True = copy the CSTY into the follower plugin (user may tweak); false = reference it.</summary>
    public bool CloneIntoPlugin { get; init; }
}

/// <summary>
/// The complete, serializable input of the deterministic follower compiler.
/// Same profile + same modpack ⇒ byte-identical output.
/// </summary>
public sealed record FollowerProfile
{
    /// <summary>The name the player sees.</summary>
    public required string Name { get; init; }
    /// <summary>Output plugin file name, e.g. "FF_Natalie.esp".</summary>
    public required string PluginName { get; init; }
    /// <summary>EditorID prefix; default derived from Name.</summary>
    public string? EditorIdPrefix { get; init; }
    public required RecordRef Race { get; init; }
    public bool Female { get; init; } = true;
    public required RecordRef VoiceType { get; init; }
    public required RecordRef Class { get; init; }
    public CombatStyleChoice? CombatStyle { get; init; }
    /// <summary>
    /// Optional legacy OTFT compatibility reference. The wizard's primary workflow uses actual
    /// ARMO records in <see cref="InventoryItems"/> so the follower owns and can trade her gear.
    /// </summary>
    public RecordRef? Outfit { get; init; }

    /// <summary>
    /// Her body: a skin ARMO assigned to the NPC (WornArmor). Leave null and she uses her race's
    /// default skin — i.e. whatever body replacer the player has installed, which is usually
    /// what you want. Set it only to pin her to a specific body/skin record.
    /// </summary>
    public RecordRef? SkinArmor { get; init; }
    /// <summary>
    /// Selected ARMO records that should be equipped when the follower first loads. The compiler
    /// turns these actual equipment choices into a private engine OTFT and also keeps them in
    /// inventory, so the user never has to pick a pre-authored outfit.
    /// </summary>
    public IReadOnlyList<RecordRef> EquippedArmor { get; init; } = [];
    public IReadOnlyList<RecordRef> InventoryItems { get; init; } = [];
    /// <summary>
    /// Arrows and bolts, carried in inventory with their stack count. Deliberately NOT added to
    /// her outfit: checked against Faendal, the game's own archer follower, who carries Steel
    /// Arrow (01397F) in Items with a clothes-only outfit. No vanilla outfit references ammo.
    /// </summary>
    public IReadOnlyList<RecordRef> Ammo { get; init; } = [];
    public IReadOnlyList<RecordRef> Spells { get; init; } = [];
    public IReadOnlyList<RecordRef> Perks { get; init; } = [];
    public AiValues Ai { get; init; } = new();
    public LevelScaling Level { get; init; } = new();
    /// <summary>
    /// Automatic by default. Custom mode writes every Skyrim skill plus Health, Magicka, and
    /// Stamina into the NPC's DNAM block and disables the AutoCalcStats flag.
    /// </summary>
    public FollowerStats Stats { get; init; } = new();
    /// <summary>
    /// Makes her a vampire: her race is swapped for its vampire form and she gains the Vampire
    /// and ActorTypeUndead keywords. Needs no script — that is all a vanilla vampire NPC has.
    /// The build fails rather than quietly producing a mortal if her race has no vampire form.
    /// </summary>
    public bool IsVampire { get; init; }
    /// <summary>Only the player can kill her.</summary>
    public bool Protected { get; init; } = true;
    /// <summary>Nobody can kill her.</summary>
    public bool Essential { get; init; }
    public bool Marriageable { get; init; }
    public required PlacementSpec Placement { get; init; }
    public AppearanceSpec Appearance { get; init; } = new();
    public OutputStrategy Strategy { get; init; } = OutputStrategy.PackLocalReference;
    /// <summary>Hub plugin name this follower depends on (SharedHub strategy).</summary>
    public string? HubPluginName { get; init; }

    /// <summary>How her appearance assets are handled — see <see cref="HubMode"/>.</summary>
    public HubMode Hub { get; init; } = HubMode.ReferenceInstalled;

    /// <summary>Folder prefix for your own asset hub, e.g. "MyHub" → textures\MyHub\…</summary>
    public string? OwnHubPrefix { get; init; }
    /// <summary>Explicit user permission statement required before any asset copying.</summary>
    public string? RedistributionPermission { get; init; }
    /// <summary>Optional explicit follower-framework integration (none by default).</summary>
    public string? FrameworkIntegration { get; init; }
    /// <summary>Optional custom spoken lines. Empty means she uses only her voice type's stock dialogue.</summary>
    public DialogueSpec Dialogue { get; init; } = new();
    /// <summary>Her idle routine and how she regards the player.</summary>
    public BehaviorSpec Behavior { get; init; } = new();
    /// <summary>Optional, experimental: she grows in confidence and skill as she fights beside you.</summary>
    public EvolutionSpec Evolution { get; init; } = new();
    /// <summary>Optional, experimental: she changes form in combat.</summary>
    public TransformSpec Transformation { get; init; } = new();
    /// <summary>Optional: meet her as an enemy, beat her, then summon her as an ally.</summary>
    public EnemyToAllySpec EnemyToAlly { get; init; } = new();
    /// <summary>Optional: her story and personality; adds her journal when she has a backstory.</summary>
    public CharacterSpec Character { get; init; } = new();
    /// <summary>Optional: remarks on places, travel, rest, fights and the time of day.</summary>
    public CommentarySpec Commentary { get; init; } = new();
    /// <summary>Optional: an affinity that grows as you travel together and unlocks lines.</summary>
    public AffinitySpec Affinity { get; init; } = new();
    /// <summary>
    /// Optional fixed timestamp for reproducible non-ESP metadata. Zero uses the actual build
    /// time so a newly generated follower does not appear to contain years-old files.
    /// </summary>
    public long BuildTimestampUnix { get; init; }
}
