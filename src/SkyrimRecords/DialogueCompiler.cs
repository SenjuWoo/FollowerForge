using FollowerForge.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Serilog;

namespace FollowerForge.SkyrimRecords;

/// <summary>
/// Builds the dialogue half of a follower plugin: one dialogue quest, a topic per trigger, and
/// an INFO per line — plus the exact voice-file path each line's audio must be written to.
///
/// The structure is copied from a working follower mod (Laci Living Doll, 8 quests / 43 topics /
/// 1,674 voice files) rather than reconstructed from documentation, with one deliberate
/// departure described on <see cref="AddSpeakerCondition"/>.
/// </summary>
public sealed class DialogueCompiler(ILogger log)
{
    /// <summary>
    /// One voiced response, resolved to the record and the file its audio belongs in. An INFO
    /// with several responses yields one planned line per response, numbered from 1.
    /// </summary>
    /// <param name="Event">Set for event commentary; <paramref name="Trigger"/> is then Idle.</param>
    public sealed record PlannedLine(
        FormKey Info,
        string Text,
        string VoiceRelativePath,
        DialogueTrigger Trigger,
        int ResponseNumber = 1,
        CommentaryEvent? Event = null);

    public sealed record DialogueResult(
        FormKey Quest,
        string QuestEditorId,
        IReadOnlyList<PlannedLine> Lines)
    {
        /// <summary>The topic the commentary script says for each event that has lines.</summary>
        public IReadOnlyDictionary<CommentaryEvent, FormKey> CommentaryTopics { get; init; } =
            new Dictionary<CommentaryEvent, FormKey>();
    }

