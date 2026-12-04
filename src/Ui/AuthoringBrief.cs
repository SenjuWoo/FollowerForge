using System.Text;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;

namespace FollowerForge.Ui;

/// <summary>
/// A ready-to-paste instruction block for whoever writes her lines in bulk: a chat assistant, an
/// agent, or a person with a spreadsheet. It carries her character, the exact vocabulary the
/// importer accepts, the table columns read from the line type itself, and the commands that bring
/// the result back. Everything in it comes from the profile and the types, so it cannot drift from
/// what <c>fforge lines import</c> actually takes.
/// </summary>
public static class AuthoringBrief
{
    /// <summary>What each condition column means, in the words of docs/CHARACTER-AUTHORING.md.</summary>
    private static readonly IReadOnlyDictionary<string, string> ConditionMeaning = new Dictionary<string, string>
    {
        ["context.locationKeyword"] = "a LocType keyword her location must carry, as a FormKey (LocTypeInn 01CB87:Skyrim.esm, LocTypeDungeon 0130DB:Skyrim.esm, LocTypeCity 013168:Skyrim.esm)",
        ["context.location"] = "one specific location (LCTN) as a FormKey",
        ["context.interior"] = "true = only indoors, false = only outdoors",
        ["context.weather"] = "Any, Clear, Rain or Snow",
        ["context.time"] = "Any, Day (06-20), Night (20-06), Dawn (05-08) or Dusk (18-21)",
        ["context.playerSneaking"] = "true = only while the player sneaks, false = only while not",
        ["context.playerWeaponDrawn"] = "true = weapon or spell out, false = sheathed",
        ["context.playerHealthBelowPercent"] = "1-100: player health under this percentage",
        ["context.followerHealthBelowPercent"] = "1-100: her health under this percentage",
        ["context.inCombat"] = "true = only while she fights, false = only while not",
        ["context.minAffinity"] = "her affinity is at least this (0-100)",
        ["context.maxAffinity"] = "her affinity is at most this (0-100)",
        ["context.questCompleted"] = "a quest FormKey the player has completed",
        ["context.questStageDone"] = "JSON {\"Quest\":{\"FormKey\":\"...\"},\"Stage\":10}",
        ["context.playerRace"] = "the player's race as a FormKey",
        ["context.playerIsFemale"] = "true = female player, false = male player",
        ["context.relationshipRankAtLeast"] = string.Join(", ", Enum.GetNames<RelationshipRank>()) + " (at least this close)",
        ["context.isFollowing"] = "true = only while she is the player's follower, false = only while not",
        ["context.chancePercent"] = "1-99: plays only this percentage of the time",
        ["context.oncePerGame"] = "true = said once per playthrough",
        ["context.cooldownHours"] = "game hours before the same line may play again",
    };

