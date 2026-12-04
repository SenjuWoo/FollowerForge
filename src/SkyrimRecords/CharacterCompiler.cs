using System.Text;
using FollowerForge.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Serilog;

namespace FollowerForge.SkyrimRecords;

/// <summary>
/// The records behind her character depth: the affinity faction, the list of places she has
/// been with you, the commentary quest that carries the FF_Commentary script, and her journal.
///
/// Every one of these is optional and emitted only when the profile asks for it, so a follower
/// without commentary, affinity, evolution or a transformation still carries no script at all.
///
/// Allocation happens BEFORE the dialogue records, in a fixed order (faction, list, quest,
/// journal). That way adding or removing a dialogue line never moves these FormIDs — and the
/// faction and the quest are exactly what a save file holds on to (her affinity rank, the
/// script's state). Topic properties are filled in afterwards by <see cref="AttachTopics"/>.
/// </summary>
public sealed class CharacterCompiler(ILogger log)
{
    /// <summary>Must match the compiled FF_Commentary.pex shipped alongside the app.</summary>
    public const string ScriptName = "FF_Commentary";

    /// <summary>Alias IDs the script relies on: the player alias forwards events to alias 0.</summary>
    public const int FollowerAliasId = 0;
    public const int PlayerAliasId = 1;

    /// <summary>Script property that receives the topic for each event.</summary>
    public static string TopicProperty(CommentaryEvent evt) => "Topic" + evt;

    public sealed record CharacterResult(
        FormKey? AffinityFaction,
        FormKey? VisitedLocations,
        FormKey? CommentaryQuest,
        FormKey? Journal);

    /// <summary>Returns null when the profile asks for none of these records (the default).</summary>
    public CharacterResult? Compile(SkyrimMod mod, Npc npc, FormKey followerRef, string prefix,
        FollowerProfile profile)
    {
        var affinity = profile.Affinity;
        var commentary = profile.Commentary;
        var needsFaction = affinity.Enabled || UsesAffinity(profile);
        var needsScript = affinity.Enabled || commentary.HasContent;
        // The runtime list is only read for first-visit lines and the discovery bonus.
        var needsVisited = needsScript
            && (commentary.Lines.Any(l => l.Event == CommentaryEvent.LocationDiscoveredFirstTime)
                || (affinity.Enabled && affinity.PerLocationDiscovered > 0));
        var needsJournal = profile.Character.WantsJournal;
        if (!needsFaction && !needsScript && !needsJournal) return null;

        FormKey? factionKey = null;
        if (needsFaction)
        {
            var faction = new Faction(mod.GetNextFormKey(), VanillaForms.Release)
            {
                EditorID = $"{prefix}Affinity",
                FormVersion = 44,
            };
            mod.Factions.Add(faction);
            factionKey = faction.FormKey;
            // She must be a member from the start: a non-member reads as -1, so a line gated on
            // "affinity at least 0" would never play.
            npc.Factions.Add(new RankPlacement
            {
                Faction = faction.FormKey.ToLink<IFactionGetter>(),
                Rank = (sbyte)affinity.EffectiveStart,
            });
        }

        FormKey? visitedKey = null;
        if (needsVisited)
        {
            // Empty in the plugin; the script adds each location at runtime and the save keeps it.
            var list = new FormList(mod.GetNextFormKey(), VanillaForms.Release)
            {
                EditorID = $"{prefix}Visited",
                FormVersion = 44,
            };
            mod.FormLists.Add(list);
            visitedKey = list.FormKey;
        }

        FormKey? questKey = null;
        if (needsScript)
            questKey = BuildCommentaryQuest(mod, followerRef, prefix, profile, factionKey, visitedKey);

        FormKey? journalKey = null;
        if (needsJournal)
            journalKey = BuildJournal(mod, npc, prefix, profile);

        log.Information("Character: affinity {Affinity}, commentary {Commentary}, journal {Journal}",
            factionKey is not null, questKey is not null, journalKey is not null);
        return new CharacterResult(factionKey, visitedKey, questKey, journalKey);
    }

    /// <summary>True when any dialogue or commentary line reads her affinity.</summary>
    public static bool UsesAffinity(FollowerProfile profile) =>
        profile.Dialogue.Lines.Any(l => l.Context.UsesAffinity)
        || profile.Commentary.Lines.Any(l => l.Context.UsesAffinity);