    /// <param name="voiceTypeEditorId">
    /// EditorID of the follower's voice type — it names the folder the game looks in
    /// (sound\voice\&lt;plugin&gt;\&lt;voice type&gt;\), so a wrong value means silence.
    /// </param>
    /// <param name="commentary">Event commentary lines; their topics live in the same quest.</param>
    /// <param name="affinityFaction">
    /// Her private affinity faction, needed by any line that reads MinAffinity/MaxAffinity.
    /// </param>
    public DialogueResult? Compile(SkyrimMod mod, FormKey npc, string prefix, DialogueSpec spec,
        string voiceTypeEditorId, string pluginFileName,
        CommentarySpec? commentary = null, FormKey? affinityFaction = null)
    {
        var hasCommentary = commentary?.HasContent == true;
        if (!spec.HasContent && !hasCommentary) return null;

        var questEditorId = $"{prefix}Dialogue";
        var quest = new Quest(mod.GetNextFormKey(), VanillaForms.Release)
        {
            EditorID = questEditorId,
            FormVersion = 44,
        };
        mod.Quests.Add(quest);
        // 0x11 is what the Creation Kit writes for a start-game-enabled dialogue quest: the named
        // StartGameEnabled bit plus bit 4, which Mutagen has no name for but every CK-authored
        // quest carries. Without StartGameEnabled the quest never runs and no line is ever heard.
        quest.Flags = (Quest.Flag)0x0011;
        quest.Priority = 0;
        quest.Type = Quest.TypeEnum.None;
        AddSpeakerCondition(quest, npc);

        var planned = new List<PlannedLine>();

        // Fixed ordering (trigger, then prompt, then declaration order) keeps FormID allocation
        // deterministic: the same profile must always produce a byte-identical plugin.
        var groups = spec.Lines
            .Select((line, index) => (line, index))
            .GroupBy(x => (x.line.Trigger, Prompt: x.line.Prompt ?? string.Empty))
            .OrderBy(g => g.Key.Trigger)
            .ThenBy(g => g.Key.Prompt, StringComparer.Ordinal)
            .ToList();

        // A player topic that some line lists as a follow-up is the next step of a conversation,
        // not a menu entry of its own: it must not get a top-level branch.
        var followUpIds = spec.Lines.SelectMany(l => l.FollowUps).ToHashSet(StringComparer.Ordinal);
        bool IsFollowUpGroup(DialogueTrigger trigger, IEnumerable<DialogueLine> lines) =>
            trigger == DialogueTrigger.PlayerTopic
            && lines.Any(l => l.Id is { } id && followUpIds.Contains(id));

        var topicNumber = 0;
        var built = new List<BuiltGroup>();
        foreach (var group in groups)
        {
            var (trigger, prompt) = group.Key;
            if (trigger == DialogueTrigger.PlayerTopic && prompt.Length == 0)
            {
                log.Warning("Skipping player topic with no prompt text — it would be unclickable");
                continue;
            }

            var topicEditorId = $"{prefix}Topic{++topicNumber:D2}";
            var isFollowUp = IsFollowUpGroup(trigger, group.Select(g => g.line));

            // A player-facing topic needs a top-level branch, or it never appears in the menu.
            // The Creation Kit allocates the branch before the topic; we match that order.
            DialogBranch? branch = null;
            if (trigger == DialogueTrigger.PlayerTopic && !isFollowUp)
            {
                branch = new DialogBranch(mod.GetNextFormKey(), VanillaForms.Release)
                {
                    EditorID = $"{prefix}Branch{topicNumber:D2}",
                    FormVersion = 44,
                    Flags = DialogBranch.Flag.TopLevel,
                };
                branch.Quest.SetTo(quest.FormKey);
                mod.DialogBranches.Add(branch);
            }

            var topic = new DialogTopic(mod.GetNextFormKey(), VanillaForms.Release)
            {
                EditorID = topicEditorId,
                FormVersion = 44,
            };
            mod.DialogTopics.Add(topic);
            topic.Quest.SetTo(quest.FormKey);
            topic.Priority = 50;
            (topic.Category, topic.Subtype, topic.SubtypeName) = Shape(trigger);
            if (trigger == DialogueTrigger.PlayerTopic)
            {
                topic.Name = prompt;
                if (branch is not null) topic.Branch.SetTo(branch.FormKey);
            }

            var infos = new List<(DialogueLine Line, DialogResponses Info)>();
            foreach (var (line, _) in group)
            {
                var info = NewInfo(mod, InfoFlags(trigger, hasFollowUps: line.FollowUps.Count > 0),
                    line.Context, affinityFaction);
                AddResponses(info, line.SpokenResponses());
                topic.Responses.Add(info);
                infos.Add((line, info));
                Plan(planned, info, line.SpokenResponses(), pluginFileName, voiceTypeEditorId,
                    questEditorId, topicEditorId, trigger, null);
            }

            if (branch is not null && topic.Responses.Count > 0)
                branch.StartingTopic.SetTo(topic.FormKey);

            built.Add(new BuiltGroup(trigger, isFollowUp, topic, branch, infos));
        }

        WireFollowUps(mod, quest, prefix, built, ref topicNumber);

        var commentaryTopics = hasCommentary
            ? CompileCommentary(mod, quest, prefix, commentary!, affinityFaction, planned,
                pluginFileName, voiceTypeEditorId, questEditorId)
            : new Dictionary<CommentaryEvent, FormKey>();

        log.Information("Compiled dialogue: quest {Quest}, {Topics} topics, {Lines} voiced responses, {Events} commentary events",
            questEditorId, topicNumber, planned.Count, commentaryTopics.Count);
        return new DialogueResult(quest.FormKey, questEditorId, planned)
        {
            CommentaryTopics = commentaryTopics,
        };
    }

    private sealed record BuiltGroup(
        DialogueTrigger Trigger,
        bool IsFollowUp,
        DialogTopic Topic,
        DialogBranch? Branch,
        IReadOnlyList<(DialogueLine Line, DialogResponses Info)> Infos);