    public static string Render(FollowerProfile profile, string profileFileHint)
    {
        var p = FollowerPronouns.FromFemale(profile.Female);
        var c = profile.Character;
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "the follower" : profile.Name.Trim();
        var sb = new StringBuilder();

        sb.AppendLine($"# Write dialogue for {name}, a Skyrim follower");
        sb.AppendLine();
        sb.AppendLine(p.Fill(
            $"Write new lines for {name}. Stay in {{possessive}} voice and keep to the facts below. Answer with a CSV "
            + "table only: a header row, then one row per line, using the columns listed under Table columns. "
            + "Leave a cell empty when it does not apply. The table is imported with FollowerForge, so "
            + "only the values listed here are accepted."));
        sb.AppendLine();

        sb.AppendLine(p.Fill("## Who {subject} is"));
        Field(sb, "Summary", c.Summary);
        Field(sb, "Origin", c.Origin);
        Field(sb, "Motivation", c.Motivation);
        Field(sb, p.Fill("How {subject} talks"), c.SpeechStyle);
        Field(sb, "Traits", Join(c.Traits));
        Field(sb, "Likes", Join(c.Likes));
        Field(sb, "Dislikes", Join(c.Dislikes));
        Field(sb, "Tags", Join(c.Tags));
        if (!string.IsNullOrWhiteSpace(c.Backstory))
        {
            sb.AppendLine("- Backstory:");
            foreach (var paragraph in c.Backstory.Split('\n'))
                sb.AppendLine("  " + paragraph.TrimEnd('\r'));
        }
        if (!string.IsNullOrWhiteSpace(c.Secret))
            sb.AppendLine(p.Fill($"- Secret (never say it outright; let it colour what {{subject}} avoids): {c.Secret.Trim()}"));
        if (profile.Affinity.Enabled)
        {
            var levels = string.Join(", ", profile.Affinity.Thresholds.Select(t => $"{t.Name} {t.Rank}"));
            sb.AppendLine(p.Fill($"- Affinity is on (0-{profile.Affinity.EffectiveMax}): {levels}. Use context.minAffinity / context.maxAffinity to make {{object}} warmer as it grows."));
        }
        sb.AppendLine($"- {profile.Dialogue.Lines.Count} dialogue line(s) and {profile.Commentary.Lines.Count} commentary line(s) exist already; write new ones, do not repeat them.");
        foreach (var line in profile.Dialogue.Lines.Take(5))
            sb.AppendLine($"  e.g. [{line.Trigger}] {line.SpokenResponses().FirstOrDefault()?.Text}");
        sb.AppendLine();

        sb.AppendLine("## Rules");
        sb.AppendLine($"- Each spoken sentence is {ProfileLinter.MaxLineLength} characters or fewer (longer subtitles are cut off).");
        sb.AppendLine("- trigger PlayerTopic needs a prompt: the menu entry the player clicks. Lines with the same trigger and prompt are alternatives.");
        sb.AppendLine("- id names a line so another line's followUps can offer it next. followUps is a JSON list of ids of PlayerTopic lines, e.g. [\"war\",\"home\"].");
        sb.AppendLine("- responses is a JSON list of sentences said in a row, e.g. [{\"Text\":\"First.\"},{\"Text\":\"Second.\",\"Emotion\":\"Happy\"}]; it replaces text.");
        sb.AppendLine("- All context.* conditions on a row must hold at once. Empty means no condition.");
        sb.AppendLine("- emotionValue is the strength of the emotion, 0-100 (50 is ordinary).");
        sb.AppendLine();

        sb.AppendLine("## Triggers (column trigger)");
        foreach (var t in LineVocabulary.Triggers(p)) sb.AppendLine($"- {t.Value}: {t.Label}");
        sb.AppendLine();
        sb.AppendLine("## Commentary events (column event, for the commentary table only)");
        foreach (var e in LineVocabulary.Events) sb.AppendLine($"- {e.Value}: {e.Label}");
        sb.AppendLine();
        sb.AppendLine("## Emotions (column emotion)");
        sb.AppendLine(string.Join(", ", Enum.GetNames<LineEmotion>()));
        sb.AppendLine();

        var columns = DialogueTable.Columns(typeof(DialogueLine));
        sb.AppendLine("## Table columns (dialogue lines)");
        sb.AppendLine(string.Join(",", columns.Select(col => col.Name)));
        sb.AppendLine();
        sb.AppendLine("Conditions:");
        foreach (var col in columns.Where(col => col.Name.StartsWith("context.", StringComparison.Ordinal)))
            sb.AppendLine($"- {col.Name}: {(ConditionMeaning.TryGetValue(col.Name, out var m) ? m : col.Type.Name)}");
        sb.AppendLine();
        var commentaryColumns = DialogueTable.Columns(typeof(CommentaryLine));
        sb.AppendLine("Commentary lines use the same columns with event instead of trigger, prompt, id and followUps:");
        sb.AppendLine(string.Join(",", commentaryColumns.Select(col => col.Name)));
        sb.AppendLine();

        sb.AppendLine("## Example rows");
        sb.AppendLine(ExampleCsv(p));

        sb.AppendLine("## Bring the table back");
        sb.AppendLine("Save the dialogue table as lines.csv (and commentary as remarks.csv), then either use Import lines in the FollowerForge window, or run:");
        sb.AppendLine($"  fforge lines import --file \"{profileFileHint}\" --from lines.csv --append");
        sb.AppendLine($"  fforge lines import --file \"{profileFileHint}\" --from remarks.csv --list /Commentary/Lines --append");
        sb.AppendLine($"  fforge character validate --file \"{profileFileHint}\"");
        sb.AppendLine("Fix every failure character validate reports before building.");
        return sb.ToString();
    }

    private static string ExampleCsv(FollowerPronouns p)
    {
        var sample = CharacterTemplates.Sample() with
        {
            Dialogue = new DialogueSpec
            {
                Lines =
                [
                    new DialogueLine
                    {
                        Trigger = DialogueTrigger.Hello, Text = "Back again? Good. The road was getting dull.",
                        Emotion = LineEmotion.Happy, EmotionValue = 40,
                        Context = new LineContext { IsFollowing = true, MinAffinity = 25 },
                    },
                    new DialogueLine
                    {
                        Id = "home", Trigger = DialogueTrigger.PlayerTopic, Prompt = "Where are you from?",
                        Text = p.Fill("A farm. It burned. That is all I say about it."),
                        Context = new LineContext { Time = TimeOfDay.Night, OncePerGame = true },
                    },
                ],
            },
        };
        var rows = DialogueTable.Export(sample, DialogueTable.DefaultList, out var columns);
        return DialogueTable.ToCsv(columns, rows);
    }

    private static void Field(StringBuilder sb, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) sb.AppendLine($"- {label}: {value.Trim()}");
    }

    private static string? Join(IReadOnlyList<string> items) => items.Count == 0 ? null : string.Join(", ", items);
}
