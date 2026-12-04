using FollowerForge.Domain;

namespace FollowerForge.BuildPipeline;

/// <summary>The starting kits <see cref="CharacterTemplates.New"/> offers.</summary>
public enum CharacterArchetype { Warrior, Archer, Mage, Rogue, Healer, Spellsword }

/// <summary>
/// Complete, buildable starter profiles on vanilla Skyrim.esm records, so a person or an AI agent
/// begins from a file that already validates and edits it, instead of assembling one from memory.
///
/// Every FormKey below was read from a real Skyrim.esm catalogue (EditorID in the comment); none
/// is recalled. The placement is The Bannered Mare with coordinates taken from the location
/// library, so the template needs no library of its own.
/// </summary>
public static class CharacterTemplates
{
    private static RecordRef K(string id, int count = 1) => new($"{id}:Skyrim.esm", count);

    // Shared vanilla records.
    private static readonly RecordRef NordRace = K("013746");          // NordRace
    private static readonly RecordRef FemaleEvenToned = K("013ADD");   // FemaleEvenToned
    private static readonly RecordRef MaleEvenToned = K("013AD2");     // MaleEvenToned
    private static readonly RecordRef BanneredMare = K("01605E");      // WhiterunBanneredMare (interior)

    /// <summary>The profile `sample-profile` has always written; kept byte-for-byte.</summary>
    public static FollowerProfile Sample() => new()
    {
        Name = "Aria Forge",
        PluginName = "FF_AriaForge.esp",
        Race = new RecordRef("013746:Skyrim.esm"),        // NordRace
        Female = true,
        VoiceType = new RecordRef("013ADD:Skyrim.esm"),   // FemaleEvenToned
        Class = new RecordRef("013176:Skyrim.esm"),       // CombatWarrior1H
        Outfit = new RecordRef("01DC10:Skyrim.esm"),      // FarmClothesOutfit
        Placement = new PlacementSpec { Cell = new RecordRef("01A270:Skyrim.esm") }, // Whiterun exterior
        Ai = new AiValues { Aggression = 0, Confidence = 3, Assistance = 2, Morality = 0, Energy = 50 },
        Level = new LevelScaling { ScaleWithPlayer = true, PlayerLevelMult = 1.0, MinLevel = 6, MaxLevel = 0 },
        Protected = true,
    };

    /// <summary>"FF_" plus the letters and digits of the name: "Lydia the Bold" → "FF_LydiatheBold.esp".</summary>
    public static string PluginNameFor(string name)
    {
        var core = new string(name.Where(char.IsAsciiLetterOrDigit).ToArray());
        return $"FF_{(core.Length == 0 ? "Follower" : core)}.esp";
    }

    public static bool TryParseArchetype(string? text, out CharacterArchetype archetype)
    {
        archetype = CharacterArchetype.Warrior;
        return string.IsNullOrWhiteSpace(text) || Enum.TryParse(text.Trim(), ignoreCase: true, out archetype)
            && Enum.IsDefined(archetype);
    }

    /// <summary>EditorID of the voice <see cref="New"/> picks, for checking xVASynth support.</summary>
    public static string VoiceEditorId(bool female) => female ? "FemaleEvenToned" : "MaleEvenToned";

    /// <param name="synthesize">
    /// Voice the starter lines with xVASynth. Pass true only when synthesis works on this machine:
    /// the build fails rather than ship silently when it was asked for and cannot run.
    /// </param>
    public static FollowerProfile New(string name, CharacterArchetype archetype, bool female, bool synthesize = false)
    {
        var kit = Kits[archetype];
        return new FollowerProfile
        {
            Name = name,
            PluginName = PluginNameFor(name),
            Race = NordRace,
            Female = female,
            VoiceType = female ? FemaleEvenToned : MaleEvenToned,
            Class = kit.Class,
            CombatStyle = new CombatStyleChoice { Style = kit.CombatStyle },
            EquippedArmor = kit.Armor,
            InventoryItems = kit.Items,
            Ammo = kit.Ammo,
            Spells = kit.Spells,
            Ai = kit.Ai,
            Level = new LevelScaling { ScaleWithPlayer = true, PlayerLevelMult = 1.0, MinLevel = 6, MaxLevel = 0 },
            Protected = true,
            Placement = new PlacementSpec
            {
                Cell = BanneredMare,
                X = 169.86f, Y = -535.31f, Z = 69.2f, AngleZDeg = 218f,
            },
            Dialogue = new DialogueSpec { Lines = kit.Lines(female), Synthesize = synthesize },
        };
    }

    private sealed record Kit(
        RecordRef Class,
        RecordRef CombatStyle,
        IReadOnlyList<RecordRef> Armor,
        IReadOnlyList<RecordRef> Items,
        IReadOnlyList<RecordRef> Ammo,
        IReadOnlyList<RecordRef> Spells,
        AiValues Ai,
        Func<bool, IReadOnlyList<DialogueLine>> Lines);

    private static DialogueLine Line(DialogueTrigger trigger, string text, LineEmotion emotion = LineEmotion.Neutral,
        string? prompt = null) =>
        new() { Trigger = trigger, Text = text, Emotion = emotion, Prompt = prompt };

    /// <summary>Six lines every follower needs: greeting, farewell, idle, one topic, fight start and end.</summary>
    private static IReadOnlyList<DialogueLine> Starter(string hello, string idle, string about, string fight, string after) =>
    [
        Line(DialogueTrigger.Hello, hello, LineEmotion.Happy),
        Line(DialogueTrigger.Goodbye, "I'll be here."),
        Line(DialogueTrigger.Idle, idle),
        Line(DialogueTrigger.PlayerTopic, about, prompt: "Tell me about yourself."),
        Line(DialogueTrigger.EnteringCombat, fight, LineEmotion.Anger),
        Line(DialogueTrigger.LeavingCombat, after),
    ];