    /// <summary>
    /// Links each INFO to the topics it lists as follow-ups (the INFO's TCLT list, which is what
    /// makes those prompts appear after she speaks), and files each follow-up topic under the
    /// branch of the first conversation that reaches it.
    ///
    /// Runs after every topic exists, so a follow-up may point forward or backward and loops are
    /// fine. Ids that do not resolve to a player topic are skipped here and reported by
    /// <see cref="CharacterValidator"/>.
    /// </summary>
    private static void WireFollowUps(SkyrimMod mod, Quest quest, string prefix,
        IReadOnlyList<BuiltGroup> built, ref int topicNumber)
    {
        var byId = new Dictionary<string, BuiltGroup>(StringComparer.Ordinal);
        foreach (var group in built)
            foreach (var (line, _) in group.Infos)
                if (line.Id is { } id && group.IsFollowUp)
                    byId.TryAdd(id, group);
        if (byId.Count == 0) return;

        foreach (var group in built)
            foreach (var (line, info) in group.Infos)
                foreach (var id in line.FollowUps)
                    if (byId.TryGetValue(id, out var target)
                        && !info.LinkTo.Any(l => l.FormKey == target.Topic.FormKey))
                        info.LinkTo.Add(target.Topic.ToLink<IDialogTopicGetter>());

        // Branch membership spreads from each top-level conversation to everything it reaches.
        // Repeat until nothing changes; the order is the fixed group order, so it is deterministic.
        var branchOf = built.Where(g => g.Branch is not null)
            .ToDictionary(g => g.Topic.FormKey, g => g.Branch!.FormKey);
        bool changed;
        do
        {
            changed = false;
            foreach (var group in built)
            {
                if (!branchOf.TryGetValue(group.Topic.FormKey, out var branchKey)) continue;
                foreach (var (_, info) in group.Infos)
                    foreach (var link in info.LinkTo)
                        if (branchOf.TryAdd(link.FormKey, branchKey))
                            changed = true;
            }
        } while (changed);

        foreach (var group in built.Where(g => g.IsFollowUp))
        {
            if (branchOf.TryGetValue(group.Topic.FormKey, out var key))
            {
                group.Topic.Branch.SetTo(key);
                continue;
            }

            // Reached only from a greeting or idle line, or from nowhere at all: give it a
            // non-top-level branch of its own, because every CUST topic in Skyrim.esm has one.
            var branch = new DialogBranch(mod.GetNextFormKey(), VanillaForms.Release)
            {
                EditorID = $"{prefix}Branch{++topicNumber:D2}",
                FormVersion = 44,
            };
            branch.Quest.SetTo(quest.FormKey);
            branch.StartingTopic.SetTo(group.Topic.FormKey);
            mod.DialogBranches.Add(branch);
            group.Topic.Branch.SetTo(branch.FormKey);
        }
    }

    /// <summary>
    /// One topic per commentary event, said by the FF_Commentary script with Actor.Say.
    ///
    /// The shape mirrors the topics Skyrim.esm's own scripts hand to Say: category Topic, subtype
    /// Custom (CUST), unnamed, in a branch of their own that is NOT top-level — so they never
    /// show in the dialogue menu. Probed: 9 of the 14 DIAL records Skyrim.esm passes to scripts
    /// have exactly this shape (WESharedDialoguePrisonerSetFree, CWMission07WaitForItTopic ...).
    ///
    /// Events are allocated in enum order so the same lines always get the same FormIDs.
    /// </summary>
    private Dictionary<CommentaryEvent, FormKey> CompileCommentary(SkyrimMod mod, Quest quest,
        string prefix, CommentarySpec commentary, FormKey? affinityFaction, List<PlannedLine> planned,
        string pluginFileName, string voiceTypeEditorId, string questEditorId)
    {
        var topics = new Dictionary<CommentaryEvent, FormKey>();
        foreach (var group in commentary.Lines.GroupBy(l => l.Event).OrderBy(g => g.Key))
        {
            var evt = group.Key;
            var branch = new DialogBranch(mod.GetNextFormKey(), VanillaForms.Release)
            {
                EditorID = $"{prefix}CmtBranch{evt}",
                FormVersion = 44,
            };
            branch.Quest.SetTo(quest.FormKey);
            mod.DialogBranches.Add(branch);

            var topicEditorId = $"{prefix}Cmt{evt}";
            var topic = new DialogTopic(mod.GetNextFormKey(), VanillaForms.Release)
            {
                EditorID = topicEditorId,
                FormVersion = 44,
                Priority = 50,
                Category = DialogTopic.CategoryEnum.Topic,
                Subtype = DialogTopic.SubtypeEnum.Custom,
                SubtypeName = RecordTypes.CUST,
            };
            topic.Quest.SetTo(quest.FormKey);
            topic.Branch.SetTo(branch.FormKey);
            mod.DialogTopics.Add(topic);
            branch.StartingTopic.SetTo(topic.FormKey);

            foreach (var line in group)
            {
                // Random lets the engine choose among every line whose conditions hold, rather
                // than always the first; Say() then plays the one it picked.
                var info = NewInfo(mod, DialogResponses.Flag.Random, line.Context, affinityFaction);
                AddResponses(info, line.SpokenResponses());
                topic.Responses.Add(info);
                Plan(planned, info, line.SpokenResponses(), pluginFileName, voiceTypeEditorId,
                    questEditorId, topicEditorId, DialogueTrigger.Idle, evt);
            }
            topics[evt] = topic.FormKey;
        }
        return topics;
    }

