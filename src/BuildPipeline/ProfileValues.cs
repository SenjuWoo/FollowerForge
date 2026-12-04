using System.Text.Json;

namespace FollowerForge.BuildPipeline;

/// <summary>
/// Value checks shared by the profile reader and the dialogue table: enum names and the
/// nearest-name suggestions that go with them. Messages name the JSON field and the valid values,
/// never a C# type, because the reader is a person or an agent editing JSON.
/// </summary>
public static class ProfileValues
{
    /// <summary>Lists up to this many valid values in full; longer enums point at the schema instead.</summary>
    public const int ListLimit = 30;

    /// <summary>
    /// True when the profile serializer accepts <paramref name="text"/> for <paramref name="enumType"/>.
    /// Asks the serializer itself, so case handling and numeric values agree with what a build reads.
    /// </summary>
    public static bool IsValidEnum(Type enumType, string text)
    {
        try
        {
            JsonSerializer.Deserialize(JsonSerializer.Serialize(text), enumType, ProfileIo.Options);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <param name="label">The field as the reader wrote it: "Trigger", "context.time".</param>
    public static ProfileIssue EnumProblem(Type enumType, string text, string pointer, string label)
    {
        var names = Enum.GetNames(enumType);
        var near = Nearest(text, names);
        var list = names.Length <= ListLimit
            ? $"Valid values: {string.Join(", ", names)}."
            : $"{names.Length} valid values; 'fforge schema profile' lists them.";
        return new ProfileIssue(pointer, "bad-value",
            $"'{text}' is not a valid {label} value.",
            (near is null ? "" : $"Did you mean '{near}'? ") + list);
    }

    /// <summary>
    /// The closest candidate, case-insensitively. A candidate the text contains (or that contains
    /// the text) beats plain edit distance, so "Midnight" suggests "Night".
    /// </summary>
    /// <param name="requireClose">Return null unless the best candidate is within a typo's distance.</param>
    public static string? Nearest(string text, IEnumerable<string> candidates, bool requireClose = false)
    {
        var t = text.Trim().ToLowerInvariant();
        string? best = null;
        var bestScore = int.MaxValue;
        foreach (var c in candidates)
        {
            var lower = c.ToLowerInvariant();
            var score = Levenshtein(t, lower);
            if (t.Length >= 3 && lower.Length >= 3 && (t.Contains(lower) || lower.Contains(t)))
                score = Math.Min(score, 1);
            if (score < bestScore) (best, bestScore) = (c, score);
        }
        if (best is null) return null;
        return !requireClose || bestScore <= Math.Max(2, t.Length / 3) ? best : null;
    }

    public static int Levenshtein(string a, string b)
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