    private static readonly IReadOnlyDictionary<CharacterArchetype, Kit> Kits = new Dictionary<CharacterArchetype, Kit>
    {
        [CharacterArchetype.Warrior] = new(
            K("013176"),                                       // CombatWarrior1H
            K("068848"),                                       // csHumanMeleeLvl2
            [K("013952"), K("013951"), K("013953"), K("013954"), K("013955")], // Steel cuirass, boots, gauntlets, helmet, shield
            [K("013989"), K("03EADD", 2)],                     // SteelSword, RestoreHealth01 x2
            [], [],
            new AiValues { Aggression = 1, Confidence = 3, Assistance = 2, Morality = 3, Energy = 50 },
            _ => Starter("Need a sword arm?", "Quiet roads make me restless.",
                "I've held shield walls since I could lift one. Point me at trouble and I'll stand in front of you.",
                "To arms!", "That's the last of them.")),
        [CharacterArchetype.Archer] = new(
            K("013181"),                                       // CombatRanger
            K("03BE1D"),                                       // csHumanMissile
            [K("03619E"), K("013920"), K("013921"), K("013922")], // Leather cuirass, boots, bracers, helmet
            [K("03B562"), K("01397E")],                        // LongBow, IronDagger
            [K("01397F", 60)],                                 // SteelArrow x60
            [],
            new AiValues { Aggression = 1, Confidence = 2, Assistance = 2, Morality = 3, Energy = 60 },
            _ => Starter("Keep your voice down. Game spooks easily.", "Wind's shifting. Good for a long shot.",
                "I hunted the Reach for years. I see them before they see us, and I rarely miss twice.",
                "I have them in my sights!", "Clean shots. Let's move.")),
        [CharacterArchetype.Mage] = new(
            K("01317A"),                                       // CombatMageElemental
            K("03BE1C"),                                       // csHumanMagic
            [K("0D3DE9"), K("0D3DE8"), K("06B46C")],           // ClothesCollegeMageRobes01Novice, MageHood01Novice, ClothesMGBoots
            [K("01397E")],                                     // IronDagger
            [],
            [K("012FCD"), K("02B96B"), K("02DD2A"), K("012FCC"), K("05AD5C")], // MAG_Flames, Frostbite, Sparks, Healing, Oakflesh
            new AiValues { Aggression = 1, Confidence = 2, Assistance = 2, Morality = 3, Energy = 40 },
            _ => Starter("Ah. You look like someone with questions.", "There's magicka in this place. Faint, but there.",
                "I studied at the College until the books ran out of answers. The field teaches faster.",
                "Stand back!", "Fire solves most arguments.")),
        [CharacterArchetype.Rogue] = new(
            K("01317E"),                                       // CombatThief
            K("03BE1B"),                                       // csHumanMeleeLvl1
            [K("013911"), K("013910"), K("013912")],           // Hide cuirass, boots, bracers
            [K("013986", 2), K("00000A", 10)],                 // SteelDagger x2 (dual wield), Lockpick x10
            [],
            [K("08F3EB")],                                     // MAG_Muffle
            new AiValues { Aggression = 1, Confidence = 2, Assistance = 1, Morality = 0, Energy = 70 },
            _ => Starter("Looking for someone who can open a door without a key?", "Nice purse on that one. Just saying.",
                "I grew up in Riften's alleys. I know locks, shadows, and when to keep my mouth shut.",
                "Should have stayed in bed!", "Check their pockets.")),
        [CharacterArchetype.Healer] = new(
            K("01317B"),                                       // CombatMystic
            K("03BE1C"),                                       // csHumanMagic
            [K("0BACF3"), K("0BACD7")],                        // ClothesMonkRobes, ClothesMonkBoots
            [K("013988"), K("03EADD", 3)],                     // SteelMace, RestoreHealth01 x3
            [],
            [K("012FCC"), K("04D3F2"), K("02F3B8"), K("013018"), K("043324")], // MAG_Healing, HealingHands, FastHealing, LesserWard, Candlelight
            new AiValues { Aggression = 0, Confidence = 2, Assistance = 2, Morality = 3, Energy = 40 },
            _ => Starter("You're hurt. Sit, let me look.", "Kynareth keep us on these roads.",
                "I tended the sick in Whiterun's temple. Out here the wounds are worse and the thanks more honest.",
                "Stay behind me, I'll keep you standing!", "Hold still. I'll close that wound.")),
        [CharacterArchetype.Spellsword] = new(
            K("013177"),                                       // CombatSpellsword
            K("068848"),                                       // csHumanMeleeLvl2
            [K("01B3A3"), K("013920"), K("013921")],           // ArmorScaledCuirass, Leather boots, bracers
            [K("013989")],                                     // SteelSword
            [],
            [K("012FCD"), K("05AD5C"), K("012FCC")],           // MAG_Flames, Oakflesh, Healing
            new AiValues { Aggression = 1, Confidence = 3, Assistance = 2, Morality = 3, Energy = 55 },
            _ => Starter("Steel in one hand, fire in the other. Need both?", "My blade's dull. My spells aren't.",
                "The College called me a brute and the Companions called me a witch. I stopped caring which.",
                "Burn and bleed!", "Done. Nobody's dead who matters.")),
    };
}
