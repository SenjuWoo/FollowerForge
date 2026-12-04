using FollowerForge.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace FollowerForge.SkyrimRecords;

/// <summary>
/// Checks for the character-depth features: the authored profile first (things a writer gets
/// wrong — an unknown follow-up id, a subtitle too long to fit), then the written plugin (that
/// every record the profile asked for really is in the file, wired the way the script expects).
///
/// Authoring problems are warnings: the follower still works, one line just does not do what
/// was meant. A record the compiler failed to write is an error, because the build would ship
/// a follower that silently lacks the feature.
/// </summary>
public static class CharacterValidator
{
    /// <summary>
    /// The Creation Kit's limit on one response's subtitle. Skyrim.esm agrees: of its 34,427
    /// responses exactly one is longer (151 characters).
    /// </summary>
    public const int SubtitleLimit = 150;

    public static void Validate(ISkyrimModGetter mod, INpcGetter npc, FollowerProfile profile,
        ValidationReport report)
    {
        Lint(profile, report);
        CheckRecords(mod, npc, profile, report);
    }

    /// <summary>Profile-only checks; no plugin needed.</summary>
    public static void Lint(FollowerProfile profile, ValidationReport report)
    {
        var lines = profile.Dialogue.Lines;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var name = LineName(line, i);
            CheckResponses(line.SpokenResponses(), name, report);
            CheckContext(line.Context, name, report);
            if (line.Trigger == DialogueTrigger.PlayerTopic && string.IsNullOrWhiteSpace(line.Prompt))
                report.Add(ValidationSeverity.Warning, "DIALOGUE_TOPIC_NO_PROMPT",
                    $"{name} is a player topic without a prompt, so there is nothing to click; it is left out.");
            // Skyrim.esm links follow-ups from 4,226 player-topic INFOs and 6 greetings, and from
            // no idle or combat line: those are said outside a conversation, so the player has no
            // menu for the prompts to appear in.
            if (line.FollowUps.Count > 0
                && line.Trigger is not (DialogueTrigger.PlayerTopic or DialogueTrigger.Hello))
                report.Add(ValidationSeverity.Warning, "DIALOGUE_FOLLOWUP_OUTSIDE_CONVERSATION",
                    $"{name} has follow-ups but is a {line.Trigger} line, said outside a conversation; "
                    + "the follow-up prompts will most likely never show. Use a Hello or player-topic line.");
        }

        var commentary = profile.Commentary.Lines;
        for (var i = 0; i < commentary.Count; i++)
        {
            var name = $"Commentary line {i + 1} ({commentary[i].Event})";
            CheckResponses(commentary[i].SpokenResponses(), name, report);
            CheckContext(commentary[i].Context, name, report);
        }

        LintFollowUps(lines, report);

