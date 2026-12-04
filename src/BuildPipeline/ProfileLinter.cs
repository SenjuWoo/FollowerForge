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

/// <summary>
/// A profile read from JSON. <see cref="Errors"/> holds every problem that stops it loading (bad
/// JSON, missing required properties, values a field cannot take), each with its JSON pointer.
/// <see cref="UnknownProperties"/> are names the profile type does not have: the serializer would
/// drop their values without a word.
/// </summary>
public sealed record ProfileReadResult(
    FollowerProfile? Profile,
    IReadOnlyList<ProfileIssue> Errors,
    IReadOnlyList<ProfileIssue> UnknownProperties)
{
    /// <summary>The first error, or null when the profile loaded.</summary>
    public ProfileIssue? Error => Errors.Count > 0 ? Errors[0] : null;
}

/// <summary>
/// Reads profile JSON the way <see cref="ProfileIo"/> does, but turns every failure into a located
/// issue instead of an exception. The JSON tree is walked against the profile type first, so
/// unknown property names and bad enum values are found anywhere (nested records, lists, lines),
/// all at once, with the nearest valid name, instead of the serializer's first C# type error.
/// </summary>
public static partial class ProfileReader
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = ProfileIo.Options.AllowTrailingCommas,
        CommentHandling = ProfileIo.Options.ReadCommentHandling,
    };

    public static ProfileReadResult Read(string json)
    {
        var unknown = new List<ProfileIssue>();
        var badValues = new List<ProfileIssue>();
        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(json, DocumentOptions);
            Inspect(doc.RootElement, typeof(FollowerProfile), unknown, badValues);
        }
        catch (JsonException)
        {
            // Not even JSON: the serializer below reports it with line and column.
        }

        using (doc)
        {
            FollowerProfile? profile;
            try
            {
                profile = JsonSerializer.Deserialize<FollowerProfile>(json, ProfileIo.Options);
            }
            catch (JsonException ex)
            {
                var errors = new List<ProfileIssue>(badValues);
                // A bad enum value is what stopped the serializer; its own message would only repeat
                // it with a C# type name.
                if (badValues.Count == 0 || !ConversionFailure().IsMatch(ex.Message))
                    errors.Add(FromJsonException(ex, doc?.RootElement));
                return new ProfileReadResult(null, errors, unknown);
            }
            if (badValues.Count > 0) return new ProfileReadResult(null, badValues, unknown);
            if (profile is null)
                return new ProfileReadResult(null,
                    [new ProfileIssue("", "profile-empty", "The file holds no profile (null or empty JSON).",
                        "Start from a template: fforge character new --name \"Aria\" --out aria.json")], unknown);
            return new ProfileReadResult(profile, [], unknown);
        }
    }

    /// <summary>
    /// Walks <paramref name="element"/> against <paramref name="type"/>: names the type does not
    /// have go to <paramref name="unknown"/>, enum values it cannot take to <paramref name="badValues"/>.
    /// Pointers are relative to <paramref name="element"/>.
    /// </summary>
    public static void Inspect(JsonElement element, Type type, List<ProfileIssue> unknown, List<ProfileIssue> badValues) =>
        Inspect(element, type, "", null, null, new WalkState(unknown, badValues, new NullabilityInfoContext()));

    /// <summary>Collectors for one walk. NullabilityInfoContext caches per instance and is not thread-safe.</summary>
    private sealed record WalkState(List<ProfileIssue> Unknown, List<ProfileIssue> BadValues, NullabilityInfoContext Nullability);

    public static ProfileIssue FromJsonException(JsonException ex) => FromJsonException(ex, null);

    /// <param name="root">The parsed document, when available, so the message can quote the bad value.</param>
    public static ProfileIssue FromJsonException(JsonException ex, JsonElement? root)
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
        var at = pointer.Length > 0 ? $" ({pointer})" : "";

        // "The JSON value could not be converted to System.Boolean." names a C# type; say what the
        // field takes instead, and quote what it got.
        var conversion = ConversionFailure().Match(ex.Message);
        if (conversion.Success)
        {
            var got = root is { } r && TryGetAt(r, pointer, out var value) ? Shorten(value.GetRawText()) : null;
            return new ProfileIssue(pointer, "bad-value",
                $"{where}{at}: {(got is null ? "this value" : got)} is not valid here; expected {Expected(conversion.Groups[1].Value)}.",
                "Fix the value at that position. 'fforge schema profile' shows what each property takes.");
        }

        var reason = ex.Message;
        var cut = reason.IndexOf(" Path:", StringComparison.Ordinal);
        if (cut > 0) reason = reason[..cut];
        return new ProfileIssue(pointer, "json-invalid",
            $"{where}{at}: {reason}",
            "Fix the JSON at that position. Enum values are names (\"Trigger\": \"Hello\"); references are objects "
            + "({\"FormKey\": \"013746:Skyrim.esm\"} or {\"FormKey\": \"edid:NordRace\"}).");
    }

    /// <summary>What a C# type looks like in JSON, for messages.</summary>
    private static string Expected(string typeName)
    {
        var name = typeName.Trim();
        if (name.StartsWith("System.Nullable`1[", StringComparison.Ordinal)) name = name[18..].TrimEnd(']').Split(',')[0];
        switch (name)
        {
            case "System.Boolean": return "true or false";
            case "System.String": return "text in quotes";
            case "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16" or "System.Int32"
                or "System.UInt32" or "System.Int64" or "System.UInt64":
                return "a whole number";
            case "System.Single" or "System.Double" or "System.Decimal": return "a number";
        }
        if (name.Contains("List`1", StringComparison.Ordinal) || name.Contains("[]", StringComparison.Ordinal)
            || name.Contains("Enumerable`1", StringComparison.Ordinal))
            return "a list [ ... ]";
        if (name.Contains("Dictionary`2", StringComparison.Ordinal)) return "an object of named values { ... }";
        var type = typeof(FollowerProfile).Assembly.GetType(name);
        if (type is { IsEnum: true })
        {
            var names = Enum.GetNames(type);
            return names.Length <= ProfileValues.ListLimit ? $"one of {string.Join(", ", names)}" : "a value name";
        }
        if (type == typeof(RecordRef)) return "a reference {\"FormKey\": \"123ABC:Plugin.esp\"}";
        return "an object { ... }";
    }

    private static string Shorten(string raw) => raw.Length <= 60 ? raw : raw[..57] + "...";

    /// <summary>The element at a JSON pointer ("/Dialogue/Lines/0/Trigger").</summary>
    public static bool TryGetAt(JsonElement root, string pointer, out JsonElement value)
    {
        value = root;
        foreach (var raw in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Replace("~1", "/").Replace("~0", "~");
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(token, out var child)) value = child;
            else if (value.ValueKind == JsonValueKind.Array && int.TryParse(token, out var i) && i >= 0 && i < value.GetArrayLength())
                value = value[i];
            else return false;
        }
        return true;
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

    /// <param name="member">The JSON name of the property holding this value (list items keep their list's name).</param>
    /// <param name="nullability">
    /// Whether this position may hold null (from the C# nullable annotations), or null when unknown.
    /// JSON null on a non-nullable member would otherwise load as a null the builder dereferences.
    /// </param>
    private static void Inspect(JsonElement element, Type type, string pointer, string? member,
        NullabilityInfo? nullability, WalkState state)
    {
        if (element.ValueKind == JsonValueKind.Null)
        {
            var allowed = Nullable.GetUnderlyingType(type) is not null
                          || (!type.IsValueType && nullability is not { ReadState: NullabilityState.NotNull });
            if (!allowed)
            {
                var item = pointer[(pointer.LastIndexOf('/') + 1)..].All(char.IsAsciiDigit) && pointer.Length > 1;
                state.BadValues.Add(new ProfileIssue(pointer, "null-value",
                    item ? $"An item of {member ?? "this list"} is null." : $"{member ?? "This value"} cannot be null.",
                    item
                        ? "Remove the null from the list, or write the item out."
                        : "Give it a value ('fforge schema profile' shows what it takes); an optional property can be left out instead."));
            }
            return;
        }
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum)
        {
            if (element.ValueKind == JsonValueKind.String && element.GetString() is { } text && !ProfileValues.IsValidEnum(type, text))
                state.BadValues.Add(ProfileValues.EnumProblem(type, text, pointer, member ?? "this"));
            return;
        }
        if (element.ValueKind == JsonValueKind.Array)
        {
            if (type == typeof(string)) return;
            var inner = ProfileWalker.ElementType(type);
            if (inner is null) return;
            var itemNullability = nullability?.ElementType
                                  ?? (nullability?.GenericTypeArguments is { Length: 1 } args ? args[0] : null);
            var index = 0;
            foreach (var item in element.EnumerateArray())
                Inspect(item, inner, $"{pointer}/{index++}", member, itemNullability, state);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object) return;
        if (ProfileWalker.DictionaryValueType(type) is { } valueType)
        {
            var valueNullability = nullability?.GenericTypeArguments is { Length: 2 } args ? args[1] : null;
            foreach (var p in element.EnumerateObject())
                Inspect(p.Value, valueType, $"{pointer}/{ProfileWalker.EscapePointer(p.Name)}", p.Name, valueNullability, state);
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
                // A computed (get-only) value is ignored on read, so whatever it holds is harmless.
                if (prop.SetMethod is null) continue;
                Inspect(p.Value, prop.PropertyType, childPointer, p.Name, state.Nullability.Create(prop), state);
                continue;
            }
            var caseMatch = known.Keys.FirstOrDefault(k => k.Equals(p.Name, StringComparison.OrdinalIgnoreCase));
            var near = caseMatch ?? ProfileValues.Nearest(p.Name, known.Keys, requireClose: true);
            state.Unknown.Add(new ProfileIssue(childPointer, "unknown-property",
                $"'{p.Name}' is not a property of {type.Name}; its value would be ignored.",
                caseMatch is not null
                    ? $"Did you mean '{caseMatch}'? Property names are case-sensitive."
                    : near is not null
                        ? $"Did you mean '{near}'? 'fforge schema profile' lists every property."
                        : $"Remove it. {type.Name} has: {string.Join(", ", known.Keys.Order(StringComparer.Ordinal))}."));
        }
    }

    internal static int Levenshtein(string a, string b) => ProfileValues.Levenshtein(a, b);

    [GeneratedRegex(@"missing required properties including: (.+?)\.?\s*(Path:|$)")]
    private static partial Regex MissingRequired();

    [GeneratedRegex(@"could not be converted to (.+?)\.\s*(Path:|$)")]
    private static partial Regex ConversionFailure();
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

    /// <param name="unknownPropertiesFail">
    /// True (validation): a property name the profile does not have is a failure, because the
    /// serializer would silently drop its value. False (building a profile that already loads):
    /// a warning, so an older or hand-annotated profile keeps building.
    /// </param>
    public ProfileLintReport Lint(string json, bool unknownPropertiesFail = true)
    {
        var failures = new List<ProfileIssue>();
        var warnings = new List<ProfileIssue>();

        var read = ProfileReader.Read(json);
        (unknownPropertiesFail ? failures : warnings).AddRange(read.UnknownProperties);
        if (read.Errors.Count > 0)
            return new ProfileLintReport(null, false, [.. read.Errors, .. failures], warnings, []);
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