    /// <summary>
    /// A start-game-enabled quest with two forced reference aliases, the same script on each.
    ///
    /// The shape mirrors Skyrim.esm: JailQuest forces its Player alias to PlayerRef (000014) with
    /// no alias flags, and its VMAD attaches an alias script by naming the quest itself plus the
    /// alias ID. A dedicated quest rather than the dialogue quest because aliases fill only when
    /// a quest starts: added to a dialogue quest already running in someone's save, they would
    /// stay empty forever. A new quest is started by the SEQ file like the dialogue quest is.
    /// </summary>
    private static FormKey BuildCommentaryQuest(SkyrimMod mod, FormKey followerRef, string prefix,
        FollowerProfile profile, FormKey? affinityFaction, FormKey? visited)
    {
        var quest = new Quest(mod.GetNextFormKey(), VanillaForms.Release)
        {
            EditorID = $"{prefix}Commentary",
            FormVersion = 44,
            // Same as the dialogue quest: StartGameEnabled plus the bit every CK quest carries.
            Flags = (Quest.Flag)0x0011,
            Priority = 0,
            Type = Quest.TypeEnum.None,
            VirtualMachineAdapter = new QuestAdapter(),
        };
        quest.Aliases.Add(new QuestAlias
        {
            ID = FollowerAliasId,
            Type = QuestAlias.TypeEnum.Reference,
            Name = "Follower",
            ForcedReference = new FormLinkNullable<IPlacedGetter>(followerRef),
        });
        quest.Aliases.Add(new QuestAlias
        {
            ID = PlayerAliasId,
            Type = QuestAlias.TypeEnum.Reference,
            Name = "Player",
            ForcedReference = new FormLinkNullable<IPlacedGetter>(VanillaForms.PlayerRef),
        });
        quest.NextAliasID = 2;

        var commentary = profile.Commentary;
        var affinity = profile.Affinity;
        var follower = new ScriptEntry { Name = ScriptName, Flags = ScriptEntry.Flag.Local };
        follower.Properties.Add(Int("Role", 0));
        follower.Properties.Add(Obj("Follower", followerRef));
        follower.Properties.Add(Obj("FollowerFaction", VanillaForms.CurrentFollowerFaction));
        if (affinityFaction is { } faction) follower.Properties.Add(Obj("AffinityFaction", faction));
        if (visited is { } list) follower.Properties.Add(Obj("VisitedLocations", list));
        follower.Properties.Add(Int("AmbientMinutes", Math.Clamp(commentary.AmbientIntervalMinutes, 10, 24 * 60)));
        follower.Properties.Add(Int("CooldownSeconds", Math.Max(0, commentary.CooldownSeconds)));
        follower.Properties.Add(Int("LowHealthPercent", Math.Clamp(commentary.PlayerLowHealthPercent, 1, 99)));
        follower.Properties.Add(Int("MaxDistance", Math.Max(0, commentary.MaxDistance)));
        follower.Properties.Add(Bool("AffinityEnabled", affinity.Enabled));
        if (affinity.Enabled)
        {
            follower.Properties.Add(Int("AffinityMax", affinity.EffectiveMax));
            follower.Properties.Add(Int("GainCombatWon", Math.Max(0, affinity.PerCombatWon)));
            follower.Properties.Add(Int("GainDay", Math.Max(0, affinity.PerDayTogether)));
            follower.Properties.Add(Int("GainLevelUp", Math.Max(0, affinity.PerLevelUp)));
            follower.Properties.Add(Int("GainDiscovery", Math.Max(0, affinity.PerLocationDiscovered)));
            var thresholds = affinity.Thresholds
                .Select(t => Math.Clamp(t.Rank, 0, affinity.EffectiveMax))
                .Where(r => r > 0)
                .Distinct()
                .Order()
                .ToList();
            if (thresholds.Count > 0)
                follower.Properties.Add(new ScriptIntListProperty
                {
                    Name = "Thresholds",
                    Data = new ExtendedList<int>(thresholds),
                });
        }

        var player = new ScriptEntry { Name = ScriptName, Flags = ScriptEntry.Flag.Local };
        player.Properties.Add(Int("Role", 1));

        var adapter = (QuestAdapter)quest.VirtualMachineAdapter!;
        adapter.Aliases.Add(AliasScript(quest.FormKey, FollowerAliasId, follower));
        adapter.Aliases.Add(AliasScript(quest.FormKey, PlayerAliasId, player));
        mod.Quests.Add(quest);
        return quest.FormKey;
    }

    /// <summary>
    /// Points the follower alias script at the topic for each event that has lines. Events with
    /// no lines get no property at all, which the script reads as None and skips.
    /// </summary>
    public static void AttachTopics(SkyrimMod mod, CharacterResult character,
        IReadOnlyDictionary<CommentaryEvent, FormKey> topics)
    {
        if (character.CommentaryQuest is not { } questKey || topics.Count == 0) return;
        var quest = mod.Quests.First(q => q.FormKey == questKey);
        var follower = ((QuestAdapter)quest.VirtualMachineAdapter!).Aliases
            .First(a => a.Property.Alias == FollowerAliasId).Scripts.First();
        foreach (var (evt, topic) in topics.OrderBy(t => t.Key))
            follower.Properties.Add(Obj(TopicProperty(evt), topic));
    }

