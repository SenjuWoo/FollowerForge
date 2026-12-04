using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FollowerForge.AssetIndex;
using FollowerForge.Domain;

namespace FollowerForge.BuildPipeline;

/// <summary>One problem in a profile: where (JSON pointer), what, and the concrete fix.</summary>
public sealed record ProfileIssue(string Path, string Code, string Message, string Fix);

/// <summary>A profile read from JSON, or the first parse error with line, column and pointer.</summary>
public sealed record ProfileReadResult(
    FollowerProfile? Profile,
    ProfileIssue? Error,
    IReadOnlyList<ProfileIssue> UnknownProperties);

/// <summary>
/// Reads profile JSON the way <see cref="ProfileIo"/> does, but turns every failure into a located
/// issue instead of an exception, and reports properties the serializer would silently ignore (a
/// misspelt or wrongly cased name loses its value without a word).
/// </summary>
public static partial class ProfileReader
{
    public static ProfileReadResult Read(string json)
    {
        FollowerProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<FollowerProfile>(json, ProfileIo.Options);
        }
        catch (JsonException ex)
        {
            return new ProfileReadResult(null, FromJsonException(ex), []);
        }
        if (profile is null)
            return new ProfileReadResult(null,
                new ProfileIssue("", "profile-empty", "The file holds no profile (null or empty JSON).",
                    "Start from a template: fforge character new --name \"Aria\" --out aria.json"), []);

        var unknown = new List<ProfileIssue>();
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = ProfileIo.Options.AllowTrailingCommas,
                CommentHandling = ProfileIo.Options.ReadCommentHandling,
            });
            FindUnknown(doc.RootElement, typeof(FollowerProfile), "", unknown);
        }
        catch (JsonException)
        {
            // Deserialisation succeeded, so the document parses; nothing to add.
        }
        return new ProfileReadResult(profile, null, unknown);
    }

    public static ProfileIssue FromJsonException(JsonException ex)
    {
        var pointer = PointerFromJsonPath(ex.Path);
        var missing = MissingRequired().Match(ex.Message);
        if (missing.Success)
        {
            var names = missing.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(n => n.Trim('\'')).ToList();
            return new ProfileIssue(
                pointer + "/" + names.FirstOrDefault(),
                "required-missing",
                $"Required propert{(names.Count == 1 ? "y" : "ies")} missing: {string.Join(", ", names)}.",
                "Add them (names are case-sensitive). 'fforge schema profile' lists every property; "
                + "'fforge character new' writes a complete profile to start from.");
        }

        var where = ex.LineNumber is { } line
            ? $"line {line + 1}, column {(ex.BytePositionInLine ?? 0) + 1}"
            : "unknown position";
        var reason = ex.Message;
        var cut = reason.IndexOf(" Path:", StringComparison.Ordinal);
        if (cut > 0) reason = reason[..cut];
        return new ProfileIssue(pointer, "json-invalid",
            $"{where}{(pointer.Length > 0 ? $" ({pointer})" : "")}: {reason}",
            "Fix the JSON at that position. Enum values are names (\"Trigger\": \"Hello\"); references are objects "
            + "({\"FormKey\": \"013746:Skyrim.esm\"} or {\"FormKey\": \"edid:NordRace\"}).");
    }

    /// <summary>"$.Dialogue.Lines[2].Text" or "$['odd.name']" to "/Dialogue/Lines/2/Text".</summary>
    public static string PointerFromJsonPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "$") return "";
        var tokens = new List<string>();
        var i = path.StartsWith('$') ? 1 : 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                var end = i + 1;
                while (end < path.Length && path[end] != '.' && path[end] != '[') end++;
                tokens.Add(path[(i + 1)..end]);
                i = end;
            }
            else if (path[i] == '[')
            {
                var end = path.IndexOf(']', i);
                if (end < 0) break;
                tokens.Add(path[(i + 1)..end].Trim('\''));
                i = end + 1;
            }
            else i++;
        }
        return string.Concat(tokens.Where(t => t.Length > 0).Select(t => "/" + ProfileWalker.EscapePointer(t)));
    }

    private static void FindUnknown(JsonElement element, Type type, string pointer, List<ProfileIssue> issues)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (element.ValueKind == JsonValueKind.Array)
        {
            var inner = ProfileWalker.ElementType(type);
            if (inner is null) return;
            var index = 0;
            foreach (var item in element.EnumerateArray()) FindUnknown(item, inner, $"{pointer}/{index++}", issues);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object) return;
        if (ProfileWalker.DictionaryValueType(type) is { } valueType)
        {
            foreach (var p in element.EnumerateObject())
                FindUnknown(p.Value, valueType, $"{pointer}/{ProfileWalker.EscapePointer(p.Name)}", issues);
            return;
        }
        if (!ProfileWalker.IsComposite(type) && type != typeof(RecordRef)) return;

        // Every public getter is accepted: ProfileIo writes computed values such as IsUsable too,
        // so a profile saved by FollowerForge must not read as full of unknown names.
        var known = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0
                        && p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always })
            .ToDictionary(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name, p => p, StringComparer.Ordinal);

        foreach (var p in element.EnumerateObject())
        {
            var childPointer = $"{pointer}/{ProfileWalker.EscapePointer(p.Name)}";
            if (known.TryGetValue(p.Name, out var prop))
            {
                FindUnknown(p.Value, prop.PropertyType, childPointer, issues);
                continue;
            }
            var caseMatch = known.Keys.FirstOrDefault(k => k.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
            var near = caseMatch ?? NearestName(p.Name, known.Keys);
            issues.Add(new ProfileIssue(childPointer, "unknown-property",
                $"'{p.Name}' is not a property of {type.Name}; its value is ignored.",
                caseMatch is not null
                    ? $"Property names are case-sensitive: write \"{caseMatch}\"."
                    : near is not null
                        ? $"Did you mean \"{near}\"? 'fforge schema profile' lists every property."
                        : "Remove it, or check 'fforge schema profile' for the right name."));
        }
    }

    private static string? NearestName(string name, IEnumerable<string> candidates)
    {
        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (var c in candidates)
        {
            var d = Levenshtein(name.ToLowerInvariant(), c.ToLowerInvariant());
            if (d < bestDistance) (best, bestDistance) = (c, d);
        }
        return bestDistance <= Math.Max(2, name.Length / 3) ? best : null;
    }

    internal static int Levenshtein(string a, string b)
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

    [GeneratedRegex(@"missing required properties including: (.+?)\.?\s*(Path:|$)")]
    private static partial Regex MissingRequired();
}

