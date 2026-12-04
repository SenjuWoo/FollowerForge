namespace FollowerForge.Domain;

/// <summary>
/// When a line is spoken. These map onto real Skyrim dialogue subtypes, verified against a
/// shipped follower mod rather than assumed.
/// </summary>
public enum DialogueTrigger
{
    /// <summary>Spoken when the player talks to her (subtype HELO).</summary>
    Hello = 0,
    /// <summary>Spoken as the conversation closes (subtype GBYE).</summary>
    Goodbye = 1,
    /// <summary>Ambient chatter to herself while following (subtype IDLE).</summary>
    Idle = 2,
    /// <summary>A topic the player picks from the menu; needs <see cref="DialogueLine.Prompt"/>.</summary>
    PlayerTopic = 3,

    // The combat set, taken from what shipped follower mods actually use. Karla Raven carries
    // exactly these, which is better evidence than the vanilla records: Mutagen's Subtype enum
    // and the engine's four-character code do NOT line up for the rarer values, so each of these
    // pairs was read off a working mod rather than inferred.
    /// <summary>Entering a fight (NOTC).</summary>
    EnteringCombat = 4,
    /// <summary>The fight is over (COTN).</summary>
    LeavingCombat = 5,
    /// <summary>Taunting an enemy (TAUT).</summary>
    Taunt = 6,
    /// <summary>Swinging at something (ATCK).</summary>
    Attack = 7,
    /// <summary>A power attack (POAT).</summary>
    PowerAttack = 8,
    /// <summary>Blocking a blow (BLOC).</summary>
    Block = 9,
    /// <summary>Being hurt (HIT_).</summary>
    Hurt = 10,
    /// <summary>Going down (BLED).</summary>
    Bleedout = 11,
    /// <summary>Dying (DETH).</summary>
    Death = 12,

    // Appended in 4.0.0; the numbers above are stored in user profiles and must never move.
    // Every four-character code below exists in Skyrim.esm with INFOs open to the stock
    // follower voices, and every enum/code pair was confirmed on CK-authored plugins (Skyrim.esm
    // and the DLC masters carry stale subtype numbers). docs/DIALOGUE-SUBTYPES.md is the record.
    /// <summary>Running from a fight she is losing (FLEE).</summary>
    Flee = 13,
    /// <summary>A shield or weapon bash (BASH).</summary>
    Bash = 14,
    /// <summary>She heard or glimpsed something and starts looking (NOTA).</summary>
    NormalToAlert = 15,
    /// <summary>Still searching, nothing found yet (ALIL).</summary>
    AlertIdle = 16,
    /// <summary>The search found someone and the fight is on (ALTC).</summary>
    AlertToCombat = 17,
    /// <summary>She gives up the search: "must have been nothing" (ALTN).</summary>
    AlertToNormal = 18,
    /// <summary>Hunting an enemy she lost track of (LOIL).</summary>
    LostIdle = 19,
    /// <summary>Mid-fight, the enemy slipped out of sight (COLO).</summary>
    CombatToLost = 20,
    /// <summary>The lost enemy is found again (LOTC).</summary>
    LostToCombat = 21,
    /// <summary>She stops hunting the enemy she lost (LOTN).</summary>
    LostToNormal = 22,
    /// <summary>She sees an ally die (DFDA).</summary>
    DetectFriendDie = 23,
    /// <summary>Watching a fight she is not part of (OBCO).</summary>
    ObserveCombat = 24,
    /// <summary>She comes across a body (NOTI).</summary>
    NoticeCorpse = 25,
    /// <summary>Reacting to the player using a shout (PCSH).</summary>
    PlayerShout = 26,
    /// <summary>The player aims a bow at her (PIRN).</summary>
    PlayerInIronSights = 27,
}

/// <summary>
/// When a line applies, beyond the trigger itself. This is how a follower comments on caves,
/// inns or cities: the condition goes on the INFO, so one quest can hold every context.
///
/// Every field is optional and they are AND-combined: a line with a place, a time and a weather
/// plays only when all three hold. Unset fields add nothing, so an empty context is no condition.
///
/// LocationHasKeyword and GetCurrentTime are proven by Laci Living Doll, which gates her dungeon,
/// inn, home and night dialogue on exactly those. The other functions, and the run-on target of
/// each, mirror how Skyrim.esm's own INFOs use them (counts in docs/CHARACTER-AUTHORING.md).
/// </summary>
public sealed record LineContext
{
    /// <summary>
    /// A LocType keyword the current location must carry: LocTypeDungeon, LocTypeInn,
    /// LocTypeCity, LocTypeAnimalDen and so on. Null means anywhere.
    /// </summary>
    public RecordRef? LocationKeyword { get; init; }

