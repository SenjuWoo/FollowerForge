using FollowerForge.Domain;

namespace FollowerForge.Ui;

/// <summary>A choice in a combo box that carries its real value, so no index is ever cast to an enum.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Plain words for the dialogue vocabulary: triggers, events, times, weather and emotions, and a
/// one-line summary of a line's conditions ("At night, in an inn, affinity 50+").
///
/// The combo boxes on the Story page are filled from these lists and read back through
/// <see cref="Choice{T}.Value"/>. The 3.7.1 relationship picker showed why: a combo whose item
/// order drifted from its enum silently wrote the wrong value for every follower.
/// </summary>
public static class LineVocabulary
{
    public static IReadOnlyList<Choice<DialogueTrigger>> Triggers(FollowerPronouns p) =>
    [
        new(DialogueTrigger.Hello, p.Fill("When you talk to {object}")),
        new(DialogueTrigger.Goodbye, "As you walk away"),
        new(DialogueTrigger.Idle, "Idle chatter"),
        new(DialogueTrigger.PlayerTopic, "A topic you can pick"),
        new(DialogueTrigger.EnteringCombat, "A fight starts"),
        new(DialogueTrigger.LeavingCombat, "The fight is over"),
        new(DialogueTrigger.Taunt, "Taunting an enemy"),
        new(DialogueTrigger.Attack, "Swinging a weapon"),
        new(DialogueTrigger.PowerAttack, "Power attack"),
        new(DialogueTrigger.Block, "Blocking a blow"),
        new(DialogueTrigger.Hurt, "Taking a hit"),
        new(DialogueTrigger.Bleedout, "Going down"),
        new(DialogueTrigger.Death, "Dying"),
        new(DialogueTrigger.Flee, "Running from a losing fight"),
        new(DialogueTrigger.Bash, "Shield or weapon bash"),
        new(DialogueTrigger.NormalToAlert, p.Fill("{Subject} hears something")),
        new(DialogueTrigger.AlertIdle, "Still searching"),
        new(DialogueTrigger.AlertToCombat, "The search finds an enemy"),
        new(DialogueTrigger.AlertToNormal, p.Fill("{Subject} gives up the search")),
        new(DialogueTrigger.LostIdle, "Hunting a lost enemy"),
        new(DialogueTrigger.CombatToLost, "The enemy slips out of sight"),
        new(DialogueTrigger.LostToCombat, "The lost enemy is found"),
        new(DialogueTrigger.LostToNormal, p.Fill("{Subject} stops hunting")),
        new(DialogueTrigger.DetectFriendDie, p.Fill("{Subject} sees an ally die")),
        new(DialogueTrigger.ObserveCombat, "Watching someone else's fight"),
        new(DialogueTrigger.NoticeCorpse, "Finding a body"),
        new(DialogueTrigger.PlayerShout, "You use a shout"),
        new(DialogueTrigger.PlayerInIronSights, p.Fill("You aim a bow at {object}")),
    ];

    public static IReadOnlyList<Choice<CommentaryEvent>> Events { get; } =
    [
        new(CommentaryEvent.LocationEntered, "Entering a new place"),
        new(CommentaryEvent.LocationDiscoveredFirstTime, "First visit to a place"),
        new(CommentaryEvent.FastTravelArrived, "Arriving by fast travel"),
        new(CommentaryEvent.PlayerSleepEnded, "You wake up"),
        new(CommentaryEvent.PlayerLevelUp, "You level up"),
        new(CommentaryEvent.CombatWon, "A fight is won"),
        new(CommentaryEvent.PlayerLowHealth, "You are badly hurt"),
        new(CommentaryEvent.Ambient, "Now and then, while travelling"),
        new(CommentaryEvent.DawnBroke, "Dawn breaks"),
        new(CommentaryEvent.NightFell, "Night falls"),
        new(CommentaryEvent.AffinityRankUp, "Affinity reaches a new level"),
        new(CommentaryEvent.Recruited, "Recruited"),
        new(CommentaryEvent.Dismissed, "Dismissed"),
    ];

    public static IReadOnlyList<Choice<TimeOfDay>> Times { get; } =
    [
        new(TimeOfDay.Any, "Any time"),
        new(TimeOfDay.Day, "Daytime"),
        new(TimeOfDay.Night, "At night"),
        new(TimeOfDay.Dawn, "At dawn"),
        new(TimeOfDay.Dusk, "At dusk"),
    ];

    public static IReadOnlyList<Choice<WeatherKind>> Weathers { get; } =
    [
        new(WeatherKind.Any, "Any weather"),
        new(WeatherKind.Clear, "Clear"),
        new(WeatherKind.Rain, "Rain"),
        new(WeatherKind.Snow, "Snow"),
    ];

    public static IReadOnlyList<Choice<LineEmotion>> Emotions { get; } =
        Enum.GetValues<LineEmotion>().Select(e => new Choice<LineEmotion>(e, e.ToString())).ToList();