/// <summary>The outcome of <see cref="ProfileLinter.Lint"/>.</summary>
/// <param name="NeedsCatalogue">The profile uses edid: references and no catalogue was given.</param>
public sealed record ProfileLintReport(
    FollowerProfile? Profile,
    bool NeedsCatalogue,
    IReadOnlyList<ProfileIssue> Failures,
    IReadOnlyList<ProfileIssue> Warnings,
    IReadOnlyList<ResolvedReference> Resolved)
{
    public bool Valid => Failures.Count == 0 && !NeedsCatalogue;
}

/// <summary>
/// Checks a profile without building it: references exist and have the right record type, masters
/// are in the load order, the plugin name is legal, dialogue is sane, the voice can be synthesised
/// and the placement resolves. Dialogue checks walk the types generically (any record with a
/// <c>Text</c> member is a line), so new line kinds are covered as soon as they compile.
/// </summary>
public sealed class ProfileLinter(CatalogDb? catalog, LocationLibrary? locations, VoiceModelCatalog? voices)
{
    /// <summary>Longer subtitles are cut off on screen and lip-sync badly.</summary>
    public const int MaxLineLength = 150;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public ProfileLintReport Lint(string json)
    {
        var failures = new List<ProfileIssue>();
        var warnings = new List<ProfileIssue>();

        var read = ProfileReader.Read(json);
        if (read.Error is not null)
            return new ProfileLintReport(null, false, [read.Error], [], []);
        warnings.AddRange(read.UnknownProperties);
        var profile = read.Profile!;

        IReadOnlyList<ResolvedReference> resolved = [];
        if (ProfileReferenceResolver.HasEditorIdReferences(profile))
        {
            if (catalog is null) return new ProfileLintReport(profile, true, failures, warnings, []);
            var resolution = new ProfileReferenceResolver(catalog).Resolve(profile);
            foreach (var p in resolution.Problems)
                failures.Add(new ProfileIssue(p.Pointer + "/FormKey", p.Code, p.Message, p.Fix));
            resolved = resolution.Resolved;
            profile = resolution.Profile;
        }

        CheckBasics(profile, failures);
        CheckReferences(profile, failures, warnings);
        CheckDialogue(profile, failures, warnings);
        CheckVoice(profile, failures, warnings);
        CheckPlacement(profile, failures, warnings);
        return new ProfileLintReport(profile, false, failures, warnings, resolved);
    }