    private static DialogResponses NewInfo(SkyrimMod mod, DialogResponses.Flag flags,
        LineContext context, FormKey? affinityFaction)
    {
        var info = new DialogResponses(mod.GetNextFormKey(), VanillaForms.Release)
        {
            FormVersion = 44,
            Flags = new DialogResponseFlags { Flags = flags },
        };
        // Per-line options live on the INFO itself rather than in a condition.
        if (context.OncePerGame) info.Flags.Flags |= DialogResponses.Flag.SayOnce;
        if (context.CooldownHours is > 0f and var hours) info.Flags.ResetHours = hours;
        AddContext(info, context, affinityFaction);
        return info;
    }

    /// <summary>Responses are numbered 1..n; the number is also the last part of the voice file name.</summary>
    private static void AddResponses(DialogResponses info, IReadOnlyList<ResponseLine> responses)
    {
        for (var i = 0; i < responses.Count; i++)
            info.Responses.Add(new DialogResponse
            {
                Text = responses[i].Text,
                ResponseNumber = (byte)(i + 1),
                Emotion = (Emotion)responses[i].Emotion,
                EmotionValue = Math.Clamp(responses[i].EmotionValue, 0u, 100u),
            });
    }

    private static void Plan(List<PlannedLine> planned, DialogResponses info,
        IReadOnlyList<ResponseLine> responses, string pluginFileName, string voiceTypeEditorId,
        string questEditorId, string topicEditorId, DialogueTrigger trigger, CommentaryEvent? evt)
    {
        for (var i = 0; i < responses.Count; i++)
            planned.Add(new PlannedLine(
                info.FormKey,
                responses[i].Text,
                VoiceFileNaming.FuzPath(pluginFileName, voiceTypeEditorId,
                    questEditorId, topicEditorId, info.FormKey, i + 1),
                trigger,
                i + 1,
                evt));
    }

