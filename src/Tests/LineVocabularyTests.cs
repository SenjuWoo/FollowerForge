using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.Ui;

namespace FollowerForge.Tests;

/// <summary>
/// The Story page's combo boxes are filled from <see cref="LineVocabulary"/> and read back through
/// each choice's value, so no index is ever cast to an enum (the 3.7.1 relationship bug). These pin
/// that every enum value is offered exactly once, in declaration order, and that the plain-words
/// condition summary says what the line actually requires.
/// </summary>
public sealed class LineVocabularyTests
{
    [Fact]
    public void Every_trigger_event_time_weather_and_emotion_is_offered_once_in_enum_order()
    {
        var p = FollowerPronouns.Female;
        Assert.Equal(Enum.GetValues<DialogueTrigger>(), LineVocabulary.Triggers(p).Select(c => c.Value));
        Assert.Equal(Enum.GetValues<CommentaryEvent>(), LineVocabulary.Events.Select(c => c.Value));
        Assert.Equal(Enum.GetValues<TimeOfDay>(), LineVocabulary.Times.Select(c => c.Value));
        Assert.Equal(Enum.GetValues<WeatherKind>(), LineVocabulary.Weathers.Select(c => c.Value));
        Assert.Equal(Enum.GetValues<LineEmotion>(), LineVocabulary.Emotions.Select(c => c.Value));
        Assert.Equal(28, LineVocabulary.Triggers(p).Select(c => c.Label).Distinct().Count());
    }

    [Fact]
    public void Trigger_labels_follow_the_followers_pronouns()
    {
        Assert.Equal("When you talk to her", LineVocabulary.TriggerLabel(DialogueTrigger.Hello, FollowerPronouns.Female));
        Assert.Equal("When you talk to him", LineVocabulary.TriggerLabel(DialogueTrigger.Hello, FollowerPronouns.FromFemale(false)));
    }

    [Fact]
    public void A_line_without_conditions_has_an_empty_summary()
    {
        Assert.Equal("", LineVocabulary.Summary(new LineContext()));
        Assert.Empty(LineVocabulary.WithoutControl(new LineContext()));
    }

    [Fact]
    public void The_summary_reads_as_plain_words()
    {
        var context = new LineContext
        {
            Time = TimeOfDay.Night,
            LocationKeyword = new RecordRef("01CB87:Skyrim.esm"),
            MinAffinity = 50,
            OncePerGame = true,
        };
        var summary = LineVocabulary.Summary(context, key => key == "01CB87:Skyrim.esm" ? "Inn" : null);
        Assert.Equal("At night, in an inn, affinity 50+, once per game", summary);
    }

    [Fact]
    public void Conditions_the_page_cannot_edit_are_named_not_hidden()
    {
        var context = new LineContext
        {
            QuestCompleted = new RecordRef("03372B:Skyrim.esm"),
            PlayerIsFemale = true,
            FollowerHealthBelowPercent = 25,
        };
        var other = LineVocabulary.WithoutControl(context);
        Assert.Contains(other, o => o.Contains("03372B:Skyrim.esm"));
        Assert.Contains(other, o => o.Contains("female player"));
        Assert.Contains(other, o => o.Contains("25%"));
    }

    [Fact]
    public void The_authoring_brief_carries_the_vocabulary_columns_and_commands_but_never_the_secret_as_a_line()
    {
        var profile = CharacterTemplates.Sample() with
        {
            Character = new CharacterSpec { Summary = "A sellsword.", Secret = "She once rode with bandits." },
        };
        var brief = AuthoringBrief.Render(profile, "aria.json");

        Assert.Contains("fforge character validate --file \"aria.json\"", brief);
        Assert.Contains("fforge lines import --file \"aria.json\" --from lines.csv --append", brief);
        Assert.Contains("--list /Commentary/Lines", brief);
        foreach (var trigger in Enum.GetNames<DialogueTrigger>()) Assert.Contains(trigger, brief);
        foreach (var column in DialogueTable.Columns(typeof(DialogueLine))) Assert.Contains(column.Name, brief);
        Assert.Contains("never say it outright", brief);
        Assert.Contains(ProfileLinter.MaxLineLength.ToString(), brief);
    }

    [Fact]
    public void Story_and_lines_sits_between_voice_and_combat_and_continue_walks_the_rail()
    {
        var rail = WorkspaceSectionOrder.Rail;
        Assert.Equal(Enum.GetValues<WorkspaceSection>().Length, rail.Distinct().Count());
        Assert.Equal(rail.ToList().IndexOf(WorkspaceSection.VoiceDialogue) + 1, rail.ToList().IndexOf(WorkspaceSection.StoryLines));
        Assert.Equal(WorkspaceSection.CombatSkillsTransformation, WorkspaceSectionOrder.Next(WorkspaceSection.StoryLines));
        Assert.Null(WorkspaceSectionOrder.Next(WorkspaceSection.ReviewValidationBuild));
    }
}
