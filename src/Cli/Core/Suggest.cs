namespace FollowerForge.Cli.Core;

/// <summary>Nearest-name suggestions for typos ("did you mean ...").</summary>
public static class Suggest
{
    /// <summary>
    /// The closest candidate, or null when nothing is close enough to be a plausible typo. The
    /// threshold scales with length so "bulid" finds "build" but "x" does not find "env".
    /// </summary>
    public static string? Nearest(string input, IEnumerable<string> candidates)
    {
        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (var candidate in candidates)
        {
            var distance = Distance(input.ToLowerInvariant(), candidate.ToLowerInvariant());
            // A prefix ("loc" for "locations") is a strong hint even when the distance is large.
            if (candidate.StartsWith(input, StringComparison.OrdinalIgnoreCase) && input.Length >= 3)
                distance = Math.Min(distance, 1);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        var allowed = Math.Max(1, Math.Min(3, input.Length / 3 + 1));
        return bestDistance <= allowed ? best : null;
    }

    /// <summary>Candidates ranked by distance, closest first.</summary>
    public static IReadOnlyList<string> Ranked(string input, IEnumerable<string> candidates, int take) =>
        candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(c => (c, d: Distance(input.ToLowerInvariant(), c.ToLowerInvariant())))
            .OrderBy(x => x.d)
            .ThenBy(x => x.c, StringComparer.OrdinalIgnoreCase)
            .Take(take)
            .Select(x => x.c)
            .ToList();

    /// <summary>Optimal string alignment distance (Levenshtein plus adjacent transposition).</summary>
    public static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }
}