    /// <summary>
    /// Narrows one line with the conditions in its <see cref="LineContext"/>, AND-combined.
    ///
    /// These go on the INFO rather than the quest, so a single quest holds every context — Laci
    /// Living Doll uses one quest per context instead, which is why she needs eight of them.
    /// LocationHasKeyword and GetCurrentTime are hers, and they are written first, in the order
    /// 3.x wrote them, so a line that only uses those two compiles to the same bytes as before.
    ///
    /// A time range that wraps past midnight (Night) is two conditions OR'd together. Skyrim
    /// evaluates OR before AND, so the pair acts as one term next to the conditions that follow.
    ///
    /// Who each condition runs on mirrors how Skyrim.esm's own INFOs use the function: questions
    /// about the player run on the PlayerRef reference (vanilla does this for IsSneaking 245
    /// times, IsInCombat 13 and GetActorValuePercent 3), questions about her run on the speaker.
    /// </summary>
    private static void AddContext(DialogResponses info, LineContext context, FormKey? affinityFaction)
    {
        if (!context.HasConditions) return;

        if (context.LocationKeyword is { } keyword)
        {
            var condition = new ConditionFloat
            {
                CompareOperator = CompareOperator.EqualTo,
                ComparisonValue = 1,
                Data = new LocationHasKeywordConditionData { RunOnType = Condition.RunOnType.Subject },
            };
            ((LocationHasKeywordConditionData)condition.Data).Keyword.Link
                .SetTo(FormKey.Factory(keyword.FormKey));
            info.Conditions.Add(condition);
        }

        switch (context.Time)
        {
            case Domain.TimeOfDay.Day:
                info.Conditions.Add(Time(CompareOperator.GreaterThanOrEqualTo, 6, or: false));
                info.Conditions.Add(Time(CompareOperator.LessThan, 20, or: false));
                break;
            case Domain.TimeOfDay.Night:
                // OR: after 20:00 OR before 06:00.
                info.Conditions.Add(Time(CompareOperator.GreaterThanOrEqualTo, 20, or: true));
                info.Conditions.Add(Time(CompareOperator.LessThan, 6, or: false));
                break;
            case Domain.TimeOfDay.Dawn:
                info.Conditions.Add(Time(CompareOperator.GreaterThanOrEqualTo, 5, or: false));
                info.Conditions.Add(Time(CompareOperator.LessThan, 8, or: false));
                break;
            case Domain.TimeOfDay.Dusk:
                info.Conditions.Add(Time(CompareOperator.GreaterThanOrEqualTo, 18, or: false));
                info.Conditions.Add(Time(CompareOperator.LessThan, 21, or: false));
                break;
        }

        if (context.Location is { } location)
        {
            var data = new GetInCurrentLocConditionData { RunOnType = Condition.RunOnType.Subject };
            data.Location.Link.SetTo(FormKey.Factory(location.FormKey));
            info.Conditions.Add(Is(data, CompareOperator.EqualTo, 1));
        }

        if (context.Interior is { } interior)
            info.Conditions.Add(Is(new IsInInteriorConditionData { RunOnType = Condition.RunOnType.Subject },
                CompareOperator.EqualTo, interior ? 1 : 0));

        switch (context.Weather)
        {
            case WeatherKind.Rain:
                info.Conditions.Add(Is(new IsRainingConditionData { RunOnType = Condition.RunOnType.Subject },
                    CompareOperator.EqualTo, 1));
                break;
            case WeatherKind.Snow:
                info.Conditions.Add(Is(new IsSnowingConditionData { RunOnType = Condition.RunOnType.Subject },
                    CompareOperator.EqualTo, 1));
                break;
            case WeatherKind.Clear:
                info.Conditions.Add(Is(new IsRainingConditionData { RunOnType = Condition.RunOnType.Subject },
                    CompareOperator.EqualTo, 0));
                info.Conditions.Add(Is(new IsSnowingConditionData { RunOnType = Condition.RunOnType.Subject },
                    CompareOperator.EqualTo, 0));
                break;
        }

        if (context.PlayerSneaking is { } sneaking)
            info.Conditions.Add(Is(OnPlayer(new IsSneakingConditionData()),
                CompareOperator.EqualTo, sneaking ? 1 : 0));

        // IsWeaponOut reads 0 sheathed, 1 weapon, 2 magic (vanilla compares against all three).
        if (context.PlayerWeaponDrawn is { } drawn)
            info.Conditions.Add(drawn
                ? Is(OnPlayer(new IsWeaponOutConditionData()), CompareOperator.GreaterThanOrEqualTo, 1)
                : Is(OnPlayer(new IsWeaponOutConditionData()), CompareOperator.EqualTo, 0));

        // GetActorValuePercent is a 0-1 fraction: vanilla compares Health/Stamina against 0.35,
        // 0.65 and the like.
        if (context.PlayerHealthBelowPercent is { } playerHealth)
            info.Conditions.Add(Is(OnPlayer(new GetActorValuePercentConditionData { ActorValue = ActorValue.Health }),
                CompareOperator.LessThan, Fraction(playerHealth)));
        if (context.FollowerHealthBelowPercent is { } ownHealth)
            info.Conditions.Add(Is(new GetActorValuePercentConditionData
                {
                    RunOnType = Condition.RunOnType.Subject,
                    ActorValue = ActorValue.Health,
                },
                CompareOperator.LessThan, Fraction(ownHealth)));

        if (context.InCombat is { } inCombat)
            info.Conditions.Add(Is(new IsInCombatConditionData { RunOnType = Condition.RunOnType.Subject },
                CompareOperator.EqualTo, inCombat ? 1 : 0));

        if (affinityFaction is { } affinity)
        {
            if (context.MinAffinity is { } min)
                info.Conditions.Add(Is(FactionRank(affinity), CompareOperator.GreaterThanOrEqualTo, min));
            if (context.MaxAffinity is { } max)
                info.Conditions.Add(Is(FactionRank(affinity), CompareOperator.LessThanOrEqualTo, max));
        }

        if (context.QuestCompleted is { } completed)
        {
            var data = new GetQuestCompletedConditionData { RunOnType = Condition.RunOnType.Subject };
            data.Quest.Link.SetTo(FormKey.Factory(completed.FormKey));
            info.Conditions.Add(Is(data, CompareOperator.EqualTo, 1));
        }

        if (context.QuestStageDone is { } stage)
        {
            var data = new GetStageDoneConditionData
            {
                RunOnType = Condition.RunOnType.Subject,
                Stage = stage.Stage,
            };
            data.Quest.Link.SetTo(FormKey.Factory(stage.Quest.FormKey));
            info.Conditions.Add(Is(data, CompareOperator.EqualTo, 1));
        }

        if (context.PlayerRace is { } race)
        {
            var data = new GetPCIsRaceConditionData { RunOnType = Condition.RunOnType.Subject };
            data.Race.Link.SetTo(FormKey.Factory(race.FormKey));
            info.Conditions.Add(Is(data, CompareOperator.EqualTo, 1));
        }

        if (context.PlayerIsFemale is { } female)
            info.Conditions.Add(Is(new GetPCIsSexConditionData
                {
                    RunOnType = Condition.RunOnType.Subject,
                    MaleFemaleGender = female ? MaleFemaleGender.Female : MaleFemaleGender.Male,
                },
                CompareOperator.EqualTo, 1));

        // GetRelationshipRank runs on the speaker with the player as its parameter (112 vanilla
        // INFOs do exactly this) and returns 4 Lover .. 0 Acquaintance .. -4 Archnemesis, as
        // Actor.psc documents. The profile's RelationshipRank runs the other way, 0 Lover .. 8
        // Archnemesis, so the threshold is 4 minus the enum value.
        if (context.RelationshipRankAtLeast is { } rank)
        {
            var data = new GetRelationshipRankConditionData { RunOnType = Condition.RunOnType.Subject };
            data.TargetNpc.Link.SetTo(VanillaForms.PlayerRef);
            info.Conditions.Add(Is(data, CompareOperator.GreaterThanOrEqualTo, RelationshipValue(rank)));
        }

        // CurrentFollowerFaction rank is -1 until she is hired and 0 or more while she follows.
        if (context.IsFollowing is { } following)
            info.Conditions.Add(following
                ? Is(FactionRank(VanillaForms.CurrentFollowerFaction), CompareOperator.GreaterThanOrEqualTo, 0)
                : Is(FactionRank(VanillaForms.CurrentFollowerFaction), CompareOperator.LessThan, 0));

        // GetRandomPercent returns 0-99, so "less than n" passes exactly n percent of the time.
        if (context.ChancePercent is { } chance)
            info.Conditions.Add(Is(new GetRandomPercentConditionData { RunOnType = Condition.RunOnType.Subject },
                CompareOperator.LessThan, Math.Clamp(chance, 0, 100)));
    }