    /// <summary>One specific place (an LCTN record) she must be in: GetInCurrentLoc.</summary>
    public RecordRef? Location { get; init; }

    /// <summary>True: only indoors. False: only outdoors. Null: either (IsInInterior).</summary>
    public bool? Interior { get; init; }

    /// <summary>Weather at her position: rain, snow, or clear (neither raining nor snowing).</summary>
    public WeatherKind Weather { get; init; } = WeatherKind.Any;

    /// <summary>Restricts the line to a part of the day (GetCurrentTime).</summary>
    public TimeOfDay Time { get; init; } = TimeOfDay.Any;

    /// <summary>True: only while the player sneaks. False: only while not sneaking.</summary>
    public bool? PlayerSneaking { get; init; }

    /// <summary>True: only while the player has a weapon or spell out. False: only sheathed.</summary>
    public bool? PlayerWeaponDrawn { get; init; }

    /// <summary>1-100: only when the player's health is below this percentage of its maximum.</summary>
    public int? PlayerHealthBelowPercent { get; init; }

    /// <summary>1-100: only when her own health is below this percentage of its maximum.</summary>
    public int? FollowerHealthBelowPercent { get; init; }

    /// <summary>True: only while she is fighting. False: only while she is not.</summary>
    public bool? InCombat { get; init; }

    /// <summary>
    /// Affinity is her rank in a private per-follower faction (see <see cref="AffinitySpec"/>).
    /// The line plays only when her affinity is at least this.
    /// </summary>
    public int? MinAffinity { get; init; }

    /// <summary>The line plays only when her affinity is at most this.</summary>
    public int? MaxAffinity { get; init; }

    /// <summary>A quest (QUST) the player has completed: GetQuestCompleted.</summary>
    public RecordRef? QuestCompleted { get; init; }

    /// <summary>A quest stage the player has reached: GetStageDone.</summary>
    public QuestStageRef? QuestStageDone { get; init; }

    /// <summary>The player's race (RACE): GetPCIsRace.</summary>
    public RecordRef? PlayerRace { get; init; }

    /// <summary>True: only to a female player. False: only to a male player (GetPCIsSex).</summary>
    public bool? PlayerIsFemale { get; init; }

    /// <summary>
    /// How she must regard the player at least, by the game's relationship rank
    /// (GetRelationshipRank toward the player). Ally means Ally or Lover.
    /// </summary>
    public RelationshipRank? RelationshipRankAtLeast { get; init; }

    /// <summary>True: only while she is your follower. False: only while she is not.</summary>
    public bool? IsFollowing { get; init; }

    /// <summary>1-99: the line is a candidate only this percentage of the time (GetRandomPercent).</summary>
    public int? ChancePercent { get; init; }

    /// <summary>She says this line once per playthrough, never again (the INFO's Say Once flag).</summary>
    public bool OncePerGame { get; init; }

    /// <summary>Game hours before she may say this same line again (the INFO's reset hours).</summary>
    public float? CooldownHours { get; init; }

    /// <summary>
    /// True when the context adds no condition and no per-line flag at all. Left serialized as
    /// it always was (read-only, so ignored on load) to keep written profile JSON unchanged.
    /// </summary>
    public bool IsEmpty => !HasConditions && !OncePerGame && CooldownHours is null;

    /// <summary>True when at least one CTDA condition will be written for this context.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasConditions =>
        LocationKeyword is not null || Location is not null || Interior is not null
        || Weather != WeatherKind.Any || Time != TimeOfDay.Any
        || PlayerSneaking is not null || PlayerWeaponDrawn is not null
        || PlayerHealthBelowPercent is not null || FollowerHealthBelowPercent is not null
        || InCombat is not null || UsesAffinity
        || QuestCompleted is not null || QuestStageDone is not null
        || PlayerRace is not null || PlayerIsFemale is not null
        || RelationshipRankAtLeast is not null || IsFollowing is not null
        || ChancePercent is not null;

    /// <summary>True when the line reads her affinity, which needs the affinity faction.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesAffinity => MinAffinity is not null || MaxAffinity is not null;
}

