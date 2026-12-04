using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FollowerForge.AssetIndex;
using FollowerForge.Domain;

namespace FollowerForge.BuildPipeline;

/// <summary>
/// The record type each <see cref="RecordRef"/> field of a profile must point at, keyed by folded
/// path ("Behavior.OtherRelationships[].Npc"). An empty set means the field takes a record type the
/// catalogue does not index (worldspaces), so it can be checked for shape but not for type.
///
/// A unit test walks the profile types and fails for any RecordRef field missing here, so a field
/// added later cannot silently skip type checking.
/// </summary>
public static class ProfileReferenceTypes
{
    private static readonly IndexedRecordType[] Carried =
    [
        IndexedRecordType.Armor, IndexedRecordType.Weapon, IndexedRecordType.Ammo, IndexedRecordType.Book,
        IndexedRecordType.MiscItem, IndexedRecordType.Ingestible, IndexedRecordType.Ingredient,
    ];

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<IndexedRecordType>> Expected =
        new Dictionary<string, IReadOnlyList<IndexedRecordType>>(StringComparer.Ordinal)
        {
            ["Race"] = [IndexedRecordType.Race],
            ["VoiceType"] = [IndexedRecordType.VoiceType],
            ["Class"] = [IndexedRecordType.Class],
            ["CombatStyle.Style"] = [IndexedRecordType.CombatStyle],
            ["Outfit"] = [IndexedRecordType.Outfit],
            ["SkinArmor"] = [IndexedRecordType.Armor],
            ["EquippedArmor[]"] = [IndexedRecordType.Armor],
            ["InventoryItems[]"] = Carried,
            ["Ammo[]"] = [IndexedRecordType.Ammo],
            ["Spells[]"] = [IndexedRecordType.Spell],
            ["Perks[]"] = [IndexedRecordType.Perk],
            ["Placement.Cell"] = [IndexedRecordType.Cell],
            ["Placement.Worldspace"] = [], // WRLD is not indexed
            ["Appearance.HeadParts[]"] = [IndexedRecordType.HeadPart],
            ["Appearance.HeadTextureSet"] = [IndexedRecordType.TextureSet],
            ["Dialogue.Lines[].Context.LocationKeyword"] = [IndexedRecordType.Keyword],
            ["Dialogue.Lines[].Context.Location"] = [IndexedRecordType.Location],
            ["Dialogue.Lines[].Context.QuestCompleted"] = [IndexedRecordType.Quest],
            ["Dialogue.Lines[].Context.QuestStageDone.Quest"] = [IndexedRecordType.Quest],
            ["Dialogue.Lines[].Context.PlayerRace"] = [IndexedRecordType.Race],
            ["Commentary.Lines[].Context.LocationKeyword"] = [IndexedRecordType.Keyword],
            ["Commentary.Lines[].Context.Location"] = [IndexedRecordType.Location],
            ["Commentary.Lines[].Context.QuestCompleted"] = [IndexedRecordType.Quest],
            ["Commentary.Lines[].Context.QuestStageDone.Quest"] = [IndexedRecordType.Quest],
            ["Commentary.Lines[].Context.PlayerRace"] = [IndexedRecordType.Race],
            ["Behavior.ExtraPackages[]"] = [IndexedRecordType.Package],
            ["Behavior.OtherRelationships[].Npc"] = [IndexedRecordType.Npc],
            ["Transformation.BeastRace"] = [IndexedRecordType.Race],
            // FF_Transform.psc declares TransformFX as a Spell property and casts it.
            ["Transformation.TransformFx"] = [IndexedRecordType.Spell],
            ["Transformation.OnTransformSpell"] = [IndexedRecordType.Spell],
        };

    /// <summary>Expected types for a folded path; null when the path is not in the map.</summary>
    public static IReadOnlyList<IndexedRecordType>? For(string path) =>
        Expected.TryGetValue(path, out var types) ? types : null;

    /// <summary>Every RecordRef path the compiled profile type has, for the completeness test.</summary>
    public static IReadOnlyList<string> AllReferencePaths() =>
        ProfileWalker.PathsOfType(typeof(FollowerProfile), typeof(RecordRef));
}