    /// <summary>The game's GetRelationshipRank value for a profile <see cref="RelationshipRank"/>.</summary>
    public static int RelationshipValue(RelationshipRank rank) => 4 - (int)rank;

    private static float Fraction(int percent) => Math.Clamp(percent, 0, 100) / 100f;

    private static T OnPlayer<T>(T data) where T : ConditionData
    {
        data.RunOnType = Condition.RunOnType.Reference;
        data.Reference.SetTo(VanillaForms.PlayerRef);
        return data;
    }

    private static GetFactionRankConditionData FactionRank(FormKey faction)
    {
        var data = new GetFactionRankConditionData { RunOnType = Condition.RunOnType.Subject };
        data.Faction.Link.SetTo(faction);
        return data;
    }

    private static ConditionFloat Is(ConditionData data, CompareOperator op, float value) => new()
    {
        CompareOperator = op,
        ComparisonValue = value,
        Data = data,
    };

    private static ConditionFloat Time(CompareOperator op, float hour, bool or) => new()
    {
        CompareOperator = op,
        ComparisonValue = hour,
        Flags = or ? Condition.Flag.OR : default,
        Data = new GetCurrentTimeConditionData { RunOnType = Condition.RunOnType.Subject },
    };

    /// <summary>
    /// Restricts every line in the quest to this one NPC.
    ///
    /// Shipped follower mods use GetIsVoiceType here, which is safe only because they ship a
    /// unique voice type. FollowerForge offers stock voices, where that condition would match
    /// hundreds of NPCs and put the user's custom lines in every one of their mouths. GetIsID on
    /// the generated NPC is exact regardless of which voice was chosen.
    /// </summary>
    private static void AddSpeakerCondition(Quest quest, FormKey npc)
    {
        quest.DialogConditions.Add(new ConditionFloat
        {
            CompareOperator = CompareOperator.EqualTo,
            ComparisonValue = 1,
            Data = new GetIsIDConditionData { RunOnType = Condition.RunOnType.Subject }
                .Also(d => d.Object.Link.SetTo(npc)),
        });
    }

