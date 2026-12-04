using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FollowerForge.Domain;

namespace FollowerForge.BuildPipeline;

/// <summary>How one table column maps back into a line.</summary>
public enum DialogueColumnKind
{
    /// <summary>A string, number, bool or enum, written as text.</summary>
    Scalar,
    /// <summary>A record reference, written "123ABC:Plugin.esp" or "123ABC:Plugin.esp x5".</summary>
    Reference,
    /// <summary>Anything else (a list, a dictionary, a nested list of records), written as compact JSON.</summary>
    Json,
}

/// <param name="Name">Header text: camelCase, nested members dotted ("context.locationKeyword").</param>
/// <param name="JsonPath">Property names in profile JSON from the line object down ("Context", "LocationKeyword").</param>
public sealed record DialogueColumn(string Name, IReadOnlyList<string> JsonPath, Type Type, DialogueColumnKind Kind, bool Required);

/// <summary>A row-level problem from an import: row (1 = first row below the header), column, what, and the fix.</summary>
public sealed record DialogueTableProblem(int Row, string Column, string Message, string Code = "bad-cell", string? Fix = null);

/// <summary>
/// Dialogue as a flat table, so a spreadsheet or an AI agent can author hundreds of lines at once.
///
/// Columns come from reflection over the line type at run time: today's trigger, text, prompt,
/// emotion and context; any field added later appears as a column without code here changing.
/// Members that cannot be flattened are written as a JSON cell, so export then import is lossless
/// for every field the type has.
/// </summary>
public static class DialogueTable
{
    public const string DefaultList = "/Dialogue/Lines";

    /// <summary>Leading columns in the order people read them; the rest follow in declaration order.</summary>
    private static readonly string[] Preferred = ["trigger", "text", "prompt", "emotion", "emotionValue"];

    /// <summary>The element type of the list at <paramref name="listPointer"/> in a profile.</summary>
    public static Type LineType(string listPointer)
    {
        var type = typeof(FollowerProfile);
        foreach (var token in Tokens(listPointer))
        {
            var member = ProfileWalker.Members(type).FirstOrDefault(m => m.JsonName == token)
                         ?? throw new ArgumentException(
                             $"'{token}' is not a property of {type.Name} (in {listPointer}). "
                             + $"Properties: {string.Join(", ", ProfileWalker.Members(type).Select(m => m.JsonName))}.");
            type = member.Property.PropertyType;
        }
        var element = ProfileWalker.ElementType(type);
        if (element is null || !ProfileWalker.IsComposite(element))
            throw new ArgumentException($"{listPointer} is not a list of records.");
        return element;
    }

    public static IReadOnlyList<DialogueColumn> Columns(Type lineType)
    {
        var columns = new List<DialogueColumn>();
        Flatten(lineType, [], columns, []);
        return columns
            .OrderBy(c => Array.IndexOf(Preferred, c.Name) is var i and >= 0 ? i : Preferred.Length)
            .ToList();
    }

    private static void Flatten(Type type, List<string> path, List<DialogueColumn> columns, HashSet<Type> onPath)
    {
        onPath.Add(type);
        foreach (var m in ProfileWalker.Members(type))
        {
            var memberType = Nullable.GetUnderlyingType(m.Property.PropertyType) ?? m.Property.PropertyType;
            var memberPath = new List<string>(path) { m.JsonName };
            var name = string.Join('.', memberPath.Select(Camel));
            var required = m.Property.GetCustomAttribute<RequiredMemberAttribute>() is not null;
            if (IsScalar(memberType))
                columns.Add(new DialogueColumn(name, memberPath, memberType, DialogueColumnKind.Scalar, required));
            else if (memberType == typeof(RecordRef))
                columns.Add(new DialogueColumn(name, memberPath, memberType, DialogueColumnKind.Reference, required));
            else if (ProfileWalker.IsComposite(memberType) && !onPath.Contains(memberType))
                Flatten(memberType, memberPath, columns, onPath);
            else
                columns.Add(new DialogueColumn(name, memberPath, memberType, DialogueColumnKind.Json, required));
        }
        onPath.Remove(type);
    }