    private static void CheckBasics(FollowerProfile profile, List<ProfileIssue> failures)
    {
        if (string.IsNullOrWhiteSpace(profile.Name))
            failures.Add(new ProfileIssue("/Name", "name-empty", "Name is empty.", "Give her a name: \"Name\": \"Aria\"."));

        var plugin = profile.PluginName ?? "";
        var suggested = "FF_" + new string((profile.Name ?? "Follower").Where(char.IsLetterOrDigit).ToArray()) + ".esp";
        string? problem = null;
        if (plugin.Trim().Length == 0) problem = "is empty";
        else if (!plugin.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)) problem = "must end in .esp";
        else if (plugin != plugin.Trim()) problem = "starts or ends with a space";
        else if (plugin.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || plugin.Contains('/') || plugin.Contains('\\'))
            problem = "contains characters a file name cannot hold";
        else if (ReservedNames.Contains(Path.GetFileNameWithoutExtension(plugin))) problem = "is a reserved Windows device name";
        else if (Path.GetFileNameWithoutExtension(plugin).Length == 0) problem = "has no name before .esp";
        else if (plugin.Length > 120) problem = "is longer than 120 characters";
        if (problem is not null)
            failures.Add(new ProfileIssue("/PluginName", "plugin-name-invalid",
                $"PluginName '{plugin}' {problem}.", $"Use a plain file name such as \"{suggested}\"."));
    }

    private void CheckReferences(FollowerProfile profile, List<ProfileIssue> failures, List<ProfileIssue> warnings)
    {
        var presentPlugins = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pointer, path, reference) in ProfileReferenceResolver.References(profile))
        {
            var at = pointer + "/FormKey";
            var types = ProfileReferenceTypes.For(path);
            if (types is null)
                warnings.Add(new ProfileIssue(at, "reference-type-unknown",
                    $"{path} has no expected record type registered, so its type is not checked.",
                    "Add the path to ProfileReferenceTypes.Expected."));

            var text = reference.FormKey ?? "";
            // An edid: reference left here did not resolve and is already reported by the resolver.
            if (FormKeyText.IsEditorIdReference(text)) continue;
            if (!FormKeyText.TryParse(text, out var id, out var plugin))
            {
                var looksLikeName = !text.Contains(':') && text.Trim().Length > 0;
                failures.Add(new ProfileIssue(at, "formkey-malformed",
                    $"'{text}' is not a FormKey; expected {FormKeyText.Shape} (six hex digits, a colon, the plugin file).",
                    looksLikeName
                        ? $"Write \"edid:{text.Trim()}\" to look it up by EditorID, or find the FormKey: {SearchCall(types, text.Trim(), byEditorId: true)}"
                        : $"Find the record: {SearchCall(types, text.Trim(), byEditorId: false)}"));
                continue;
            }
            if (catalog is null) continue;
            // Record types the catalogue does not index (quests, worldspaces) cannot be looked up.
            if (types is { Count: 0 }) continue;

            var formKey = $"{id}:{plugin}";
            var record = catalog.GetRecord(formKey)
                         ?? catalog.SearchRecords(null, id, 50, plugin)
                             .FirstOrDefault(r => r.FormKey.Equals(formKey, StringComparison.OrdinalIgnoreCase));
            if (record is null)
            {
                if (!presentPlugins.TryGetValue(plugin, out var present))
                    presentPlugins[plugin] = present = catalog.SearchRecords(null, null, 200, plugin)
                        .Any(r => r.SourcePlugin.Equals(plugin, StringComparison.OrdinalIgnoreCase)
                                  || r.WinningPlugin.Equals(plugin, StringComparison.OrdinalIgnoreCase));
                failures.Add(present
                    ? new ProfileIssue(at, "reference-not-found",
                        $"{formKey} is not in the catalogue.",
                        $"Check the id, or find the record: {SearchCall(types, null, false, plugin)}")
                    : new ProfileIssue(at, "master-not-in-load-order",
                        $"{plugin} is not in your load order (the catalogue holds no records from it).",
                        $"Enable {plugin} and run 'fforge index', or pick a record from a plugin you have: {SearchCall(types, null, false)}"));
                continue;
            }
            if (!record.FormKey.Equals(text.Trim(), StringComparison.Ordinal))
                warnings.Add(new ProfileIssue(at, "formkey-case",
                    $"'{text}' differs from the catalogue's spelling '{record.FormKey}'.",
                    $"Write \"{record.FormKey}\"."));
            if (types is { Count: > 0 } && !types.Contains(record.Type))
                failures.Add(new ProfileIssue(at, "reference-wrong-type",
                    $"{record.FormKey} is a {record.Type} ({record.EditorId ?? record.DisplayName ?? "no EditorID"}), but {path} needs {Join(types)}.",
                    $"Pick a {Join(types)}: {SearchCall(types, null, false)}"));
        }
        if (catalog is null && ProfileReferenceResolver.References(profile).Any())
            warnings.Add(new ProfileIssue("", "catalogue-missing",
                "No catalogue, so references were checked for shape only (not existence, type or load order).",
                "Run 'fforge index' once, then validate again."));
    }

    private static void CheckDialogue(FollowerProfile profile, List<ProfileIssue> failures, List<ProfileIssue> warnings)
    {
        var lines = ProfileWalker.Walk(profile)
            .Where(n => ProfileWalker.IsComposite(n.Value.GetType()) && Member(n.Value.GetType(), "Text") is { } m
                        && m.Property.PropertyType == typeof(string))
            .ToList();

        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var type = line.Value.GetType();
            var text = (string?)Member(type, "Text")!.Property.GetValue(line.Value);
            // A line may carry its words in Responses (several spoken parts) instead of Text.
            var hasResponses = Member(type, "Responses")?.Property.GetValue(line.Value) is IEnumerable parts
                               && parts.Cast<object>().Any();
            if (string.IsNullOrWhiteSpace(text) && hasResponses) { }
            else if (string.IsNullOrWhiteSpace(text))
                failures.Add(new ProfileIssue(line.Pointer + "/Text", "line-empty", "This line has no text.",
                    "Write what she says, or delete the line."));
            else if (text.Length > MaxLineLength)
                warnings.Add(new ProfileIssue(line.Pointer + "/Text", "line-too-long",
                    $"{text.Length} characters; subtitles over {MaxLineLength} are cut off and lip-sync poorly.",
                    "Split it into two lines."));

            if (Member(type, "Trigger")?.Property.GetValue(line.Value)?.ToString() == "PlayerTopic"
                && Member(type, "Prompt") is { } prompt
                && string.IsNullOrWhiteSpace((string?)prompt.Property.GetValue(line.Value)))
                failures.Add(new ProfileIssue(line.Pointer + "/Prompt", "topic-without-prompt",
                    "A PlayerTopic line needs a Prompt: the menu entry the player clicks.",
                    "Add \"Prompt\": \"Tell me about yourself.\""));

            if (Member(type, "Id") is { } idMember && idMember.Property.GetValue(line.Value) is string { Length: > 0 } id)
            {
                if (ids.TryGetValue(id, out var first))
                    failures.Add(new ProfileIssue(line.Pointer + "/Id", "duplicate-line-id",
                        $"Id '{id}' is already used at {first}.", "Give every line a unique Id."));
                else ids[id] = line.Pointer;
            }
        }

        foreach (var line in lines)
        {
            foreach (var m in ProfileWalker.Members(line.Value.GetType()).Where(m => IsFollowUp(m.JsonName)))
            {
                var value = m.Property.GetValue(line.Value);
                List<string> targets = value switch
                {
                    string s => [s],
                    IEnumerable e => e.OfType<string>().ToList(),
                    _ => [],
                };
                var index = 0;
                foreach (var target in targets)
                {
                    var at = value is string ? $"{line.Pointer}/{m.JsonName}" : $"{line.Pointer}/{m.JsonName}/{index}";
                    index++;
                    if (target.Length == 0 || ids.ContainsKey(target)) continue;
                    var near = ids.Keys.OrderBy(k => ProfileReader.Levenshtein(k, target)).FirstOrDefault();
                    failures.Add(new ProfileIssue(at, "unknown-follow-up",
                        $"'{target}' is not the Id of any line.",
                        near is null ? "Give the target line that Id." : $"Did you mean '{near}'?"));
                }
            }
        }
    }

    private static bool IsFollowUp(string name) =>
        name.Contains("FollowUp", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Next", StringComparison.OrdinalIgnoreCase)
        || (name.EndsWith("LineId", StringComparison.OrdinalIgnoreCase) || name.EndsWith("LineIds", StringComparison.OrdinalIgnoreCase));

    private static ProfileMember? Member(Type type, string name) =>
        ProfileWalker.Members(type).FirstOrDefault(m => m.Property.Name == name);

    /// <summary>
    /// Voice synthesis is optional, but asking for it is not: the build fails (DIALOGUE_NO_XVASYNTH,
    /// DIALOGUE_SYNTH_FAILED) when Synthesize is on and xVASynth or the voice's model is missing.
    /// So those are failures here; with Synthesize off nothing is checked.
    /// </summary>
    private void CheckVoice(FollowerProfile profile, List<ProfileIssue> failures, List<ProfileIssue> warnings)
    {
        if (!profile.Dialogue.HasContent || !profile.Dialogue.Synthesize) return;
        // Same test as VoiceSynthesizer.Available, which the build uses.
        if (voices is null || !voices.Installed || !voices.CanMakeFuz || !File.Exists(voices.ServerExe))
        {
            failures.Add(new ProfileIssue("/Dialogue/Synthesize", "voice-synthesis-unavailable",
                voices is null || !voices.Installed
                    ? "Synthesize is on but xVASynth was not found, so the build would fail."
                    : "Synthesize is on but xVASynth's lip_fuz tools or server are missing, so the build would fail.",
                "Set \"Synthesize\": false to ship the lines as subtitles (voice synthesis is optional), "
                + "or install xVASynth with its lip_fuz plugin."));
            return;
        }
        var voiceEditorId = FormKeyText.TryParse(profile.VoiceType.FormKey, out var id, out var plugin)
            ? catalog?.GetRecord($"{id}:{plugin}")?.EditorId
            : null;
        if (voiceEditorId is null)
            warnings.Add(new ProfileIssue("/VoiceType/FormKey", "voice-unchecked",
                "Could not read the voice type's EditorID, so xVASynth support for it was not checked.",
                "Run 'fforge index' so the catalogue knows the voice."));
        else if (!voices.CanSpeak(voiceEditorId))
            failures.Add(new ProfileIssue("/VoiceType/FormKey", "voice-model-missing",
                $"xVASynth has no model for {voiceEditorId}, so synthesising her lines would fail.",
                "Pick a voice that can speak (fforge voices), or set \"Synthesize\": false."));
    }

    private void CheckPlacement(FollowerProfile profile, List<ProfileIssue> failures, List<ProfileIssue> warnings)
    {
        var placement = profile.Placement;
        if (string.IsNullOrWhiteSpace(placement.LocationId) && placement.Cell is null)
            failures.Add(new ProfileIssue("/Placement", "placement-missing",
                "She has nowhere to stand: Placement needs a LocationId or a Cell.",
                "Pick a place: fforge locations --text whiterun, then set \"LocationId\"; or set \"Cell\" with X/Y/Z."));

        // Any string member named ...LocationId, or list named ...LocationIds, is a library id.
        var references = ProfileWalker.Walk(profile)
            .Where(n => n.Member is { } m && n.Value is string s && s.Length > 0
                        && (m.JsonName.EndsWith("LocationId", StringComparison.Ordinal)
                            || m.JsonName.EndsWith("LocationIds", StringComparison.Ordinal)))
            .ToList();
        if (references.Count == 0) return;
        if (locations is null)
        {
            warnings.Add(new ProfileIssue(references[0].Pointer, "location-library-missing",
                "No location library, so location ids were not checked.",
                "Build it with: fforge locations --scan"));
            return;
        }
        var known = locations.Locations.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in references)
        {
            var id = (string)r.Value;
            if (known.Contains(id)) continue;
            // Ids read "the-bannered-mare-01605e": search by the longest word, not "the" or the hex tail.
            var word = id.Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Any(char.IsLetter) && !w.All(char.IsAsciiHexDigit))
                .OrderByDescending(w => w.Length).FirstOrDefault() ?? id;
            var near = known.OrderBy(k => ProfileReader.Levenshtein(k, id)).Take(1).FirstOrDefault();
            failures.Add(new ProfileIssue(r.Pointer, "location-unknown",
                $"'{id}' is not in the location library." + (near is null ? "" : $" Nearest: {near}."),
                $"Find the id: fforge locations --text {word}"));
        }
    }

    private static string Join(IReadOnlyList<IndexedRecordType> types) =>
        types.Count == 0 ? "a record" : string.Join(" or ", types);

    private static string SearchCall(IReadOnlyList<IndexedRecordType>? types, string? text, bool byEditorId, string? plugin = null)
    {
        var parts = new List<string> { "fforge search" };
        if (types is { Count: 1 }) parts.Add($"--type {types[0]}");
        if (!string.IsNullOrWhiteSpace(text))
            parts.Add($"{(byEditorId ? "--editor-id" : "--text")} {(text.Contains(' ') ? $"\"{text}\"" : text)}");
        if (plugin is not null) parts.Add($"--plugin \"{plugin}\"");
        return string.Join(' ', parts);
    }
}
