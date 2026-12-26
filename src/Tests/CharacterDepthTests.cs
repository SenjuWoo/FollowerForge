using System.Security.Cryptography;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.SkyrimRecords;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// Character depth end to end: every test compiles a profile, writes the plugin to disk and reads
/// it back with Mutagen, so what is asserted is what the game would load — not the in-memory
/// objects the compiler happened to build.
/// </summary>
public sealed class CharacterDepthTests : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();
    private static readonly ModKey Skyrim = ModKey.FromFileName("Skyrim.esm");
    private static RecordRef Vanilla(uint id) => new(new FormKey(Skyrim, id).ToString());

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ff_character_" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _open = [];

    public CharacterDepthTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var d in _open) d.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static FollowerProfile Base(string name = "Test Follower") => new()
    {
        Name = name,
        PluginName = "FF_TestFollower.esp",
        EditorIdPrefix = "Test",
        Race = new RecordRef(VanillaForms.NordRace.ToString()),
        VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
        Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
        Placement = new PlacementSpec { Cell = new RecordRef(VanillaForms.WhiterunWorldPersistentCell.ToString()) },
    };

    private static FollowerCompiler.CompileResult Compile(FollowerProfile profile) =>
        new FollowerCompiler(Log).Compile(profile, location: null, voiceTypeEditorId: "FemaleEvenToned");

    private string Write(FollowerCompiler.CompileResult result, string? subdir = null)
    {
        var dir = subdir is null ? _dir : Directory.CreateDirectory(Path.Combine(_dir, subdir)).FullName;
        var path = Path.Combine(dir, result.Mod.ModKey.FileName);
        new PluginWriter(Log).Write(result.Mod, path);
        return path;
    }

    private ISkyrimModGetter Reopen(FollowerCompiler.CompileResult result)
    {
        var mod = SkyrimMod.CreateFromBinaryOverlay(Write(result), VanillaForms.Release);
        _open.Add(mod);
        return mod;
    }

    /// <summary>
    /// No validation errors. WORLDSPACE_OVERRIDE_BLANK is left out because it is about the test
    /// machine, not the profile: without Skyrim.esm loaded the Whiterun worldspace cannot be read.
    /// </summary>
    private static void AssertNoErrors(ValidationReport report)
    {
        var errors = report.Findings
            .Where(f => f.Severity == ValidationSeverity.Error && f.Code != "WORLDSPACE_OVERRIDE_BLANK")
            .Select(f => $"{f.Code}: {f.Message}");
        Assert.Empty(errors);
    }

    private static IDialogTopicGetter Topic(ISkyrimModGetter mod, string editorId) =>
        mod.DialogTopics.Single(t => t.EditorID == editorId);

    // ---------------------------------------------------------------- C1: subtypes

    public static TheoryData<DialogueTrigger, string, DialogTopic.CategoryEnum, DialogTopic.SubtypeEnum> NewSubtypes => new()
    {
        { DialogueTrigger.Flee, "FLEE", DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Flee },
        { DialogueTrigger.Bash, "BASH", DialogTopic.CategoryEnum.Combat, DialogTopic.SubtypeEnum.Bash },
        { DialogueTrigger.NormalToAlert, "NOTA", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.NormalToAlert },
        { DialogueTrigger.AlertIdle, "ALIL", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.AlertIdle },
        { DialogueTrigger.AlertToCombat, "ALTC", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.AlertToCombat },
        { DialogueTrigger.AlertToNormal, "ALTN", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.AlertToNormal },
        { DialogueTrigger.LostIdle, "LOIL", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.LostIdle },
        { DialogueTrigger.CombatToLost, "COLO", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.CombatToLost },
        { DialogueTrigger.LostToCombat, "LOTC", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.LostToCombat },
        { DialogueTrigger.LostToNormal, "LOTN", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.LostToNormal },
        { DialogueTrigger.DetectFriendDie, "DFDA", DialogTopic.CategoryEnum.Detection, DialogTopic.SubtypeEnum.DetectFriendDie },
        { DialogueTrigger.ObserveCombat, "OBCO", DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.ObserveCombat },
        { DialogueTrigger.NoticeCorpse, "NOTI", DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.NoticeCorpse },
        { DialogueTrigger.PlayerShout, "PCSH", DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.PlayerShout },
        { DialogueTrigger.PlayerInIronSights, "PIRN", DialogTopic.CategoryEnum.Misc, DialogTopic.SubtypeEnum.PlayerInIronSights },
    };

    /// <summary>Every trigger, against the DATA category Skyrim.esm stores for its code.</summary>
    [Theory]
    [InlineData(DialogueTrigger.EnteringCombat, 5, 59, "NOTC")]
    [InlineData(DialogueTrigger.LeavingCombat, 5, 61, "COTN")]
    [InlineData(DialogueTrigger.Hurt, 3, 29, "HIT_")]
    [InlineData(DialogueTrigger.Taunt, 3, 36, "TAUT")]
    [InlineData(DialogueTrigger.Hello, 7, 79, "HELO")]
    public void Dialogue_Trigger_WritesTheBytesSkyrimEsmStores(DialogueTrigger trigger, byte category, ushort number,
        string code)
    {
        var result = Compile(Base() with
        {
            Dialogue = new DialogueSpec { Lines = [new DialogueLine { Text = "Line.", Trigger = trigger }] },
        });
        var topic = Assert.Single(Reopen(result).DialogTopics);
        Assert.Equal(category, (byte)DialogTopic.CategoryFromSubtype(topic.Subtype)!.Value);

        // DATA: flags, category, subtype number. SNAM: the code.
        byte[] data = [(byte)topic.TopicFlags, category, (byte)number, (byte)(number >> 8)];
        byte[] expected = [.. "DATA"u8, 4, 0, .. data, .. "SNAM"u8, 4, 0, .. System.Text.Encoding.ASCII.GetBytes(code)];
        Assert.True(File.ReadAllBytes(Write(result, "bytes")).AsSpan().IndexOf(expected) >= 0, $"{trigger}: DATA/SNAM bytes not found");
    }

    [Theory]
    [MemberData(nameof(NewSubtypes))]
    public void Dialogue_NewTrigger_WritesTheCodeAndEnumPairTheCkWrites(DialogueTrigger trigger, string code,
        DialogTopic.CategoryEnum category, DialogTopic.SubtypeEnum subtype)
    {
        // Pairs from docs/DIALOGUE-SUBTYPES.md; the engine reads the four-character code.
        var mod = Reopen(Compile(Base() with
        {
            Dialogue = new DialogueSpec { Lines = [new DialogueLine { Text = "Line.", Trigger = trigger }] },
        }));

        var topic = Assert.Single(mod.DialogTopics);
        // Reading the file back takes the subtype from the four-character code alone.
        Assert.Equal(subtype, topic.Subtype);
        Assert.Equal(subtype, DialogTopic.SubtypeFromMarker(new RecordType(code)));
        Assert.Equal(category, DialogTopic.CategoryFromSubtype(topic.Subtype));
        Assert.Equal(code, DialogueCompiler.SubtypeCode(trigger));
        // Unprompted lines need no branch: only a player topic is put in the menu.
        Assert.Empty(mod.DialogBranches);
    }

    // ---------------------------------------------------------------- C1: conditions

    [Fact]
    public void Dialogue_EveryContextField_BecomesItsCondition_AndCombinesWithAnd()
    {
        var mod = Reopen(Compile(Base() with
        {
            Affinity = new AffinitySpec { Enabled = true },
            Dialogue = new DialogueSpec
            {
                Lines =
                [
                    new DialogueLine
                    {
                        Text = "Everything at once.",
                        Trigger = DialogueTrigger.Idle,
                        Context = new LineContext
                        {
                            Location = Vanilla(0x018A58),            // RiftenLocation
                            Interior = false,
                            Weather = WeatherKind.Rain,
                            PlayerSneaking = true,
                            PlayerWeaponDrawn = true,
                            PlayerHealthBelowPercent = 30,
                            FollowerHealthBelowPercent = 40,
                            InCombat = false,
                            MinAffinity = 25,
                            MaxAffinity = 80,
                            QuestCompleted = Vanilla(0x0D0800),      // MQ103
                            QuestStageDone = new QuestStageRef { Quest = Vanilla(0x02610C), Stage = 160 }, // MQ104
                            PlayerRace = Vanilla(0x013745),          // KhajiitRace
                            PlayerIsFemale = true,
                            RelationshipRankAtLeast = RelationshipRank.Friend,
                            IsFollowing = true,
                            ChancePercent = 25,
                            OncePerGame = true,
                            CooldownHours = 6,
                        },
                    },
                ],
            },
        }));

        var faction = mod.Factions.Single(f => f.EditorID == "FF_Test_Affinity").FormKey;
        var info = mod.DialogTopics.Single().Responses.Single();
        var c = info.Conditions;
        Assert.All(c, x => Assert.False(x.Flags.HasFlag(Condition.Flag.OR)));
        float Value(int i) => ((IConditionFloatGetter)c[i]).ComparisonValue;

        var i = 0;
        Assert.Equal(new FormKey(Skyrim, 0x018A58), Assert.IsAssignableFrom<IGetInCurrentLocConditionDataGetter>(c[i].Data).Location.Link.FormKey);
        Assert.Equal(1, Value(i++));
        Assert.IsAssignableFrom<IIsInInteriorConditionDataGetter>(c[i].Data); Assert.Equal(0, Value(i++));
        Assert.IsAssignableFrom<IIsRainingConditionDataGetter>(c[i].Data); Assert.Equal(1, Value(i++));

        // Questions about the player run on the PlayerRef reference, as vanilla does.
        var sneak = Assert.IsAssignableFrom<IIsSneakingConditionDataGetter>(c[i].Data);
        Assert.Equal(Condition.RunOnType.Reference, sneak.RunOnType);
        Assert.Equal(VanillaForms.PlayerRef, sneak.Reference.FormKey);
        Assert.Equal(1, Value(i++));
        Assert.IsAssignableFrom<IIsWeaponOutConditionDataGetter>(c[i].Data);
        Assert.Equal(CompareOperator.GreaterThanOrEqualTo, c[i].CompareOperator); Assert.Equal(1, Value(i++));

        var playerHealth = Assert.IsAssignableFrom<IGetActorValuePercentConditionDataGetter>(c[i].Data);
        Assert.Equal(Condition.RunOnType.Reference, playerHealth.RunOnType);
        Assert.Equal(ActorValue.Health, playerHealth.ActorValue);
        Assert.Equal(CompareOperator.LessThan, c[i].CompareOperator);
        Assert.Equal(0.30f, Value(i++), 3);   // a 0-1 fraction, not a percentage
        var ownHealth = Assert.IsAssignableFrom<IGetActorValuePercentConditionDataGetter>(c[i].Data);
        Assert.Equal(Condition.RunOnType.Subject, ownHealth.RunOnType);
        Assert.Equal(0.40f, Value(i++), 3);
        Assert.IsAssignableFrom<IIsInCombatConditionDataGetter>(c[i].Data); Assert.Equal(0, Value(i++));

        Assert.Equal(faction, Assert.IsAssignableFrom<IGetFactionRankConditionDataGetter>(c[i].Data).Faction.Link.FormKey);
        Assert.Equal(CompareOperator.GreaterThanOrEqualTo, c[i].CompareOperator); Assert.Equal(25, Value(i++));
        Assert.Equal(faction, Assert.IsAssignableFrom<IGetFactionRankConditionDataGetter>(c[i].Data).Faction.Link.FormKey);
        Assert.Equal(CompareOperator.LessThanOrEqualTo, c[i].CompareOperator); Assert.Equal(80, Value(i++));

        Assert.Equal(new FormKey(Skyrim, 0x0D0800), Assert.IsAssignableFrom<IGetQuestCompletedConditionDataGetter>(c[i++].Data).Quest.Link.FormKey);
        var stage = Assert.IsAssignableFrom<IGetStageDoneConditionDataGetter>(c[i++].Data);
        Assert.Equal(new FormKey(Skyrim, 0x02610C), stage.Quest.Link.FormKey);
        Assert.Equal(160, stage.Stage);
        Assert.Equal(new FormKey(Skyrim, 0x013745), Assert.IsAssignableFrom<IGetPCIsRaceConditionDataGetter>(c[i++].Data).Race.Link.FormKey);
        Assert.Equal("Female", Assert.IsAssignableFrom<IGetPCIsSexConditionDataGetter>(c[i++].Data).MaleFemaleGender.ToString());

        var rank = Assert.IsAssignableFrom<IGetRelationshipRankConditionDataGetter>(c[i].Data);
        Assert.Equal(VanillaForms.PlayerRef, rank.TargetNpc.Link.FormKey);
        Assert.Equal(CompareOperator.GreaterThanOrEqualTo, c[i].CompareOperator);
        Assert.Equal(1, Value(i++));   // Friend is 1 in the game's 4 Lover .. -4 Archnemesis scale

        Assert.Equal(VanillaForms.CurrentFollowerFaction, Assert.IsAssignableFrom<IGetFactionRankConditionDataGetter>(c[i].Data).Faction.Link.FormKey);
        Assert.Equal(0, Value(i++));
        Assert.IsAssignableFrom<IGetRandomPercentConditionDataGetter>(c[i].Data);
        Assert.Equal(CompareOperator.LessThan, c[i].CompareOperator); Assert.Equal(25, Value(i++));
        Assert.Equal(i, c.Count);

        Assert.True(info.Flags!.Flags.HasFlag(DialogResponses.Flag.SayOnce));
        Assert.InRange(info.Flags.ResetHours, 5.99f, 6.01f);   // stored with a little rounding
    }

    [Theory]
    [InlineData(RelationshipRank.Lover, 4)]
    [InlineData(RelationshipRank.Friend, 1)]
    [InlineData(RelationshipRank.Acquaintance, 0)]
    [InlineData(RelationshipRank.Archnemesis, -4)]
    public void Dialogue_RelationshipRank_MapsToTheGamesScale(RelationshipRank rank, int expected) =>
        Assert.Equal(expected, DialogueCompiler.RelationshipValue(rank));

    [Fact]
    public void Dialogue_DawnAndDusk_AreClosedRanges_WithoutOr()
    {
        var mod = Reopen(Compile(Base() with
        {
            Dialogue = new DialogueSpec
            {
                Lines =
                [
                    new DialogueLine { Text = "Morning.", Trigger = DialogueTrigger.Idle, Context = new LineContext { Time = Domain.TimeOfDay.Dawn } },
                    new DialogueLine { Text = "Evening.", Trigger = DialogueTrigger.Idle, Context = new LineContext { Time = Domain.TimeOfDay.Dusk } },
                ],
            },
        }));
        var infos = mod.DialogTopics.Single().Responses;
        Assert.Equal([5f, 8f], infos[0].Conditions.Select(x => ((IConditionFloatGetter)x).ComparisonValue));
        Assert.Equal([18f, 21f], infos[1].Conditions.Select(x => ((IConditionFloatGetter)x).ComparisonValue));
        Assert.All(infos.SelectMany(x => x.Conditions), x => Assert.False(x.Flags.HasFlag(Condition.Flag.OR)));
    }

    // ---------------------------------------------------------------- C1: trees

    private static FollowerProfile Tree() => Base() with
    {
        Dialogue = new DialogueSpec
        {
            Lines =
            [
                new DialogueLine
                {
                    Id = "about", Trigger = DialogueTrigger.PlayerTopic, Prompt = "Tell me about yourself.",
                    FollowUps = ["war", "home"],
                    Responses = [new ResponseLine { Text = "Not much to tell." }, new ResponseLine { Text = "Ask me something real." }],
                },
                new DialogueLine { Id = "war", Trigger = DialogueTrigger.PlayerTopic, Prompt = "The war?", Text = "Paid work." },
                new DialogueLine { Id = "home", Trigger = DialogueTrigger.PlayerTopic, Prompt = "Home?", Text = "Riften.", FollowUps = ["war"] },
                new DialogueLine { Trigger = DialogueTrigger.Hello, Text = "Ask me about the cave.", FollowUps = ["cave"] },
                new DialogueLine { Id = "cave", Trigger = DialogueTrigger.PlayerTopic, Prompt = "The cave?", Text = "Don't." },
            ],
        },
    };

    [Fact]
    public void Dialogue_FollowUps_LinkTheInfo_ShareTheBranch_AndKeepTheMenuOpen()
    {
        var result = Compile(Tree());
        var mod = Reopen(result);
        var topics = mod.DialogTopics.ToDictionary(t => t.Name?.String ?? t.EditorID!);

        var about = topics["Tell me about yourself."];
        var war = topics["The war?"];
        var home = topics["Home?"];
        var cave = topics["The cave?"];

        var aboutInfo = about.Responses.Single();
        // In the order the author listed them, which is the order the prompts appear in.
        Assert.Equal([war.FormKey, home.FormKey], aboutInfo.LinkTo.Select(l => l.FormKey));
        Assert.Equal([war.FormKey], home.Responses.Single().LinkTo.Select(l => l.FormKey));
        // Goodbye on a line with follow-ups would close the menu before they could show.
        Assert.False(aboutInfo.Flags!.Flags.HasFlag(DialogResponses.Flag.Goodbye));
        Assert.True(war.Responses.Single().Flags!.Flags.HasFlag(DialogResponses.Flag.Goodbye));

        var branches = mod.DialogBranches.ToDictionary(b => b.FormKey);
        var top = branches[about.Branch.FormKey];
        Assert.True(top.Flags!.Value.HasFlag(DialogBranch.Flag.TopLevel));
        Assert.Equal(about.FormKey, top.StartingTopic.FormKey);
        // Follow-ups live in the branch of the conversation that reaches them, not in the menu.
        Assert.Equal(top.FormKey, war.Branch.FormKey);
        Assert.Equal(top.FormKey, home.Branch.FormKey);

        // Reached only from a greeting: a branch of its own that is not top-level.
        var caveBranch = branches[cave.Branch.FormKey];
        Assert.False(caveBranch.Flags?.HasFlag(DialogBranch.Flag.TopLevel) ?? false);
        Assert.Equal(cave.FormKey, caveBranch.StartingTopic.FormKey);
        var hello = mod.DialogTopics.Single(t => t.Subtype == DialogTopic.SubtypeEnum.Hello).Responses.Single();
        Assert.Equal([cave.FormKey], hello.LinkTo.Select(l => l.FormKey));

        var report = new ValidationReport();
        FollowerValidator.Validate(result, Tree(), report);
        AssertNoErrors(report);
    }

    [Fact]
    public void Dialogue_MultiResponseLine_IsOneInfo_WithOneVoiceFilePerResponse()
    {
        var result = Compile(Tree());
        var mod = Reopen(result);

        var info = mod.DialogTopics.Single(t => t.Name?.String == "Tell me about yourself.").Responses.Single();
        Assert.Equal([1, 2], info.Responses.Select(r => (int)r.ResponseNumber));
        Assert.Equal(["Not much to tell.", "Ask me something real."], info.Responses.Select(r => r.Text.String));

        var planned = result.Dialogue!.Lines.Where(l => l.Info == info.FormKey).ToList();
        Assert.Equal(2, planned.Count);
        Assert.EndsWith("_1.fuz", planned[0].VoiceRelativePath);
        Assert.EndsWith("_2.fuz", planned[1].VoiceRelativePath);
        Assert.Equal(planned[0].VoiceRelativePath[..^6], planned[1].VoiceRelativePath[..^6]);
    }

    [Fact]
    public void Dialogue_Lint_FlagsUnknownIds_UnreachableFollowUps_MissingPrompts_AndLongText()
    {
        var profile = Base() with
        {
            Dialogue = new DialogueSpec
            {
                Lines =
                [
                    new DialogueLine { Trigger = DialogueTrigger.PlayerTopic, Prompt = "Start", Text = "Hi.", FollowUps = ["nowhere"] },
                    // a and b only reach each other, and nothing starts either of them.
                    new DialogueLine { Id = "a", Trigger = DialogueTrigger.PlayerTopic, Prompt = "A", Text = "A.", FollowUps = ["b"] },
                    new DialogueLine { Id = "b", Trigger = DialogueTrigger.PlayerTopic, Prompt = "B", Text = "B.", FollowUps = ["a"] },
                    new DialogueLine { Trigger = DialogueTrigger.PlayerTopic, Text = "No prompt." },
                    new DialogueLine { Trigger = DialogueTrigger.Idle, Text = new string('x', 151), FollowUps = ["missing"] },
                ],
            },
        };
        var report = new ValidationReport();
        CharacterValidator.Lint(profile, report);
        var codes = report.Findings.Select(f => f.Code).ToList();

        Assert.Single(codes, c => c == "DIALOGUE_FOLLOWUP_OUTSIDE_CONVERSATION");
        Assert.Contains("DIALOGUE_FOLLOWUP_UNKNOWN", codes);
        Assert.Equal(2, codes.Count(c => c == "DIALOGUE_FOLLOWUP_UNREACHABLE"));
        Assert.Contains("DIALOGUE_TOPIC_NO_PROMPT", codes);
        Assert.Contains("DIALOGUE_TEXT_TOO_LONG", codes);
        Assert.All(report.Findings, f => Assert.Equal(ValidationSeverity.Warning, f.Severity));
    }

    // ---------------------------------------------------------------- C2: commentary + affinity

    private static FollowerProfile Commentating() => Base() with
    {
        Commentary = new CommentarySpec
        {
            AmbientIntervalMinutes = 5,   // clamped up to 10
            Lines =
            [
                new CommentaryLine { Event = CommentaryEvent.CombatWon, Text = "That all of them?" },
                new CommentaryLine { Event = CommentaryEvent.CombatWon, Text = "Easy." },
                new CommentaryLine
                {
                    Event = CommentaryEvent.LocationEntered, Text = "An inn.",
                    Context = new LineContext { LocationKeyword = Vanilla(0x01CB87) },
                },
            ],
        },
    };

    [Fact]
    public void Commentary_IsAQuestWithTwoForcedAliases_AndOneTopicPerEvent()
    {
        var result = Compile(Commentating());
        var mod = Reopen(result);

        var quest = mod.Quests.Single(q => q.EditorID == "FF_Test_Commentary");
        Assert.Equal(0x11, (int)quest.Flags);
        Assert.Equal(2u, quest.NextAliasID);
        var aliases = quest.Aliases.ToDictionary(a => a.ID);
        Assert.Equal(result.PlacedFormKey, aliases[0].ForcedReference.FormKey);
        Assert.Equal(VanillaForms.PlayerRef, aliases[1].ForcedReference.FormKey);

        var vmad = Assert.IsAssignableFrom<IQuestAdapterGetter>(quest.VirtualMachineAdapter);
        Assert.Empty(vmad.Scripts);
        var scripts = vmad.Aliases.ToDictionary(a => (int)a.Property.Alias, a => a.Scripts.Single());
        Assert.All(vmad.Aliases, a => Assert.Equal(quest.FormKey, a.Property.Object.FormKey));
        Assert.All(scripts.Values, s => Assert.Equal(CharacterCompiler.ScriptName, s.Name));

        var follower = scripts[0].Properties.ToDictionary(p => p.Name);
        Assert.Equal(0, ((IScriptIntPropertyGetter)follower["Role"]).Data);
        Assert.Equal(1, ((IScriptIntPropertyGetter)scripts[1].Properties.Single(p => p.Name == "Role")).Data);
        Assert.Equal(result.PlacedFormKey, ((IScriptObjectPropertyGetter)follower["Follower"]).Object.FormKey);
        Assert.Equal(10, ((IScriptIntPropertyGetter)follower["AmbientMinutes"]).Data);
        Assert.False(((IScriptBoolPropertyGetter)follower["AffinityEnabled"]).Data);
        Assert.DoesNotContain("AffinityFaction", follower.Keys);
        Assert.DoesNotContain("VisitedLocations", follower.Keys);   // no first-visit lines, no discovery gain

        var combat = Topic(mod, "FF_Test_CmtCombatWon");
        var entered = Topic(mod, "FF_Test_CmtLocationEntered");
        Assert.Equal(combat.FormKey, ((IScriptObjectPropertyGetter)follower["TopicCombatWon"]).Object.FormKey);
        Assert.Equal(entered.FormKey, ((IScriptObjectPropertyGetter)follower["TopicLocationEntered"]).Object.FormKey);
        Assert.DoesNotContain("TopicAmbient", follower.Keys);

        foreach (var topic in new[] { combat, entered })
        {
            Assert.Equal(DialogTopic.SubtypeEnum.Custom, topic.Subtype);
            Assert.Null(topic.Name?.String);
            var branch = mod.DialogBranches.Single(b => b.FormKey == topic.Branch.FormKey);
            Assert.False(branch.Flags?.HasFlag(DialogBranch.Flag.TopLevel) ?? false);
            Assert.All(topic.Responses, r => Assert.True(r.Flags!.Flags.HasFlag(DialogResponses.Flag.Random)));
        }
        Assert.Equal(2, combat.Responses.Count);
        // The topics belong to the dialogue quest, whose GetIsID gate keeps them in her mouth.
        Assert.Equal(result.Dialogue!.Quest, combat.Quest.FormKey);
        Assert.Equal(3, result.Dialogue.Lines.Count(l => l.Event is not null));

        var report = new ValidationReport();
        FollowerValidator.Validate(result, Commentating(), report);
        AssertNoErrors(report);
    }

    [Fact]
    public void Commentary_AffinityOnly_AddsTheFactionMembership_AndTheScript_ButNoDialogue()
    {
        var profile = Base() with
        {
            Affinity = new AffinitySpec { Enabled = true, Start = 10, Max = 250 },
        };
        var result = Compile(profile);
        var mod = Reopen(result);

        var faction = mod.Factions.Single(f => f.EditorID == "FF_Test_Affinity");
        var membership = mod.Npcs.Single().Factions.Single(f => f.Faction.FormKey == faction.FormKey);
        Assert.Equal(10, membership.Rank);
        Assert.Empty(mod.DialogTopics);
        Assert.NotNull(mod.FormLists.SingleOrDefault(l => l.EditorID == "FF_Test_Visited"));   // discovery gain

        var quest = mod.Quests.Single(q => q.EditorID == "FF_Test_Commentary");
        var follower = ((IQuestAdapterGetter)quest.VirtualMachineAdapter!).Aliases
            .Single(a => a.Property.Alias == 0).Scripts.Single().Properties.ToDictionary(p => p.Name);
        Assert.True(((IScriptBoolPropertyGetter)follower["AffinityEnabled"]).Data);
        Assert.Equal(100, ((IScriptIntPropertyGetter)follower["AffinityMax"]).Data);   // capped
        Assert.Equal(faction.FormKey, ((IScriptObjectPropertyGetter)follower["AffinityFaction"]).Object.FormKey);
        Assert.Equal([25, 50, 80], ((IScriptIntListPropertyGetter)follower["Thresholds"]).Data);

        var report = new ValidationReport();
        FollowerValidator.Validate(result, profile, report);
        Assert.Contains(report.Findings, f => f.Code == "AFFINITY_MAX_CAPPED");
        AssertNoErrors(report);
    }

    [Fact]
    public void Commentary_AffinityLinesWithAffinityOff_StillGetTheFaction_ButNoScript()
    {
        // The faction alone makes MinAffinity readable; nothing raises it, which Lint reports.
        var profile = Base() with
        {
            Dialogue = new DialogueSpec
            {
                Lines = [new DialogueLine { Text = "Close friends.", Trigger = DialogueTrigger.Hello, Context = new LineContext { MinAffinity = 0 } }],
            },
        };
        var result = Compile(profile);
        var mod = Reopen(result);

        Assert.Single(mod.Factions, f => f.EditorID == "FF_Test_Affinity");
        Assert.DoesNotContain(mod.Quests, q => q.VirtualMachineAdapter is not null);
        var report = new ValidationReport();
        CharacterValidator.Lint(profile, report);
        Assert.Contains(report.Findings, f => f.Code == "AFFINITY_OFF_BUT_USED");
    }

    [Fact]
    public void Commentary_NoCharacterDepth_MeansNoScript_NoQuest_NoBookAndNoFaction()
    {
        // The safety property: a plain follower — even one with a summary and traits filled in —
        // gets no script at all.
        var result = Compile(Base() with
        {
            Character = new CharacterSpec { Summary = "Just a sword.", Traits = ["quiet"], Secret = "none" },
            Dialogue = new DialogueSpec { Lines = [new DialogueLine { Text = "Hello.", Trigger = DialogueTrigger.Hello }] },
        });
        var mod = Reopen(result);

        Assert.Null(result.Character);
        Assert.All(mod.Quests, q => Assert.Null(q.VirtualMachineAdapter));
        Assert.DoesNotContain(mod.Quests, q => q.EditorID == "FF_Test_Commentary");
        Assert.Empty(mod.Books);
        Assert.Empty(mod.FormLists);
        Assert.DoesNotContain(mod.Factions, f => f.EditorID == "FF_Test_Affinity");
        Assert.All(mod.Npcs, n => Assert.Null(n.VirtualMachineAdapter));
    }

    // ---------------------------------------------------------------- C3: journal

    [Fact]
    public void Book_Journal_IsInHerInventory_WithVanillaArt_AndNeverPrintsHerSecret()
    {
        var profile = Base("Agnis") with
        {
            Character = new CharacterSpec
            {
                Summary = "A sellsword <for hire> & proud.",
                Backstory = "First paragraph.\n\nSecond paragraph.",
                Traits = ["dry humour"],
                Likes = ["snow"],
                Dislikes = ["draugr"],
                Secret = "She once ran with bandits.",
            },
        };
        var result = Compile(profile);
        var mod = Reopen(result);

        var book = Assert.Single(mod.Books);
        Assert.Equal("FF_Test_Journal", book.EditorID);
        Assert.Equal("Agnis' Journal", book.Name?.String);
        Assert.Equal(VanillaForms.JournalModel, book.Model!.File.GivenPath);
        Assert.Equal(VanillaForms.HighPolyJournal, book.InventoryArt.FormKey);
        Assert.Equal(VanillaForms.ItmNoteUpSound, book.PickUpSound.FormKey);
        Assert.Contains(book.Keywords!, k => k.FormKey == VanillaForms.VendorItemBookKeyword);

        var entry = Assert.Single(mod.Npcs.Single().Items!, i => i.Item.Item.FormKey == book.FormKey);
        Assert.Equal(1, entry.Item.Count);

        var text = book.BookText.String!;
        Assert.StartsWith("<font face='$HandwrittenFont'>", text);
        Assert.Contains("<b>A sellsword &lt;for hire&gt; &amp; proud.</b>", text);
        Assert.Contains("Second paragraph.", text);
        Assert.Equal(3, text.Split("[pagebreak]").Length - 1);
        Assert.DoesNotContain("bandits", text);

        var report = new ValidationReport();
        FollowerValidator.Validate(result, profile, report);
        AssertNoErrors(report);
    }

    [Theory]
    [InlineData("Lydia", "Lydia's Journal")]
    [InlineData("Agnis", "Agnis' Journal")]
    public void Book_JournalTitle_UsesThePossessive(string name, string title) =>
        Assert.Equal(title, CharacterCompiler.JournalTitle(name));

    [Fact]
    public void Book_Journal_CanBeTurnedOff()
    {
        var mod = Reopen(Compile(Base() with
        {
            Character = new CharacterSpec { Backstory = "A story.", GiveJournal = false },
        }));
        Assert.Empty(mod.Books);
    }

    // ---------------------------------------------------------------- the worked example

    private static string ExamplePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "examples", "character-full.json");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("docs/examples/character-full.json not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void WorkedExample_LoadsCompilesAndValidates_WithTheDocumentedRecordCounts()
    {
        var profile = ProfileIo.Load(ExamplePath());
        var result = Compile(profile);
        var mod = Reopen(result);

        // Counted by hand from the JSON: 27 dialogue topics (one per trigger+prompt pair) plus 13
        // commentary events; 33 + 18 lines; 3 top-level menu branches plus 13 commentary branches
        // (the two follow-ups share the branch of "Tell me about yourself.").
        Assert.Equal(40, mod.DialogTopics.Count);
        Assert.Equal(13, mod.DialogTopics.Count(t => t.EditorID!.StartsWith("FF_Hjalla_Cmt", StringComparison.Ordinal)));
        Assert.Equal(51, mod.DialogTopics.Sum(t => t.Responses.Count));
        Assert.Equal(16, mod.DialogBranches.Count);
        Assert.Equal(3, mod.DialogBranches.Count(b => b.Flags?.HasFlag(DialogBranch.Flag.TopLevel) == true));
        Assert.Equal(53, result.Dialogue!.Lines.Count);   // two lines have two responses each
        Assert.Equal(2, mod.Quests.Count);
        Assert.Single(mod.Factions, f => f.EditorID == "FF_Hjalla_Affinity");
        Assert.Single(mod.FormLists, l => l.EditorID == "FF_Hjalla_Visited");
        Assert.Single(mod.Books, b => b.EditorID == "FF_Hjalla_Journal");

        var follower = ((IQuestAdapterGetter)mod.Quests.Single(q => q.EditorID == "FF_Hjalla_Commentary").VirtualMachineAdapter!)
            .Aliases.Single(a => a.Property.Alias == 0).Scripts.Single();
        Assert.Equal(13, follower.Properties.Count(p => p.Name.StartsWith("Topic", StringComparison.Ordinal)));

        var report = new ValidationReport();
        FollowerValidator.Validate(result, profile, report);
        AssertNoErrors(report);
        Assert.DoesNotContain(report.Findings, f => f.Code.StartsWith("DIALOGUE_", StringComparison.Ordinal)
                                                    || f.Code.StartsWith("AFFINITY_", StringComparison.Ordinal));
    }

    [Fact]
    public void WorkedExample_BuildsByteIdenticalTwice()
    {
        var profile = ProfileIo.Load(ExamplePath());
        var first = SHA256.HashData(File.ReadAllBytes(Write(Compile(profile), "a")));
        var second = SHA256.HashData(File.ReadAllBytes(Write(Compile(profile), "b")));
        Assert.Equal(first, second);
    }
}