    private static bool IsScalar(Type t) =>
        t == typeof(string) || t.IsPrimitive || t.IsEnum || t == typeof(decimal) || t == typeof(DateTime)
        || t == typeof(DateTimeOffset) || t == typeof(Guid);

    private static string Camel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    // ---- export -------------------------------------------------------------------------

    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Export(
        FollowerProfile profile, string listPointer, out IReadOnlyList<DialogueColumn> columns)
    {
        var lineType = LineType(listPointer);
        columns = Columns(lineType);
        var tree = JsonSerializer.SerializeToNode(profile, ProfileIo.Options)!;
        var array = Navigate(tree, Tokens(listPointer)) as JsonArray ?? [];
        var rows = new List<IReadOnlyDictionary<string, string>>();
        foreach (var line in array)
        {
            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in columns) row[c.Name] = Cell(Navigate(line, c.JsonPath), c);
            rows.Add(row);
        }
        return rows;
    }

    private static string Cell(JsonNode? node, DialogueColumn column)
    {
        if (node is null) return "";
        switch (column.Kind)
        {
            case DialogueColumnKind.Reference:
                var formKey = node["FormKey"]?.GetValue<string>() ?? "";
                var count = node["Count"]?.GetValue<int>() ?? 1;
                return count == 1 ? formKey : $"{formKey} x{count}";
            case DialogueColumnKind.Json:
                return node.ToJsonString();
            default:
                return node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString();
        }
    }

    // ---- import -------------------------------------------------------------------------

    /// <summary>
    /// Builds lines from <paramref name="rows"/> and puts them in the list (replacing it, or after
    /// the existing lines with <paramref name="append"/>). Returns null when any row is unusable.
    /// </summary>
    public static FollowerProfile? Import(
        FollowerProfile profile, string listPointer, IReadOnlyList<IReadOnlyDictionary<string, string?>> rows,
        bool append, List<DialogueTableProblem> problems, List<string> ignoredColumns)
    {
        var lineType = LineType(listPointer);
        var columns = Columns(lineType);
        var byName = columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var header in rows.SelectMany(r => r.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!byName.ContainsKey(header)) ignoredColumns.Add(header);

        var lines = new JsonArray();
        for (var r = 0; r < rows.Count; r++)
        {
            var line = new JsonObject();
            foreach (var (header, raw) in rows[r])
            {
                if (!byName.TryGetValue(header, out var column)) continue;
                var text = raw ?? "";
                if (text.Length == 0 && !(column.Required && column.Type == typeof(string))) continue;
                if (column.Kind == DialogueColumnKind.Scalar && column.Type.IsEnum && !ProfileValues.IsValidEnum(column.Type, text.Trim()))
                {
                    var issue = ProfileValues.EnumProblem(column.Type, text.Trim(), column.Name, column.Name);
                    problems.Add(new DialogueTableProblem(r + 1, column.Name, issue.Message, issue.Code, issue.Fix));
                    continue;
                }
                try
                {
                    Set(line, column.JsonPath, ToNode(text, column));
                }
                catch (Exception ex) when (ex is FormatException or OverflowException or JsonException)
                {
                    problems.Add(new DialogueTableProblem(r + 1, column.Name, $"'{text}' is not a valid {column.Name} value.",
                        "bad-value", $"Write {Describe(column)}."));
                }
            }
            if (problems.Any(p => p.Row == r + 1)) continue;

            // Values inside JSON cells (a list of responses, a dictionary) get the same checks as a
            // profile file: unknown names and bad enum values, each mapped back to its column.
            var element = JsonSerializer.SerializeToElement(line);
            var unknown = new List<ProfileIssue>();
            var badValues = new List<ProfileIssue>();
            ProfileReader.Inspect(element, lineType, unknown, badValues);
            foreach (var issue in badValues.Concat(unknown))
                problems.Add(new DialogueTableProblem(r + 1, ColumnFor(columns, issue.Path), $"{issue.Message} (at {issue.Path})",
                    issue.Code, issue.Fix));
            if (badValues.Count + unknown.Count > 0) continue;
            try
            {
                // Round-trip through the real type so a missing required field or a malformed JSON
                // cell is reported per row, not at the end.
                _ = line.Deserialize(lineType, ProfileIo.Options);
                lines.Add(line);
            }
            catch (JsonException ex)
            {
                var issue = ProfileReader.FromJsonException(ex, element);
                problems.Add(new DialogueTableProblem(r + 1, ColumnFor(columns, issue.Path), issue.Message, issue.Code, issue.Fix));
            }
        }
        if (problems.Count > 0) return null;

        var tree = JsonSerializer.SerializeToNode(profile, ProfileIo.Options)!;
        var tokens = Tokens(listPointer);
        var parent = tokens.Count == 1 ? tree : Navigate(tree, tokens.Take(tokens.Count - 1).ToList(), create: true)!;
        var existing = parent[tokens[^1]] as JsonArray;
        if (append && existing is not null)
            foreach (var line in lines) existing.Add(line!.DeepClone());
        else
            parent[tokens[^1]] = lines;
        return tree.Deserialize<FollowerProfile>(ProfileIo.Options);
    }

    /// <summary>What a cell must hold, in words (no C# type names).</summary>
    private static string Describe(DialogueColumn c) => c.Kind switch
    {
        DialogueColumnKind.Reference => "a reference: 123ABC:Plugin.esp, optionally followed by ' x5'",
        DialogueColumnKind.Json => "a JSON value (export a line to see the shape)",
        _ when c.Type == typeof(bool) => "true or false",
        _ when c.Type == typeof(float) || c.Type == typeof(double) || c.Type == typeof(decimal) => "a number (use . for decimals)",
        _ when c.Type.IsPrimitive => "a whole number",
        _ => "text",
    };

    /// <summary>The column a pointer inside a line falls under ("/Context/Time" is context.time; "/Responses/0/Text" is responses).</summary>
    private static string ColumnFor(IReadOnlyList<DialogueColumn> columns, string pointer)
    {
        var tokens = Tokens(pointer);
        var match = columns
            .Where(c => c.JsonPath.Count <= tokens.Count && c.JsonPath.Select((t, i) => t == tokens[i]).All(x => x))
            .OrderByDescending(c => c.JsonPath.Count)
            .FirstOrDefault();
        return match?.Name ?? string.Join('.', tokens.Where(t => !t.All(char.IsAsciiDigit)).Select(Camel));
    }

    private static JsonNode? ToNode(string text, DialogueColumn column)
    {
        var t = column.Type;
        switch (column.Kind)
        {
            case DialogueColumnKind.Reference:
                // "FK x5": the count suffix is the last " x<digits>", so a plugin name holding " x" survives.
                var trimmed = text.Trim();
                var count = 1;
                var mark = trimmed.LastIndexOf(" x", StringComparison.Ordinal);
                if (mark > 0 && trimmed[(mark + 2)..] is { Length: > 0 } digits && digits.All(char.IsAsciiDigit))
                {
                    count = int.Parse(digits, CultureInfo.InvariantCulture);
                    trimmed = trimmed[..mark].TrimEnd();
                }
                return new JsonObject { ["FormKey"] = trimmed, ["Count"] = count };
            case DialogueColumnKind.Json:
                return JsonNode.Parse(text);
        }
        if (t == typeof(string)) return JsonValue.Create(text);
        if (t.IsEnum) return JsonValue.Create(text.Trim());
        if (t == typeof(bool)) return JsonValue.Create(bool.Parse(text.Trim()));
        if (t == typeof(byte)) return JsonValue.Create(byte.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(short)) return JsonValue.Create(short.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(ushort)) return JsonValue.Create(ushort.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(int)) return JsonValue.Create(int.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(uint)) return JsonValue.Create(uint.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(long)) return JsonValue.Create(long.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(float)) return JsonValue.Create(float.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(double)) return JsonValue.Create(double.Parse(text, CultureInfo.InvariantCulture));
        if (t == typeof(decimal)) return JsonValue.Create(decimal.Parse(text, CultureInfo.InvariantCulture));
        // DateTime, Guid and friends: let the serializer parse the text it would have written.
        return JsonNode.Parse(JsonSerializer.Serialize(text));
    }

    // ---- CSV / JSON files ---------------------------------------------------------------

    public static string ToCsv(IReadOnlyList<DialogueColumn> columns, IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(',', columns.Select(c => Quote(c.Name)))).Append("\r\n");
        foreach (var row in rows)
            sb.Append(string.Join(',', columns.Select(c => Quote(row.TryGetValue(c.Name, out var v) ? v : "")))).Append("\r\n");
        return sb.ToString();
    }

    private static string Quote(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0 || value.StartsWith(' ') || value.EndsWith(' ')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;

    /// <summary>RFC 4180: a header row, quoted fields may hold commas, doubled quotes and line breaks.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string?>> FromCsv(string text)
    {
        var records = new List<List<string>>();
        var field = new StringBuilder();
        var record = new List<string>();
        var quoted = false;
        var fieldStarted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else field.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"' when field.Length == 0:
                    quoted = true; fieldStarted = true;
                    break;
                case ',':
                    record.Add(field.ToString()); field.Clear(); fieldStarted = true;
                    break;
                case '\r':
                    break;
                case '\n':
                    record.Add(field.ToString()); field.Clear();
                    if (record.Count > 1 || record[0].Length > 0 || fieldStarted) records.Add(record);
                    record = []; fieldStarted = false;
                    break;
                default:
                    field.Append(ch); fieldStarted = true;
                    break;
            }
        }
        if (field.Length > 0 || record.Count > 0 || fieldStarted)
        {
            record.Add(field.ToString());
            records.Add(record);
        }
        if (records.Count == 0) return [];

        var header = records[0].Select(h => h.Trim().TrimStart('﻿')).ToList();
        return records.Skip(1).Select(values =>
        {
            var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < header.Count; c++) row[header[c]] = c < values.Count ? values[c] : null;
            return (IReadOnlyDictionary<string, string?>)row;
        }).ToList();
    }

    public static string ToJson(IReadOnlyList<IReadOnlyDictionary<string, string>> rows) =>
        JsonSerializer.Serialize(rows, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

    /// <summary>An array of flat objects; numbers and booleans are accepted as well as strings.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string?>> FromJson(string text)
    {
        var array = JsonNode.Parse(text) as JsonArray
                    ?? throw new JsonException("Expected a JSON array of objects, one per line.");
        return array.Select(item =>
        {
            var row = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (item is JsonObject obj)
                foreach (var (key, value) in obj)
                    row[key] = value switch
                    {
                        null => null,
                        JsonValue v when v.TryGetValue<string>(out var s) => s,
                        _ => value.ToJsonString(),
                    };
            return (IReadOnlyDictionary<string, string?>)row;
        }).ToList();
    }

    // ---- JSON tree helpers --------------------------------------------------------------

    private static List<string> Tokens(string pointer) =>
        pointer.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Replace("~1", "/").Replace("~0", "~"))
            .ToList();

    private static JsonNode? Navigate(JsonNode? node, IReadOnlyList<string> path, bool create = false)
    {
        foreach (var token in path)
        {
            if (node is JsonArray array) node = int.TryParse(token, out var i) && i < array.Count ? array[i] : null;
            else if (node is JsonObject obj)
            {
                if (obj[token] is null && create) obj[token] = new JsonObject();
                node = obj[token];
            }
            else return null;
        }
        return node;
    }

    private static void Set(JsonObject root, IReadOnlyList<string> path, JsonNode? value)
    {
        JsonObject node = root;
        for (var i = 0; i < path.Count - 1; i++)
        {
            if (node[path[i]] is not JsonObject child) node[path[i]] = child = new JsonObject();
            node = child;
        }
        node[path[^1]] = value;
    }
}