        if (!profile.Affinity.Enabled && CharacterCompiler.UsesAffinity(profile))
            report.Add(ValidationSeverity.Warning, "AFFINITY_OFF_BUT_USED",
                $"Some lines need a certain affinity, but affinity is off: she stays at "
                + $"{profile.Affinity.EffectiveStart} forever, so lines needing more never play.");
        if (!profile.Affinity.Enabled && commentary.Any(l => l.Event == CommentaryEvent.AffinityRankUp))
            report.Add(ValidationSeverity.Warning, "AFFINITY_RANKUP_WITHOUT_AFFINITY",
                "There are lines for an affinity rank-up, but affinity is off, so it never rises.");
        if (profile.Affinity.Enabled && profile.Affinity.Max > AffinitySpec.HardCap)
            report.Add(ValidationSeverity.Warning, "AFFINITY_MAX_CAPPED",
                $"Affinity is capped at {AffinitySpec.HardCap}; a faction rank cannot go much higher.");
    }

    /// <summary>
    /// Follow-ups must name a player topic that exists. Loops are fine — a conversation may
    /// circle back — but a follow-up that no conversation ever reaches can never be heard.
    /// </summary>
    private static void LintFollowUps(IReadOnlyList<DialogueLine> lines, ValidationReport report)
    {
        var byId = new Dictionary<string, DialogueLine>(StringComparer.Ordinal);
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.Id)))
            if (!byId.TryAdd(line.Id!, line))
                report.Add(ValidationSeverity.Warning, "DIALOGUE_DUPLICATE_ID",
                    $"Two lines share the id '{line.Id}'; follow-ups go to the first one.");

        var targets = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Count; i++)
            foreach (var id in lines[i].FollowUps)
            {
                if (!byId.TryGetValue(id, out var target))
                {
                    report.Add(ValidationSeverity.Warning, "DIALOGUE_FOLLOWUP_UNKNOWN",
                        $"{LineName(lines[i], i)} lists follow-up '{id}', but no line has that id.");
                    continue;
                }
                if (target.Trigger != DialogueTrigger.PlayerTopic || string.IsNullOrWhiteSpace(target.Prompt))
                {
                    report.Add(ValidationSeverity.Warning, "DIALOGUE_FOLLOWUP_NOT_A_TOPIC",
                        $"Follow-up '{id}' must be a player topic with a prompt (it is what the player "
                        + "clicks next); the link is left out.");
                    continue;
                }
                targets.Add(target.Prompt!);
            }
        if (targets.Count == 0) return;

        // Topics are grouped by prompt, so reachability is worked out on prompts. A conversation
        // starts at any line that is not itself a follow-up target.
        var groupOf = lines.Where(l => l.Trigger == DialogueTrigger.PlayerTopic && !string.IsNullOrWhiteSpace(l.Prompt))
            .GroupBy(l => l.Prompt!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<DialogueLine>(lines.Where(l =>
            !(l.Trigger == DialogueTrigger.PlayerTopic && l.Prompt is { } p && targets.Contains(p))));
        while (queue.Count > 0)
            foreach (var id in queue.Dequeue().FollowUps)
                if (byId.TryGetValue(id, out var next) && next.Prompt is { } prompt
                    && targets.Contains(prompt) && reached.Add(prompt))
                    foreach (var member in groupOf[prompt]) queue.Enqueue(member);

        foreach (var prompt in targets.Where(t => !reached.Contains(t)).Order(StringComparer.Ordinal))
            report.Add(ValidationSeverity.Warning, "DIALOGUE_FOLLOWUP_UNREACHABLE",
                $"Follow-up topic \"{prompt}\" is only reachable from other follow-ups that nothing "
                + "starts, so the player can never get to it.");
    }

    private static void CheckResponses(IReadOnlyList<ResponseLine> responses, string name, ValidationReport report)
    {
        if (responses.All(r => string.IsNullOrWhiteSpace(r.Text)))
        {
            report.Add(ValidationSeverity.Warning, "DIALOGUE_LINE_EMPTY",
                $"{name} has no text; she would show an empty subtitle.");
            return;
        }
        for (var i = 0; i < responses.Count; i++)
            if (responses[i].Text.Length > SubtitleLimit)
                report.Add(ValidationSeverity.Warning, "DIALOGUE_TEXT_TOO_LONG",
                    $"{name}{(responses.Count > 1 ? $", response {i + 1}," : string.Empty)} is "
                    + $"{responses[i].Text.Length} characters; the game's subtitle limit is {SubtitleLimit}. "
                    + "Split it into several responses.");
    }

    private static void CheckContext(LineContext context, string name, ValidationReport report)
    {
        void Range(int? value, int min, int max, string field)
        {
            if (value is { } v && (v < min || v > max))
                report.Add(ValidationSeverity.Warning, "DIALOGUE_CONDITION_RANGE",
                    $"{name}: {field} is {v}; it should be between {min} and {max}.");
        }
        Range(context.ChancePercent, 1, 99, nameof(LineContext.ChancePercent));
        Range(context.PlayerHealthBelowPercent, 1, 100, nameof(LineContext.PlayerHealthBelowPercent));
        Range(context.FollowerHealthBelowPercent, 1, 100, nameof(LineContext.FollowerHealthBelowPercent));
        if (context is { MinAffinity: { } min, MaxAffinity: { } max } && min > max)
            report.Add(ValidationSeverity.Warning, "DIALOGUE_CONDITION_RANGE",
                $"{name}: MinAffinity {min} is above MaxAffinity {max}, so it can never play.");
    }

    private static string LineName(DialogueLine line, int index)
    {
        var first = line.SpokenResponses().FirstOrDefault()?.Text ?? string.Empty;
        var label = line.Id ?? (first.Length <= 40 ? first : first[..37] + "...");
        return $"Line {index + 1} ({line.Trigger}, \"{label}\")";
    }

    /// <summary>Reads the written plugin back and confirms each requested record is there.</summary>
    private static void CheckRecords(ISkyrimModGetter mod, INpcGetter npc, FollowerProfile profile,
        ValidationReport report)
    {
        if (profile.Character.WantsJournal)
        {
            var journal = mod.Books.FirstOrDefault(b => b.EditorID?.EndsWith("Journal", StringComparison.Ordinal) == true);
            if (journal is null || npc.Items?.Any(i => i.Item.Item.FormKey == journal.FormKey) != true)
                report.Add(ValidationSeverity.Error, "JOURNAL_NOT_WRITTEN",
                    "She has a backstory and a journal was asked for, but no journal is in her inventory.");
            else if (!string.IsNullOrEmpty(profile.Character.Secret)
                     && journal.BookText?.String?.Contains(profile.Character.Secret, StringComparison.Ordinal) == true)
                report.Add(ValidationSeverity.Error, "JOURNAL_PRINTS_SECRET",
                    "Her journal contains her secret, which must never be printed.");
        }

        var needsFaction = profile.Affinity.Enabled || CharacterCompiler.UsesAffinity(profile);
        if (needsFaction)
        {
            var faction = mod.Factions.FirstOrDefault(f => f.EditorID?.EndsWith("Affinity", StringComparison.Ordinal) == true);
            if (faction is null || !npc.Factions.Any(f => f.Faction.FormKey == faction.FormKey))
                report.Add(ValidationSeverity.Error, "AFFINITY_FACTION_MISSING",
                    "Affinity is used but her affinity faction is missing or she is not a member of it.");
        }

        var needsScript = profile.Affinity.Enabled || profile.Commentary.HasContent;
        if (needsScript) CheckCommentaryQuest(mod, npc, profile, report);

        foreach (var topic in mod.DialogTopics.Where(t => t.Responses.Count == 0))
            report.Add(ValidationSeverity.Error, "DIALOGUE_TOPIC_EMPTY",
                $"Topic {topic.EditorID} has no lines; the game would show or say nothing for it.");

        CheckFollowUpLinks(mod, profile, report);
    }

    private static void CheckCommentaryQuest(ISkyrimModGetter mod, INpcGetter npc, FollowerProfile profile,
        ValidationReport report)
    {
        void Fail(string why) => report.Add(ValidationSeverity.Error, "COMMENTARY_QUEST_INVALID",
            $"The commentary quest is not wired as the {CharacterCompiler.ScriptName} script expects: {why}");

        var quest = mod.Quests.FirstOrDefault(q => q.EditorID?.EndsWith("Commentary", StringComparison.Ordinal) == true);
        if (quest is null) { Fail("it is missing."); return; }
        if (!quest.Flags.HasFlag(Quest.Flag.StartGameEnabled)) Fail("it is not start-game-enabled.");

        var placed = mod.EnumerateMajorRecords<IPlacedNpcGetter>().FirstOrDefault(p => p.Base.FormKey == npc.FormKey);
        var followerAlias = quest.Aliases.FirstOrDefault(a => a.ID == CharacterCompiler.FollowerAliasId);
        var playerAlias = quest.Aliases.FirstOrDefault(a => a.ID == CharacterCompiler.PlayerAliasId);
        if (followerAlias is null || placed is null || followerAlias.ForcedReference.FormKey != placed.FormKey)
            Fail("the follower alias is not forced to her placed reference.");
        if (playerAlias is null || playerAlias.ForcedReference.FormKey != VanillaForms.PlayerRef)
            Fail("the player alias is not forced to the player.");

        if (quest.VirtualMachineAdapter is not { } adapter) { Fail("it has no scripts."); return; }
        IScriptEntryGetter? Script(int id) => adapter.Aliases
            .FirstOrDefault(a => a.Property.Alias == id && a.Property.Object.FormKey == quest.FormKey)?
            .Scripts.FirstOrDefault(s => s.Name == CharacterCompiler.ScriptName);
        var script = Script(CharacterCompiler.FollowerAliasId);
        if (script is null || Script(CharacterCompiler.PlayerAliasId) is null)
        {
            Fail($"{CharacterCompiler.ScriptName} is not attached to both aliases.");
            return;
        }

        var topics = mod.DialogTopics.ToDictionary(t => t.FormKey);
        foreach (var evt in profile.Commentary.Lines.Select(l => l.Event).Distinct().Order())
        {
            var property = script.Properties.OfType<IScriptObjectPropertyGetter>()
                .FirstOrDefault(p => p.Name == CharacterCompiler.TopicProperty(evt));
            if (property is null || !topics.TryGetValue(property.Object.FormKey, out var topic) || topic.Responses.Count == 0)
                report.Add(ValidationSeverity.Error, "COMMENTARY_TOPIC_MISSING",
                    $"There are lines for {evt}, but the script's {CharacterCompiler.TopicProperty(evt)} "
                    + "does not point at a topic holding them; she would never say them.");
        }

        if (script.Properties.OfType<IScriptObjectPropertyGetter>().FirstOrDefault(p => p.Name == "Follower")
            is not { } follower || placed is null || follower.Object.FormKey != placed.FormKey)
            Fail("its Follower property does not point at her.");
    }

    /// <summary>
    /// Every resolvable follow-up must exist, be linked from some line, and not start a top-level
    /// branch. It may live INSIDE a top-level branch — that is where the conversation reaching it
    /// files it — because only a branch's starting topic is put in the menu.
    /// </summary>
    private static void CheckFollowUpLinks(ISkyrimModGetter mod, FollowerProfile profile, ValidationReport report)
    {
        var lines = profile.Dialogue.Lines;
        var byId = lines.Where(l => l.Id is not null).GroupBy(l => l.Id!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var prompts = lines.SelectMany(l => l.FollowUps)
            .Select(id => byId.TryGetValue(id, out var t) ? t : null)
            .Where(t => t is { Trigger: DialogueTrigger.PlayerTopic } && !string.IsNullOrWhiteSpace(t.Prompt))
            .Select(t => t!.Prompt!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (prompts.Count == 0) return;

        var linked = mod.DialogTopics.SelectMany(t => t.Responses).SelectMany(i => i.LinkTo)
            .Select(l => l.FormKey).ToHashSet();
        var menuEntries = mod.DialogBranches
            .Where(b => b.Flags is { } flags && flags.HasFlag(DialogBranch.Flag.TopLevel))
            .Select(b => b.StartingTopic.FormKey)
            .ToHashSet();
        foreach (var prompt in prompts)
        {
            var topic = mod.DialogTopics.FirstOrDefault(t => t.Name?.String == prompt);
            if (topic is null || menuEntries.Contains(topic.FormKey) || !linked.Contains(topic.FormKey))
                report.Add(ValidationSeverity.Error, "DIALOGUE_FOLLOWUP_NOT_LINKED",
                    $"Follow-up \"{prompt}\" was not written as a linked follow-up topic.");
        }
    }
}