/// <summary>
/// Record facts the character-depth code relies on, read from the installed Skyrim.esm. Prints
/// NOT RUN and passes when no game install is found.
/// </summary>
public sealed class CharacterDepthSkyrimFactsTests(ITestOutputHelper output)
{
    [Fact]
    public void NewSubtypeCodes_AndJournalForms_ExistInSkyrimEsm()
    {
        var esm = ModManagers.GameRootResolver.Find() is { } root ? Path.Combine(root, "Data", "Skyrim.esm") : null;
        if (esm is null || !File.Exists(esm))
        {
            output.WriteLine("NOT RUN: no Skyrim.esm found");
            return;
        }

        using var mod = SkyrimMod.CreateFromBinaryOverlay(esm, VanillaForms.Release);
        var subtypes = mod.DialogTopics.Select(t => t.Subtype).ToHashSet();
        var added = Enum.GetValues<DialogueTrigger>().Where(t => t >= DialogueTrigger.Flee).ToList();
        foreach (var code in added.Select(DialogueCompiler.SubtypeCode))
            Assert.True(DialogTopic.SubtypeFromMarker(new RecordType(code)) is { } subtype && subtypes.Contains(subtype),
                $"Skyrim.esm has no DIAL with subtype code {code}");

        var byKey = new Dictionary<FormKey, string?>
        {
            [VanillaForms.HighPolyJournal] = "HighPolyJournal",
            [VanillaForms.VendorItemBookKeyword] = "VendorItemBook",
            [VanillaForms.ItmNoteUpSound] = "ITMNoteUp",
        };
        var found = mod.EnumerateMajorRecords().Where(r => byKey.ContainsKey(r.FormKey))
            .ToDictionary(r => r.FormKey, r => r.EditorID);
        foreach (var (key, editorId) in byKey)
            Assert.Equal(editorId, found.GetValueOrDefault(key));

        var journal = mod.Books.Single(b => b.EditorID == "TG03HamelynsJournal");
        Assert.Equal(VanillaForms.JournalModel, journal.Model!.File.GivenPath);
        output.WriteLine($"checked {added.Count} subtype codes and 3 journal forms");
    }
}
