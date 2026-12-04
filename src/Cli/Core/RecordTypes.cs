using FollowerForge.Domain;

namespace FollowerForge.Cli.Core;

/// <summary>One record type `search --type` accepts, with the short spellings that also work.</summary>
public sealed record RecordTypeInfo(string Name, IReadOnlyList<string> Aliases);

/// <summary>Parsing of `--type`: enum names plus the record signatures modders know (csty, npc_, vtyp…).</summary>
public static class RecordTypes
{
    private static readonly IReadOnlyDictionary<string, IndexedRecordType> Aliases =
        new Dictionary<string, IndexedRecordType>(StringComparer.OrdinalIgnoreCase)
        {
            ["npc_"] = IndexedRecordType.Npc, ["npc"] = IndexedRecordType.Npc,
            ["csty"] = IndexedRecordType.CombatStyle,
            ["clas"] = IndexedRecordType.Class,
            ["vtyp"] = IndexedRecordType.VoiceType, ["voice"] = IndexedRecordType.VoiceType,
            ["hdpt"] = IndexedRecordType.HeadPart,
            ["otft"] = IndexedRecordType.Outfit,
            ["armo"] = IndexedRecordType.Armor,
            ["arma"] = IndexedRecordType.ArmorAddon,
            ["weap"] = IndexedRecordType.Weapon,
            ["spel"] = IndexedRecordType.Spell,
            ["kywd"] = IndexedRecordType.Keyword,
            ["fact"] = IndexedRecordType.Faction,
            ["rela"] = IndexedRecordType.Relationship,
            ["lctn"] = IndexedRecordType.Location,
            ["txst"] = IndexedRecordType.TextureSet,
            ["flst"] = IndexedRecordType.FormList,
            ["pack"] = IndexedRecordType.Package,
            ["race"] = IndexedRecordType.Race,
            ["cell"] = IndexedRecordType.Cell,
            ["perk"] = IndexedRecordType.Perk,
            ["qust"] = IndexedRecordType.Quest,
        };

    public static bool TryParse(string text, out IndexedRecordType type)
    {
        if (Enum.TryParse(text, ignoreCase: true, out type) && Enum.IsDefined(type)) return true;
        return Aliases.TryGetValue(text, out type);
    }

    public static IReadOnlyList<RecordTypeInfo> All() =>
        Enum.GetValues<IndexedRecordType>()
            .Select(t => new RecordTypeInfo(t.ToString(), Aliases.Where(a => a.Value == t).Select(a => a.Key).ToList()))
            .ToList();

    public static IEnumerable<string> Spellings() => Enum.GetNames<IndexedRecordType>().Concat(Aliases.Keys);
}
