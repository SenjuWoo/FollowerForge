using System.Text.RegularExpressions;
using FollowerForge.Domain;

namespace FollowerForge.Tests;

/// <summary>
/// The value lists in docs/CHARACTER-AUTHORING.md are what an author (or an agent) types into a
/// profile, so they must be exactly the enum names the JSON reader accepts, in enum order. A new
/// value without a doc update fails here, and the message carries the line to paste.
/// </summary>
public sealed partial class CharacterAuthoringDocTests
{
    public static TheoryData<string> Enums => new()
    {
        nameof(DialogueTrigger), nameof(CommentaryEvent), nameof(LineEmotion),
        nameof(Domain.TimeOfDay), nameof(WeatherKind), nameof(RelationshipRank),
    };

    private static readonly Dictionary<string, Type> Types = new()
    {
        [nameof(DialogueTrigger)] = typeof(DialogueTrigger),
        [nameof(CommentaryEvent)] = typeof(CommentaryEvent),
        [nameof(LineEmotion)] = typeof(LineEmotion),
        [nameof(Domain.TimeOfDay)] = typeof(Domain.TimeOfDay),
        [nameof(WeatherKind)] = typeof(WeatherKind),
        [nameof(RelationshipRank)] = typeof(RelationshipRank),
    };

    [GeneratedRegex(@"<!-- enum:(?<name>\w+) -->\s*(?<list>.*?)\s*<!-- /enum -->", RegexOptions.Singleline)]
    private static partial Regex Block();

    private static string Doc()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "CHARACTER-AUTHORING.md");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException("docs/CHARACTER-AUTHORING.md not found above " + AppContext.BaseDirectory);
    }

    [Theory]
    [MemberData(nameof(Enums))]
    public void ValueList_MatchesTheEnum(string name)
    {
        var lists = Block().Matches(Doc()).ToDictionary(m => m.Groups["name"].Value, m => m.Groups["list"].Value);
        var expected = string.Join(", ", Enum.GetNames(Types[name]));
        Assert.True(lists.TryGetValue(name, out var actual), $"docs/CHARACTER-AUTHORING.md has no list for {name}");
        Assert.Equal(expected, actual);
    }
}