/// <summary>
/// Part of the day. Day is 06:00-20:00 and Night 20:00-06:00 (unchanged since 3.x); Dawn is
/// 05:00-08:00 and Dusk 18:00-21:00, so they overlap Day and Night on purpose.
/// </summary>
public enum TimeOfDay { Any = 0, Day = 1, Night = 2, Dawn = 3, Dusk = 4 }

/// <summary>Weather at her position. Clear means neither raining nor snowing.</summary>
public enum WeatherKind { Any = 0, Clear = 1, Rain = 2, Snow = 3 }

/// <summary>A quest and one of its stages, for "she remarks on what you have done".</summary>
public sealed record QuestStageRef
{
    public required RecordRef Quest { get; init; }
    public int Stage { get; init; }
}

/// <summary>
/// One voiced sentence of a longer answer. Skyrim plays an INFO's responses in order, each with
/// its own subtitle, emotion and voice file.
/// </summary>
public sealed record ResponseLine
{
    public required string Text { get; init; }
    public LineEmotion Emotion { get; init; } = LineEmotion.Neutral;
    /// <summary>Strength of the emotion, 0-100.</summary>
    public uint EmotionValue { get; init; } = 50;
}

/// <summary>The eight emotions the engine can play on a face. Mirrors the game's own set.</summary>
public enum LineEmotion
{
    Neutral = 0, Anger = 1, Disgust = 2, Fear = 3, Sad = 4, Happy = 5, Surprise = 6, Puzzled = 7,
}

/// <summary>One spoken line.</summary>
public sealed record DialogueLine
{
    /// <summary>
    /// Subtitle text, and the text xVASynth speaks and FaceFXWrapper lipsyncs. Ignored when
    /// <see cref="Responses"/> is given. No longer required in JSON since 4.0.0, so a line made of
    /// several responses does not have to repeat itself here.
    /// </summary>
    public string Text { get; init; } = string.Empty;
    public DialogueTrigger Trigger { get; init; } = DialogueTrigger.Hello;
    public LineEmotion Emotion { get; init; } = LineEmotion.Neutral;
    /// <summary>Strength of the emotion, 0-100.</summary>
    public uint EmotionValue { get; init; } = 50;

    /// <summary>
    /// The menu entry the player clicks, for <see cref="DialogueTrigger.PlayerTopic"/> only.
    /// Lines sharing a prompt become alternative responses to the same topic.
    /// </summary>
    public string? Prompt { get; init; }

    /// <summary>Optional: only say this in a certain kind of place, or at a certain time.</summary>
    public LineContext Context { get; init; } = new();

    /// <summary>
    /// Optional name for this line, unique within the profile, so other lines can list it in
    /// <see cref="FollowUps"/>.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>
    /// Ids of player topics that become selectable after she says this line: the next step of
    /// a conversation tree. Each must name a <see cref="DialogueTrigger.PlayerTopic"/> line with
    /// a <see cref="Prompt"/>; its prompt is what the player clicks. Loops are allowed.
    /// </summary>
    public IReadOnlyList<string> FollowUps { get; init; } = [];

    /// <summary>
    /// Several sentences spoken one after another, each with its own subtitle, emotion and
    /// voice file. When given, replaces <see cref="Text"/>, <see cref="Emotion"/> and
    /// <see cref="EmotionValue"/>.
    /// </summary>
    public IReadOnlyList<ResponseLine> Responses { get; init; } = [];

    /// <summary>The responses actually spoken: <see cref="Responses"/>, or one built from Text.</summary>
    public IReadOnlyList<ResponseLine> SpokenResponses() => Responses.Count > 0
        ? Responses
        : [new ResponseLine { Text = Text, Emotion = Emotion, EmotionValue = EmotionValue }];
}

/// <summary>
/// Optional custom dialogue for a generated follower.
///
/// Scoping matters more than it looks: shipped follower mods gate their dialogue on
/// GetIsVoiceType because they ship a bespoke voice type nobody else has. FollowerForge lets
/// people pick a stock voice, so the same trick would put these lines in the mouth of every
/// Nord woman in Skyrim. We gate on the generated NPC instead — see DialogueCompiler.
/// </summary>
public sealed record DialogueSpec
{
    public IReadOnlyList<DialogueLine> Lines { get; init; } = [];

    /// <summary>
    /// Speak the lines with the user's xVASynth install and package .fuz audio. Off means the
    /// lines still appear as subtitles, but silently and with a still mouth.
    /// </summary>
    public bool Synthesize { get; init; } = true;

    /// <summary>Nothing to build when there are no lines.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasContent => Lines.Count > 0;
}