    /// <summary>
    /// Category/subtype pair for a trigger. Both are stored and the game reads the four-character
    /// code, so each pair below was read off WORKING plugins rather than derived from Mutagen's
    /// enum — Skyrim.esm and the DLC masters carry stale subtype numbers (shifted by six) for most
    /// of their topics. Hello/HELO, Goodbye/GBYE, Idle/IDLE and Custom/CUST are confirmed by Laci
    /// Living Doll; the combat set by ColdSun's Visions - Karla Raven. The 4.0.0 additions were
    /// confirmed across every CK-authored plugin installed (e.g. FLEE/Flee in 22 plugins, OBCO/
    /// ObserveCombat in 12, PIRN/PlayerInIronSights in 6), see docs/DIALOGUE-SUBTYPES.md.
    /// </summary>
    private static (DialogTopic.CategoryEnum, DialogTopic.SubtypeEnum, RecordType) Shape(DialogueTrigger t) => t switch
    {
        DialogueTrigger.Hello => (DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.Hello, RecordTypes.HELO),
        DialogueTrigger.Goodbye => (DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.Goodbye, RecordTypes.GBYE),
        DialogueTrigger.Idle => (DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.Idle, RecordTypes.IDLE),
        DialogueTrigger.EnteringCombat => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.NormalToCombat, RecordTypes.NOTC),
        DialogueTrigger.LeavingCombat => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.CombatToNormal, RecordTypes.COTN),
        DialogueTrigger.Taunt => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Taunt, RecordTypes.TAUT),
        DialogueTrigger.Attack => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Attack, RecordTypes.ATCK),
        DialogueTrigger.PowerAttack => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.PowerAttack, RecordTypes.POAT),
        DialogueTrigger.Block => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Block, RecordTypes.BLOC),
        DialogueTrigger.Hurt => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Hit, RecordTypes.HIT),
        DialogueTrigger.Bleedout => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Bleedout, RecordTypes.BLED),
        DialogueTrigger.Death => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Death, RecordTypes.DETH),
        DialogueTrigger.Flee => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Flee, RecordTypes.FLEE),
        DialogueTrigger.Bash => (DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Bash, RecordTypes.BASH),
        DialogueTrigger.NormalToAlert => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.NormalToAlert, RecordTypes.NOTA),
        DialogueTrigger.AlertIdle => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.AlertIdle, RecordTypes.ALIL),
        DialogueTrigger.AlertToCombat => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.AlertToCombat, RecordTypes.ALTC),
        DialogueTrigger.AlertToNormal => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.AlertToNormal, RecordTypes.ALTN),
        DialogueTrigger.LostIdle => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.LostIdle, RecordTypes.LOIL),
        DialogueTrigger.CombatToLost => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.CombatToLost, RecordTypes.COLO),
        DialogueTrigger.LostToCombat => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.LostToCombat, RecordTypes.LOTC),
        DialogueTrigger.LostToNormal => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.LostToNormal, RecordTypes.LOTN),
        DialogueTrigger.DetectFriendDie => (DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.DetectFriendDie, RecordTypes.DFDA),
        DialogueTrigger.ObserveCombat => (DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.ObserveCombat, RecordTypes.OBCO),
        DialogueTrigger.NoticeCorpse => (DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.NoticeCorpse, RecordTypes.NOTI),
        DialogueTrigger.PlayerShout => (DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.PlayerShout, RecordTypes.PCSH),
        DialogueTrigger.PlayerInIronSights => (DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.PlayerInIronSights, RecordTypes.PIRN),
        _ => (DialogTopic.CategoryEnum.Topic, DialogTopic.SubtypeEnum.Custom, RecordTypes.CUST),
    };

    /// <summary>The four-character subtype code written for a trigger (what the engine reads).</summary>
    public static string SubtypeCode(DialogueTrigger trigger) => Shape(trigger).Item3.Type;

    /// <summary>
    /// Random lets the engine pick between alternative lines instead of always using the first.
    /// A player topic also ends the conversation, matching how shipped followers behave — unless
    /// it leads on to follow-up topics, because Goodbye would close the menu before they show.
    /// </summary>
    private static DialogResponses.Flag InfoFlags(DialogueTrigger t, bool hasFollowUps) =>
        t == DialogueTrigger.PlayerTopic && !hasFollowUps
            ? DialogResponses.Flag.Random | DialogResponses.Flag.Goodbye
            : DialogResponses.Flag.Random;

    private static class RecordTypes
    {
        public static readonly RecordType HELO = new("HELO");
        public static readonly RecordType GBYE = new("GBYE");
        public static readonly RecordType IDLE = new("IDLE");
        public static readonly RecordType CUST = new("CUST");
        public static readonly RecordType NOTC = new("NOTC");
        public static readonly RecordType COTN = new("COTN");
        public static readonly RecordType TAUT = new("TAUT");
        public static readonly RecordType ATCK = new("ATCK");
        public static readonly RecordType POAT = new("POAT");
        public static readonly RecordType BLOC = new("BLOC");
        /// <summary>Note the trailing underscore — the code really is "HIT_".</summary>
        public static readonly RecordType HIT = new("HIT_");
        public static readonly RecordType BLED = new("BLED");
        public static readonly RecordType DETH = new("DETH");
        public static readonly RecordType FLEE = new("FLEE");
        public static readonly RecordType BASH = new("BASH");
        public static readonly RecordType NOTA = new("NOTA");
        public static readonly RecordType ALIL = new("ALIL");
        public static readonly RecordType ALTC = new("ALTC");
        public static readonly RecordType ALTN = new("ALTN");
        public static readonly RecordType LOIL = new("LOIL");
        public static readonly RecordType COLO = new("COLO");
        public static readonly RecordType LOTC = new("LOTC");
        public static readonly RecordType LOTN = new("LOTN");
        public static readonly RecordType DFDA = new("DFDA");
        public static readonly RecordType OBCO = new("OBCO");
        public static readonly RecordType NOTI = new("NOTI");
        public static readonly RecordType PCSH = new("PCSH");
        public static readonly RecordType PIRN = new("PIRN");
    }
}

file static class Fluent
{
    /// <summary>Small helper so a condition's parameters can be set inline in an initializer.</summary>
    public static T Also<T>(this T value, Action<T> configure)
    {
        configure(value);
        return value;
    }
}