    private static QuestFragmentAlias AliasScript(FormKey quest, int aliasId, ScriptEntry script)
    {
        var alias = new QuestFragmentAlias
        {
            Property = new ScriptObjectProperty
            {
                Object = new FormLink<ISkyrimMajorRecordGetter>(quest),
                Alias = (short)aliasId,
            },
        };
        alias.Scripts.Add(script);
        return alias;
    }

    /// <summary>
    /// Her journal: a plain book in her inventory, written from her summary, story, traits, likes
    /// and dislikes. Her secret is never printed.
    ///
    /// Text conventions mirror Skyrim.esm's journals: the whole text inside
    /// &lt;font face='$HandwrittenFont'&gt; (TG03HamelynsJournal), bold headings and [pagebreak]
    /// between sections (dunPOIReachLoversJournal).
    /// </summary>
    private static FormKey BuildJournal(SkyrimMod mod, Npc npc, string prefix, FollowerProfile profile)
    {
        var book = new Book(mod.GetNextFormKey(), VanillaForms.Release)
        {
            EditorID = $"{prefix}Journal",
            FormVersion = 44,
            Name = JournalTitle(profile.Name),
            BookText = JournalText(profile.Character),
            ObjectBounds = new ObjectBounds
            {
                First = new P3Int16(-6, -9, 0),
                Second = new P3Int16(6, 8, 1),
            },
            Model = new Model { File = VanillaForms.JournalModel },
            Type = Book.BookType.BookOrTome,
            Teaches = new BookTeachesNothing(),
            Value = 5,
            Weight = 1,
            Keywords = [VanillaForms.VendorItemBookKeyword.ToLink<IKeywordGetter>()],
        };
        book.InventoryArt.SetTo(VanillaForms.HighPolyJournal);
        book.PickUpSound.SetTo(VanillaForms.ItmNoteUpSound);
        mod.Books.Add(book);

        npc.Items ??= [];
        npc.Items.Add(new ContainerEntry
        {
            Item = new ContainerItem { Item = new FormLink<IItemGetter>(book.FormKey), Count = 1 },
        });
        return book.FormKey;
    }

    public static string JournalTitle(string name) =>
        name.EndsWith('s') ? $"{name}' Journal" : $"{name}'s Journal";

    /// <summary>
    /// Builds the book text. Author text is HTML-escaped, because books are rendered as HTML
    /// and a stray "&lt;" would swallow the rest of the page; [pagebreak] is left alone so an
    /// author can still break pages by hand.
    /// </summary>
    public static string JournalText(CharacterSpec character)
    {
        var text = new StringBuilder();
        text.Append("<font face='$HandwrittenFont'>\n");
        if (!string.IsNullOrWhiteSpace(character.Summary))
            text.Append("<b>").Append(Escape(character.Summary.Trim())).Append("</b>\n\n");

        foreach (var paragraph in Paragraphs(character.Backstory))
            text.Append(Escape(paragraph)).Append("\n\n");

        AppendList(text, "Who I am", character.Traits);
        AppendList(text, "What I love", character.Likes);
        AppendList(text, "What I cannot stand", character.Dislikes);
        text.Append("</font>");
        return text.ToString().Replace("\n\n</font>", "\n</font>", StringComparison.Ordinal);
    }

    private static void AppendList(StringBuilder text, string heading, IReadOnlyList<string> items)
    {
        var clean = items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => Escape(i.Trim())).ToList();
        if (clean.Count == 0) return;
        text.Append("[pagebreak]\n<b>").Append(heading).Append("</b>\n");
        foreach (var item in clean) text.Append("- ").Append(item).Append('\n');
        text.Append('\n');
    }

    private static IEnumerable<string> Paragraphs(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Only the three characters that change HTML structure. A general HTML encoder would also
    /// turn accented letters into numeric entities, which nothing in Skyrim.esm's books uses.
    /// </summary>
    private static string Escape(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal);

    private static ScriptObjectProperty Obj(string name, FormKey key) =>
        new() { Name = name, Object = new FormLink<ISkyrimMajorRecordGetter>(key) };

    private static ScriptIntProperty Int(string name, int value) =>
        new() { Name = name, Data = value };

    private static ScriptBoolProperty Bool(string name, bool value) =>
        new() { Name = name, Data = value };
}
