using System.Text.Json.Serialization;

namespace FollowerForge.Domain;

/// <summary>
/// Who she is, as plain data. A person fills this in the character card; an agent writes it as
/// JSON. It feeds her journal (when <see cref="GiveJournal"/> holds), the UI card and anyone
/// authoring her lines, and writes nothing else into the plugin.
/// </summary>
public sealed record CharacterSpec
{
    /// <summary>One line: who she is at a glance.</summary>
    public string? Summary { get; init; }

    /// <summary>Her story, free text. Blank lines separate paragraphs.</summary>
    public string? Backstory { get; init; }

    /// <summary>Short personality traits: "dry humour", "loyal to a fault".</summary>
    public IReadOnlyList<string> Traits { get; init; } = [];

    public IReadOnlyList<string> Likes { get; init; } = [];
    public IReadOnlyList<string> Dislikes { get; init; } = [];

    /// <summary>How she talks: guidance for whoever writes her lines and for the voice.</summary>
    public string? SpeechStyle { get; init; }

    /// <summary>Where she comes from.</summary>
    public string? Origin { get; init; }

    /// <summary>What she wants.</summary>
    public string? Motivation { get; init; }

    /// <summary>Something she hides. Never printed in her journal.</summary>
    public string? Secret { get; init; }

    /// <summary>Free tags for sorting and search.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>
    /// Put a journal with her story in her inventory. Only takes effect when there is a
    /// <see cref="Backstory"/> to write in it.
    /// </summary>
    public bool GiveJournal { get; init; } = true;

    /// <summary>True when the build adds her journal.</summary>
    [JsonIgnore]
    public bool WantsJournal => GiveJournal && !string.IsNullOrWhiteSpace(Backstory);
}

/// <summary>
/// What happened in the world. The commentary script notices these and has her say a line from
/// the matching topic; the engine picks one whose conditions hold.
/// </summary>
public enum CommentaryEvent
{
    /// <summary>The player moved into a different location while she follows.</summary>
    LocationEntered = 0,
    /// <summary>The first time she enters a location with you (remembered in the save).</summary>
    LocationDiscoveredFirstTime = 1,
    /// <summary>You arrived somewhere by fast travel.</summary>
    FastTravelArrived = 2,
    /// <summary>The player woke up.</summary>
    PlayerSleepEnded = 3,
    /// <summary>The player gained a level.</summary>
    PlayerLevelUp = 4,
    /// <summary>A real fight ended and she came through it on her feet.</summary>
    CombatWon = 5,
    /// <summary>The player is badly hurt during a fight.</summary>
    PlayerLowHealth = 6,
    /// <summary>Every so often while following, outside combat, dialogue and sneaking.</summary>
    Ambient = 7,
    /// <summary>The day just began (06:00 passed).</summary>
    DawnBroke = 8,
    /// <summary>Night just fell (20:00 passed).</summary>
    NightFell = 9,
    /// <summary>Her affinity just crossed one of the named thresholds.</summary>
    AffinityRankUp = 10,
    /// <summary>She just became your follower.</summary>
    Recruited = 11,
    /// <summary>You just dismissed her.</summary>
    Dismissed = 12,
}

/// <summary>One line she may say when an event happens.</summary>
public sealed record CommentaryLine
{
    public CommentaryEvent Event { get; init; } = CommentaryEvent.Ambient;

    /// <summary>Subtitle and spoken text. Ignored when <see cref="Responses"/> is given.</summary>
    public string Text { get; init; } = string.Empty;

    public LineEmotion Emotion { get; init; } = LineEmotion.Neutral;

    /// <summary>Strength of the emotion, 0-100.</summary>
    public uint EmotionValue { get; init; } = 50;

    /// <summary>Several sentences in a row, each voiced separately. Replaces Text when given.</summary>
    public IReadOnlyList<ResponseLine> Responses { get; init; } = [];

    /// <summary>The same conditions a dialogue line takes: place, time, weather, affinity ...</summary>
    public LineContext Context { get; init; } = new();

    /// <summary>The responses actually spoken: <see cref="Responses"/>, or one built from Text.</summary>
    public IReadOnlyList<ResponseLine> SpokenResponses() => Responses.Count > 0
        ? Responses
        : [new ResponseLine { Text = Text, Emotion = Emotion, EmotionValue = EmotionValue }];
}

/// <summary>
/// Optional event commentary: she remarks on where you are and what just happened. Off when
/// there are no lines. Turning it on adds the FF_Commentary script to the follower package.
/// </summary>
public sealed record CommentarySpec
{
    public IReadOnlyList<CommentaryLine> Lines { get; init; } = [];

    /// <summary>Game minutes between ambient remarks (and between checks for level, day, dawn).</summary>
    public int AmbientIntervalMinutes { get; init; } = 120;

    /// <summary>Real seconds that must pass between any two of her remarks.</summary>
    public int CooldownSeconds { get; init; } = 90;

    /// <summary>Player health, in percent of maximum, below which PlayerLowHealth fires.</summary>
    public int PlayerLowHealthPercent { get; init; } = 30;

    /// <summary>She stays quiet when farther than this from the player, in game units.</summary>
    public int MaxDistance { get; init; } = 2048;

    [JsonIgnore]
    public bool HasContent => Lines.Count > 0;
}

/// <summary>A named affinity level, used for <see cref="CommentaryEvent.AffinityRankUp"/> and the UI.</summary>
public sealed record AffinityThreshold
{
    public required string Name { get; init; }
    public int Rank { get; init; }
}

/// <summary>
/// Optional affinity: how close she feels to the player, 0 to <see cref="Max"/>. It is stored as
/// her rank in a private faction of her own, so dialogue conditions read it directly
/// (MinAffinity / MaxAffinity). The commentary script raises it as you travel and fight
/// together; it never goes down.
/// </summary>
public sealed record AffinitySpec
{
    /// <summary>Off unless asked for. Turning it on adds the FF_Commentary script.</summary>
    public bool Enabled { get; init; }

    /// <summary>Where she starts, 0..Max.</summary>
    public int Start { get; init; }

    /// <summary>The ceiling, 1..100. Faction ranks are a signed byte, so 100 is the hard cap.</summary>
    public int Max { get; init; } = 100;

    public int PerCombatWon { get; init; } = 1;

    /// <summary>Added once per in-game day on which she is following you.</summary>
    public int PerDayTogether { get; init; } = 2;

    public int PerLevelUp { get; init; } = 3;

    /// <summary>Added the first time she enters a location with you.</summary>
    public int PerLocationDiscovered { get; init; } = 1;

    /// <summary>Named levels. Crossing one upward fires <see cref="CommentaryEvent.AffinityRankUp"/>.</summary>
    public IReadOnlyList<AffinityThreshold> Thresholds { get; init; } =
    [
        new() { Name = "Stranger", Rank = 0 },
        new() { Name = "Companion", Rank = 25 },
        new() { Name = "Trusted", Rank = 50 },
        new() { Name = "Devoted", Rank = 80 },
    ];

    /// <summary>The highest rank allowed, clamped to what a faction rank can hold.</summary>
    public const int HardCap = 100;

    [JsonIgnore]
    public int EffectiveMax => Math.Clamp(Max, 1, HardCap);

    [JsonIgnore]
    public int EffectiveStart => Math.Clamp(Start, 0, EffectiveMax);
}