/// <summary>FormKey text in the shape the catalogue stores: six hex digits, a colon, a plugin file.</summary>
public static partial class FormKeyText
{
    public const string Shape = "123ABC:Plugin.esp";

    [GeneratedRegex(@"^(?<id>[0-9A-Fa-f]{6}):(?<plugin>[^\\/:*?""<>|]+\.(esp|esm|esl))$", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    /// <summary>Parses "13746:skyrim.esm"-style text; returns the id upper-cased and the plugin as written.</summary>
    public static bool TryParse(string? text, out string id, out string plugin)
    {
        id = plugin = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = Pattern().Match(text.Trim());
        if (!m.Success) return false;
        id = m.Groups["id"].Value.ToUpperInvariant();
        plugin = m.Groups["plugin"].Value;
        return true;
    }

    public static bool IsEditorIdReference(string? text) =>
        text is not null && text.StartsWith(ProfileReferenceResolver.Prefix, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A profile reference that could not be turned into one FormKey.</summary>
/// <param name="Pointer">JSON pointer of the reference object ("/Race").</param>
/// <param name="Code">reference-unresolved or reference-ambiguous.</param>
/// <param name="Candidates">Ambiguous: every matching FormKey. Unresolved: nearest EditorIDs.</param>
public sealed record ReferenceProblem(
    string Pointer,
    string Code,
    string Reference,
    string Message,
    string Fix,
    IReadOnlyList<string> Candidates);

/// <summary>One shorthand reference rewritten to a FormKey.</summary>
public sealed record ResolvedReference(string Pointer, string Reference, string FormKey, IndexedRecordType Type);

public sealed record ReferenceResolution(
    FollowerProfile Profile,
    IReadOnlyList<ResolvedReference> Resolved,
    IReadOnlyList<ReferenceProblem> Problems)
{
    public bool Success => Problems.Count == 0;
}

/// <summary>
/// Resolves the EditorID shorthand in a profile — <c>"FormKey": "edid:NordRace"</c>, optionally
/// <c>"edid:NordRace@Skyrim.esm"</c> — to FormKeys using the catalogue, so a person or an AI agent
/// can write references by name instead of remembering FormIDs. The walk is reflection over every
/// <see cref="RecordRef"/> in the profile; the rewrite happens on a JSON tree so the immutable
/// records never need mutating, and every problem carries the JSON pointer of the reference.
/// </summary>
public sealed class ProfileReferenceResolver(CatalogDb catalog)
{
    public const string Prefix = "edid:";

    // SearchRecords matches LIKE %text% ordered by EditorID, so an exact name can sit behind many
    // longer ones ("Sparks" behind "MAG_Sparks..."). Fetch generously and filter in memory.
    private const int ProbeLimit = 5000;

    public static bool HasEditorIdReferences(FollowerProfile profile) =>
        References(profile).Any(r => FormKeyText.IsEditorIdReference(r.Reference.FormKey));

    /// <summary>Every RecordRef in the profile with its pointer and folded path.</summary>
    public static IEnumerable<(string Pointer, string Path, RecordRef Reference)> References(FollowerProfile profile) =>
        ProfileWalker.Walk(profile)
            .Where(n => n.Value is RecordRef)
            .Select(n => (n.Pointer, n.Path, (RecordRef)n.Value));

    public ReferenceResolution Resolve(FollowerProfile profile)
    {
        var resolved = new List<ResolvedReference>();
        var problems = new List<ReferenceProblem>();
        JsonNode? tree = null;

        foreach (var (pointer, path, reference) in References(profile))
        {
            if (!FormKeyText.IsEditorIdReference(reference.FormKey)) continue;
            var text = reference.FormKey.Trim();
            var (editorId, plugin) = Split(text[Prefix.Length..]);
            var types = ProfileReferenceTypes.For(path) ?? [];
            if (editorId.Length == 0)
            {
                problems.Add(new ReferenceProblem(pointer, "reference-unresolved", text,
                    $"'{text}' names no EditorID.",
                    $"Write \"{Prefix}EditorID\" or a FormKey ({FormKeyText.Shape}).", []));
                continue;
            }

            var matches = Lookup(editorId, plugin, types);
            if (matches.Count == 1)
            {
                tree ??= JsonSerializer.SerializeToNode(profile, ProfileIo.Options);
                SetFormKey(tree!, pointer, matches[0].FormKey);
                resolved.Add(new ResolvedReference(pointer, text, matches[0].FormKey, matches[0].Type));
                continue;
            }

            var typeText = types.Count == 0 ? "record" : string.Join(" or ", types);
            if (matches.Count > 1)
            {
                var candidates = matches.Select(m => $"{Prefix}{m.EditorId}@{m.SourcePlugin} = {m.FormKey}").ToList();
                problems.Add(new ReferenceProblem(pointer, "reference-ambiguous", text,
                    $"'{text}' matches {matches.Count} {typeText} records in different plugins.",
                    $"Name the plugin: \"{Prefix}{editorId}@{matches[0].SourcePlugin}\", or use the FormKey.",
                    candidates));
                continue;
            }

            var near = Nearest(editorId, types);
            var search = types.Count == 1
                ? $"fforge search --type {types[0]} --text {Quote(editorId)}"
                : $"fforge search --text {Quote(editorId)}";
            problems.Add(new ReferenceProblem(pointer, "reference-unresolved", text,
                $"No {typeText} with EditorID '{editorId}'"
                + (plugin is null ? "" : $" in {plugin}") + " is in the catalogue."
                + (near.Count > 0 ? $" Nearest: {string.Join(", ", near)}." : ""),
                $"Find the right one with: {search}",
                near));
        }

        var rewritten = tree is null ? profile : tree.Deserialize<FollowerProfile>(ProfileIo.Options)!;
        return new ReferenceResolution(rewritten, resolved, problems);
    }

    private static (string EditorId, string? Plugin) Split(string body)
    {
        var at = body.LastIndexOf('@');
        return at > 0 ? (body[..at].Trim(), body[(at + 1)..].Trim()) : (body.Trim(), null);
    }

    private List<IndexedRecord> Lookup(string editorId, string? plugin, IReadOnlyList<IndexedRecordType> types)
    {
        IEnumerable<IndexedRecord> hits = types.Count == 0
            ? catalog.SearchRecords(null, editorId, ProbeLimit, plugin)
            : types.SelectMany(t => catalog.SearchRecords(t, editorId, ProbeLimit, plugin));
        return hits
            .Where(r => string.Equals(r.EditorId, editorId, StringComparison.OrdinalIgnoreCase))
            .Where(r => plugin is null
                        || string.Equals(r.SourcePlugin, plugin, StringComparison.OrdinalIgnoreCase)
                        || r.FormKey.EndsWith(":" + plugin, StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => r.FormKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>Up to three EditorIDs of the expected types that look like the one that failed.</summary>
    public IReadOnlyList<string> Nearest(string editorId, IReadOnlyList<IndexedRecordType> types)
    {
        // Probe with progressively shorter stems: a typo usually keeps the start of the name.
        var pool = new List<string>();
        foreach (var stemLength in new[] { Math.Min(editorId.Length, 6), Math.Min(editorId.Length, 3) }.Distinct())
        {
            var stem = editorId[..stemLength];
            var hits = types.Count == 0
                ? catalog.SearchRecords(null, stem, 2000)
                : types.SelectMany(t => catalog.SearchRecords(t, stem, 2000));
            pool.AddRange(hits.Select(h => h.EditorId).OfType<string>());
            if (pool.Count >= 3) break;
        }
        return pool
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(c => (c, d: Distance(editorId.ToLowerInvariant(), c.ToLowerInvariant())))
            .Where(x => x.d <= Math.Max(3, editorId.Length / 2))
            .OrderBy(x => x.d).ThenBy(x => x.c, StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .Select(x => x.c)
            .ToList();
    }

    private static void SetFormKey(JsonNode tree, string pointer, string formKey)
    {
        var node = tree;
        foreach (var raw in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Replace("~1", "/").Replace("~0", "~");
            node = node is JsonArray array ? array[int.Parse(token)]! : node[token]!;
        }
        node["FormKey"] = formKey;
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