    public static string TriggerLabel(DialogueTrigger trigger, FollowerPronouns p) =>
        Triggers(p).FirstOrDefault(t => t.Value == trigger)?.Label ?? trigger.ToString();

    public static string EventLabel(CommentaryEvent e) =>
        Events.FirstOrDefault(x => x.Value == e)?.Label ?? e.ToString();

    /// <summary>A tri-state condition as three choices: doesn't matter, yes, no.</summary>
    public static IReadOnlyList<Choice<bool?>> TriState(string yes, string no) =>
        [new(null, "Doesn't matter"), new(true, yes), new(false, no)];

    /// <summary>
    /// "At night, in an inn, affinity 50+". Empty when the line has no condition at all.
    /// </summary>
    /// <param name="keywordName">Friendly name of a LocType keyword FormKey, or null when unknown.</param>
    public static string Summary(LineContext c, Func<string, string?>? keywordName = null,
        FollowerPronouns? pronouns = null)
    {
        var possessive = (pronouns ?? FollowerPronouns.Female).Possessive;
        var parts = new List<string>();
        switch (c.Time)
        {
            case TimeOfDay.Day: parts.Add("By day"); break;
            case TimeOfDay.Night: parts.Add("At night"); break;
            case TimeOfDay.Dawn: parts.Add("At dawn"); break;
            case TimeOfDay.Dusk: parts.Add("At dusk"); break;
        }
        if (c.LocationKeyword is { } keyword)
        {
            var name = keywordName?.Invoke(keyword.FormKey);
            parts.Add(name is null ? "in a kind of place" : "in " + Article(name.ToLowerInvariant()));
        }
        if (c.Location is not null) parts.Add("in one place");
        if (c.Interior is { } inside) parts.Add(inside ? "indoors" : "outdoors");
        switch (c.Weather)
        {
            case WeatherKind.Clear: parts.Add("clear skies"); break;
            case WeatherKind.Rain: parts.Add("in the rain"); break;
            case WeatherKind.Snow: parts.Add("in the snow"); break;
        }
        if (c.MinAffinity is { } min && c.MaxAffinity is { } max) parts.Add($"affinity {min}-{max}");
        else if (c.MinAffinity is { } lo) parts.Add($"affinity {lo}+");
        else if (c.MaxAffinity is { } hi) parts.Add($"affinity up to {hi}");
        if (c.PlayerSneaking is { } sneaking) parts.Add(sneaking ? "you sneak" : "not sneaking");
        if (c.PlayerWeaponDrawn is { } drawn) parts.Add(drawn ? "weapon drawn" : "weapon away");
        if (c.InCombat is { } fighting) parts.Add(fighting ? "in combat" : "out of combat");
        if (c.IsFollowing is { } following) parts.Add(following ? "following you" : "not following");
        if (c.PlayerHealthBelowPercent is { } ph) parts.Add($"your health under {ph}%");
        if (c.FollowerHealthBelowPercent is { } fh) parts.Add($"{possessive} health under {fh}%");
        if (c.RelationshipRankAtLeast is { } rank) parts.Add($"{rank.ToString().ToLowerInvariant()} or closer");
        if (c.PlayerRace is not null) parts.Add("player race");
        if (c.PlayerIsFemale is { } female) parts.Add(female ? "female player" : "male player");
        if (c.QuestCompleted is not null) parts.Add("after a quest");
        if (c.QuestStageDone is { } stage) parts.Add($"after quest stage {stage.Stage}");
        if (c.ChancePercent is { } chance) parts.Add($"{chance}% chance");
        if (c.OncePerGame) parts.Add("once per game");
        if (c.CooldownHours is { } hours) parts.Add($"every {hours:0.#} h at most");

        if (parts.Count == 0) return "";
        var text = string.Join(", ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>
    /// Conditions a line carries that the Story page has no control for. They stay on the line
    /// untouched; the editor names them so nobody wonders why a line does not play.
    /// </summary>
    public static IReadOnlyList<string> WithoutControl(LineContext c)
    {
        var parts = new List<string>();
        if (c.Location is { } location) parts.Add($"location {location.FormKey}");
        if (c.QuestCompleted is { } quest) parts.Add($"quest completed {quest.FormKey}");
        if (c.QuestStageDone is { } stage) parts.Add($"quest stage {stage.Quest.FormKey} {stage.Stage}");
        if (c.PlayerRace is { } race) parts.Add($"player race {race.FormKey}");
        if (c.PlayerIsFemale is { } female) parts.Add(female ? "female player" : "male player");
        if (c.RelationshipRankAtLeast is { } rank) parts.Add($"relationship {rank} or closer");
        if (c.PlayerHealthBelowPercent is { } ph) parts.Add($"player health under {ph}%");
        if (c.FollowerHealthBelowPercent is { } fh) parts.Add($"follower health under {fh}%");
        return parts;
    }

    private static string Article(string noun) =>
        noun.Length > 0 && "aeiou".Contains(noun[0]) ? "an " + noun : "a " + noun;
}
