using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;

namespace FollowerForge.Ui;

/// <summary>
/// The Story &amp; lines page: who she is (CharacterSpec), her own lines (DialogueLine), what she
/// remarks on (CommentaryLine) and how she warms to the player (AffinitySpec).
///
/// Everything here is held as the records it was loaded as and changed one field at a time with
/// <c>with</c>. A control the user never touches never rewrites anything, so a field the page has
/// no control for — or a value outside a control's range — survives the round trip untouched.
/// The lines stay in their loaded order; grouping, filtering and searching are only views.
/// </summary>
public partial class WizardWindow
{
    private enum StoryView { Character, Lines, Commentary, Affinity }

    private const string CommentaryList = "/Commentary/Lines";

    private StoryView _storyView = StoryView.Character;

    /// <summary>The profile the window was opened from; what it cannot show is carried from here.</summary>
    private FollowerProfile? _opened;

    /// <summary>Where that profile lives, for the commands in the authoring brief.</summary>
    private string? _openedPath;

    private CharacterSpec _character = new();
    private CommentarySpec _commentary = new();
    private AffinitySpec _affinity = new();
    private readonly List<CommentaryLine> _commentaryLines = [];

    /// <summary>Position of the line in the editor, in the active list; -1 when none.</summary>
    private int _editing = -1;

    /// <summary>True while controls are being filled from a record: their events must not write back.</summary>
    private bool _loadingStory;

    private bool _selectingLine;

    private bool CommentaryMode => _storyView == StoryView.Commentary;

    private int ActiveCount => CommentaryMode ? _commentaryLines.Count : _lines.Count;

    // ---------- set-up ----------

    private void InitializeStory()
    {
        _loadingStory = true;
        try
        {
            Ctl<ComboBox>("LineEventBox").ItemsSource = LineVocabulary.Events;
            Ctl<ComboBox>("LineEmotionBox").ItemsSource = LineVocabulary.Emotions;
            Ctl<ComboBox>("LineTimeBox").ItemsSource = LineVocabulary.Times;
            Ctl<ComboBox>("LineWeatherBox").ItemsSource = LineVocabulary.Weathers;
            Ctl<ComboBox>("LineInteriorBox").ItemsSource = LineVocabulary.TriState("Only indoors", "Only outdoors");
            Ctl<ComboBox>("LineSneakBox").ItemsSource = LineVocabulary.TriState("Only while you sneak", "Only when you don't");
            Ctl<ComboBox>("LineWeaponBox").ItemsSource = LineVocabulary.TriState("Drawn", "Put away");
            FillPlaceKeywords();
        }
        finally { _loadingStory = false; }
        LoadStoryControls();
        ShowStoryView(StoryView.Character);
    }

    private void ApplyStoryPronouns(FollowerPronouns p)
    {
        _loadingStory = true;
        try
        {
            var trigger = Ctl<ComboBox>("LineTriggerBox");
            trigger.ItemsSource = LineVocabulary.Triggers(p);
            Ctl<ComboBox>("LineCombatBox").ItemsSource =
                LineVocabulary.TriState(p.Fill("Only while {subject} fights"), p.Fill("Only when {subject} isn't"));
            Ctl<ComboBox>("LineFollowingBox").ItemsSource =
                LineVocabulary.TriState(p.Fill("Only while {subject} follows you"), p.Fill("Only when {subject} doesn't"));
        }
        finally { _loadingStory = false; }

        Ctl<TextBlock>("StoryHint").Text = p.Fill("Who {subject} is, what {subject} says and when. Everything here is optional.");
        Ctl<TextBlock>("CharOriginLabel").Text = p.Fill("Where {subject} comes from");
        Ctl<TextBlock>("CharMotivationLabel").Text = p.Fill("What {subject} wants");
        Ctl<TextBlock>("CharSpeechLabel").Text = p.Fill("How {subject} talks");
        Ctl<TextBlock>("CharBackstoryLabel").Text = p.Fill("{Possessive} story");
        Ctl<CheckBox>("CharJournalBox").Content = p.Fill("Give {object} a journal with this story");
        Ctl<TextBlock>("CharSecretHint").Text = p.Fill(
            "Never printed in {possessive} journal. It is only there for whoever writes {possessive} lines.");
        Ctl<TextBlock>("LineCombatLabel").Text = p.Fill("{Subject} is fighting");
        Ctl<TextBlock>("LineFollowingLabel").Text = p.Fill("{Subject} is following you");
        Ctl<TextBlock>("AffinityHint").Text = p.Fill(
            "{Subject} grows closer as you travel and fight together. It never goes down, and a line can "
            + "ask for a level of it.");
        Ctl<TextBlock>("VoiceStoryHint").Text = p.Fill("{Possessive} own lines, remarks and story live on Story & lines.");
        Ctl<TextBox>("LineTextBox").PlaceholderText = WizardCopy.WhatSheSays(p);
        if (_ready && _editing >= 0) PopulateEditor();
    }

    /// <summary>LocType keywords, for lines that only apply in a kind of place.</summary>
    private void FillPlaceKeywords()
    {
        var box = Ctl<ComboBox>("LinePlaceBox");
        var keep = _editing >= 0 ? CurrentContext().LocationKeyword?.FormKey : null;
        var was = _loadingStory;
        _loadingStory = true;
        try
        {
            box.ItemsSource = PlaceKeywordItems(keep);
            SelectPlaceKeyword(keep);
        }
        finally { _loadingStory = was; }
    }

    private List<object> PlaceKeywordItems(string? mustInclude)
    {
        var items = new List<object> { "Anywhere" };
        items.AddRange(_placeKeywords);
        // A keyword from a mod that is not loaded right now is still hers: show it, do not drop it.
        if (mustInclude is not null && !_placeKeywords.Any(k => k.FormKey.Equals(mustInclude, StringComparison.OrdinalIgnoreCase)))
            items.Add(new PickerItem($"{mustInclude} (not in your load order)", mustInclude, null));
        return items;
    }

    private void SelectPlaceKeyword(string? formKey)
    {
        var box = Ctl<ComboBox>("LinePlaceBox");
        var items = box.ItemsSource as List<object> ?? [];
        if (formKey is not null && !items.OfType<PickerItem>().Any(k => k.FormKey.Equals(formKey, StringComparison.OrdinalIgnoreCase)))
        {
            items = PlaceKeywordItems(formKey);
            box.ItemsSource = items;
        }
        box.SelectedItem = formKey is null
            ? items[0]
            : items.OfType<PickerItem>().First(k => k.FormKey.Equals(formKey, StringComparison.OrdinalIgnoreCase));
    }

    private string? KeywordName(string formKey) =>
        _placeKeywords.FirstOrDefault(k => k.FormKey.Equals(formKey, StringComparison.OrdinalIgnoreCase))?.Display;

    // ---------- loading and the summary ----------

    /// <summary>Takes her story from <paramref name="profile"/> as the records themselves.</summary>
    private void LoadStory(FollowerProfile profile)
    {
        _character = profile.Character;
        _commentary = profile.Commentary;
        _affinity = profile.Affinity;
        _lines.Clear();
        _lines.AddRange(profile.Dialogue.Lines);
        _commentaryLines.Clear();
        _commentaryLines.AddRange(profile.Commentary.Lines);
        _editing = -1;
        _loadingStory = true;
        try { Ctl<CheckBox>("SynthesizeBox").IsChecked = profile.Dialogue.Synthesize; }
        finally { _loadingStory = false; }
        LoadStoryControls();
        RefreshLineList();
    }

    private void LoadStoryControls()
    {
        _loadingStory = true;
        try
        {
            var c = _character;
            Ctl<TextBox>("CharSummaryBox").Text = c.Summary ?? "";
            Ctl<TextBox>("CharOriginBox").Text = c.Origin ?? "";
            Ctl<TextBox>("CharMotivationBox").Text = c.Motivation ?? "";
            Ctl<TextBox>("CharSpeechBox").Text = c.SpeechStyle ?? "";
            Ctl<TextBox>("CharBackstoryBox").Text = c.Backstory ?? "";
            Ctl<TextBox>("CharSecretBox").Text = c.Secret ?? "";
            Ctl<TextBox>("CharTraitsBox").Text = string.Join(", ", c.Traits);
            Ctl<TextBox>("CharLikesBox").Text = string.Join(", ", c.Likes);
            Ctl<TextBox>("CharDislikesBox").Text = string.Join(", ", c.Dislikes);
            Ctl<TextBox>("CharTagsBox").Text = string.Join(", ", c.Tags);
            Ctl<CheckBox>("CharJournalBox").IsChecked = c.GiveJournal;

            Ctl<NumericUpDown>("ComAmbientBox").Value = _commentary.AmbientIntervalMinutes;
            Ctl<NumericUpDown>("ComCooldownBox").Value = _commentary.CooldownSeconds;
            Ctl<NumericUpDown>("ComLowHealthBox").Value = _commentary.PlayerLowHealthPercent;
            Ctl<NumericUpDown>("ComDistanceBox").Value = _commentary.MaxDistance;

            var a = _affinity;
            Ctl<ToggleSwitch>("AffinityEnabledBox").IsChecked = a.Enabled;
            Ctl<NumericUpDown>("AffStartBox").Value = a.Start;
            Ctl<NumericUpDown>("AffMaxBox").Value = a.Max;
            Ctl<NumericUpDown>("AffCombatBox").Value = a.PerCombatWon;
            Ctl<NumericUpDown>("AffDayBox").Value = a.PerDayTogether;
            Ctl<NumericUpDown>("AffLevelBox").Value = a.PerLevelUp;
            Ctl<NumericUpDown>("AffPlaceBox").Value = a.PerLocationDiscovered;
        }
        finally { _loadingStory = false; }
        RenderThresholds();
        Ctl<Border>("AffinityOptions").Opacity = _affinity.Enabled ? 1 : 0.55;
        Ctl<Border>("AffinityLevelsCard").Opacity = _affinity.Enabled ? 1 : 0.55;
    }

    /// <summary>"6 lines · 3 remarks · affinity on", or empty when the story is untouched.</summary>
    private string StorySummary()
    {
        var parts = new List<string>();
        if (_lines.Count > 0) parts.Add($"{_lines.Count} line{(_lines.Count == 1 ? "" : "s")}");
        if (_commentaryLines.Count > 0) parts.Add($"{_commentaryLines.Count} remark{(_commentaryLines.Count == 1 ? "" : "s")}");
        if (_affinity.Enabled) parts.Add("affinity on");
        if (!string.IsNullOrWhiteSpace(_character.Backstory)) parts.Add(_character.WantsJournal ? "backstory + journal" : "backstory");
        return parts.Count == 0 ? "(nothing yet — all optional)" : string.Join(" · ", parts);
    }

    /// <summary>Lines that will not build as they are: nothing typed, or a sentence past the limit.</summary>
    private int StoryProblemCount() =>
        _lines.Count(l => LineProblem(l.SpokenResponses()) is not null)
        + _commentaryLines.Count(l => LineProblem(l.SpokenResponses()) is not null);

    private static string? LineProblem(IReadOnlyList<ResponseLine> spoken)
    {
        if (spoken.All(r => string.IsNullOrWhiteSpace(r.Text))) return "empty";
        if (spoken.Any(r => r.Text.Length > ProfileLinter.MaxLineLength)) return "long";
        return null;
    }

    private bool HasStory =>
        _lines.Count > 0 || _commentaryLines.Count > 0 || _affinity.Enabled
        || !string.IsNullOrWhiteSpace(_character.Summary) || !string.IsNullOrWhiteSpace(_character.Backstory);

    // ---------- segments ----------

    private void OnStorySegment(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string tag }) return;
        ShowStoryView(tag switch
        {
            "lines" => StoryView.Lines,
            "commentary" => StoryView.Commentary,
            "affinity" => StoryView.Affinity,
            _ => StoryView.Character,
        });
    }

    private void ShowStoryView(StoryView view)
    {
        var changedList = (view == StoryView.Commentary) != CommentaryMode;
        _storyView = view;
        Ctl<Button>("StorySegCharacter").Classes.Set("active", view == StoryView.Character);
        Ctl<Button>("StorySegLines").Classes.Set("active", view == StoryView.Lines);
        Ctl<Button>("StorySegCommentary").Classes.Set("active", view == StoryView.Commentary);
        Ctl<Button>("StorySegAffinity").Classes.Set("active", view == StoryView.Affinity);
        Ctl<Control>("StoryCharacterView").IsVisible = view == StoryView.Character;
        Ctl<Control>("StoryLinesView").IsVisible = view is StoryView.Lines or StoryView.Commentary;
        Ctl<Control>("StoryAffinityView").IsVisible = view == StoryView.Affinity;

        var lines = view is StoryView.Lines or StoryView.Commentary;
        Ctl<Control>("LinesSynthRow").IsVisible = view == StoryView.Lines;
        Ctl<Control>("CommentaryTimingExpander").IsVisible = view == StoryView.Commentary;
        Ctl<Control>("LineTriggerPanel").IsVisible = view == StoryView.Lines;
        Ctl<Control>("LineEventPanel").IsVisible = view == StoryView.Commentary;
        Ctl<Control>("LineIdPanel").IsVisible = view == StoryView.Lines;
        Ctl<Control>("LineFollowUpPanel").IsVisible = view == StoryView.Lines;
        Ctl<TextBox>("LineSearch").PlaceholderText = view == StoryView.Commentary ? "Search remarks…" : "Search lines…";
        ToolTip.SetTip(Ctl<Button>("AddLineButton"), view == StoryView.Commentary ? "Add a remark" : "Add a line");
        if (lines)
        {
            if (changedList)
            {
                _editing = -1;
                Ctl<TextBox>("LineSearch").Text = "";
            }
            RefreshLineList();
        }
    }

    // ---------- the list ----------

    private IReadOnlyList<ResponseLine> SpokenAt(int index) =>
        CommentaryMode ? _commentaryLines[index].SpokenResponses() : _lines[index].SpokenResponses();

    private LineContext ContextAt(int index) =>
        CommentaryMode ? _commentaryLines[index].Context : _lines[index].Context;

    private LineContext CurrentContext() => ContextAt(_editing);

    /// <summary>Trigger or event as a number, which is also the group order on the list.</summary>
    private int GroupAt(int index) =>
        CommentaryMode ? (int)_commentaryLines[index].Event : (int)_lines[index].Trigger;

    private string GroupLabel(int group) =>
        CommentaryMode
            ? LineVocabulary.EventLabel((CommentaryEvent)group)
            : LineVocabulary.TriggerLabel((DialogueTrigger)group, CurrentPronouns);

    private string ChipAt(int index)
    {
        if (!CommentaryMode && _lines[index] is { Trigger: DialogueTrigger.PlayerTopic } topic)
            return string.IsNullOrWhiteSpace(topic.Prompt) ? "Topic: (no prompt yet)" : "Topic: " + topic.Prompt;
        return GroupLabel(GroupAt(index));
    }

    private LineRow RowAt(int index)
    {
        var spoken = SpokenAt(index);
        var first = spoken.FirstOrDefault()?.Text ?? "";
        var text = string.IsNullOrWhiteSpace(first) ? "(nothing typed yet)" : first;
        if (spoken.Count > 1) text += $"   (+{spoken.Count - 1} more)";
        var conditions = LineVocabulary.Summary(ContextAt(index), KeywordName, CurrentPronouns);
        return new LineRow(index, ChipAt(index), text, conditions, LineProblem(spoken) == "long");
    }

    private bool Matches(int index, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        bool Has(string? s) => s?.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) == true;
        if (SpokenAt(index).Any(r => Has(r.Text))) return true;
        return !CommentaryMode && (Has(_lines[index].Prompt) || Has(_lines[index].Id));
    }

    private void OnLineSearch(object? sender, Avalonia.Input.KeyEventArgs e) =>
        Debounce("lines", () => RefreshLineList());

    private void OnLineFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loadingStory) return;
        RefreshLineList();
    }

    /// <summary>
    /// Rebuilds the visible rows: grouped by trigger (or event), filtered and searched. The
    /// underlying list is never reordered.
    /// </summary>
    private void RefreshLineList(int? select = null)
    {
        if (!_ready) return;
        var total = ActiveCount;
        var filterBox = Ctl<ComboBox>("LineFilterBox");
        var wanted = (filterBox.SelectedItem as Choice<int?>)?.Value;

        // The filter lists only the groups that have lines, each with its count.
        var groups = Enumerable.Range(0, total).GroupBy(GroupAt).OrderBy(g => g.Key)
            .Select(g => new Choice<int?>(g.Key, $"{GroupLabel(g.Key)}  ({g.Count()})")).ToList();
        if (wanted is { } w && groups.All(g => g.Value != w)) wanted = null;
        var choices = new List<Choice<int?>> { new(null, CommentaryMode ? $"Every event  ({total})" : $"Every trigger  ({total})") };
        choices.AddRange(groups);
        _loadingStory = true;
        try
        {
            filterBox.ItemsSource = choices;
            filterBox.SelectedItem = choices.First(c => c.Value == wanted);
        }
        finally { _loadingStory = false; }

        var query = Ctl<TextBox>("LineSearch").Text;
        var rows = Enumerable.Range(0, total)
            .Where(i => (wanted is null || GroupAt(i) == wanted) && Matches(i, query))
            .OrderBy(GroupAt).ThenBy(i => i)
            .Select(RowAt)
            .ToList();

        var noun = CommentaryMode ? "REMARK" : "LINE";
        Ctl<TextBlock>("LineCountText").Text = rows.Count == total
            ? $"{total} {noun}{(total == 1 ? "" : "S")}"
            : $"{rows.Count} OF {total} {noun}S";
        var empty = Ctl<TextBlock>("LineListEmpty");
        empty.IsVisible = rows.Count == 0;
        empty.Text = total == 0
            ? (CommentaryMode
                ? CurrentPronouns.Fill("No remarks yet. Press + to have {object} react to a place, a fight or the time of day.")
                : CurrentPronouns.Fill("No lines yet. Press + to write {possessive} first, or Import a table."))
            : "Nothing matches.";

        var list = Ctl<ListBox>("LineList");
        _selectingLine = true;
        try
        {
            list.ItemsSource = rows;
            var want = select ?? _editing;
            list.SelectedItem = rows.FirstOrDefault(r => r.Index == want);
        }
        finally { _selectingLine = false; }

        _editing = list.SelectedItem is LineRow row ? row.Index : -1;
        if (list.SelectedItem is not null) list.ScrollIntoView(list.SelectedItem);
        PopulateEditor();
        RefreshWorkspaceChrome();
    }

    private void OnLineSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _selectingLine) return;
        _editing = Ctl<ListBox>("LineList").SelectedItem is LineRow row ? row.Index : -1;
        PopulateEditor();
        // Another line starts at its trigger and text, not wherever the last one was scrolled to.
        Ctl<ScrollViewer>("LineEditorScroll").Offset = default;
    }

    private void RepaintEditingRow()
    {
        if (_editing < 0) return;
        if (Ctl<ListBox>("LineList").ItemsSource is IEnumerable<LineRow> rows
            && rows.FirstOrDefault(r => r.Index == _editing) is { } row)
        {
            var fresh = RowAt(_editing);
            row.Update(fresh.Chip, fresh.Text, fresh.Conditions, fresh.TooLong);
        }
    }

    private void OnAddLine(object? sender, RoutedEventArgs e)
    {
        if (_storyView is not (StoryView.Lines or StoryView.Commentary)) ShowStoryView(StoryView.Lines);
        var group = (Ctl<ComboBox>("LineFilterBox").SelectedItem as Choice<int?>)?.Value;
        int index;
        if (CommentaryMode)
        {
            _commentaryLines.Add(new CommentaryLine { Event = group is { } g ? (CommentaryEvent)g : CommentaryEvent.Ambient });
            index = _commentaryLines.Count - 1;
        }
        else
        {
            _lines.Add(new DialogueLine { Trigger = group is { } g ? (DialogueTrigger)g : DialogueTrigger.Hello });
            index = _lines.Count - 1;
        }
        Ctl<TextBox>("LineSearch").Text = "";
        RefreshLineList(select: index);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Ctl<TextBox>("LineTextBox").Focus());
    }

    private void OnDuplicateLine(object? sender, RoutedEventArgs e)
    {
        if (_editing < 0 || _editing >= ActiveCount) return;
        var at = _editing + 1;
        if (CommentaryMode) _commentaryLines.Insert(at, _commentaryLines[_editing] with { });
        // An id names one line; the copy starts without one so follow-ups stay unambiguous.
        else _lines.Insert(at, _lines[_editing] with { Id = null });
        RefreshLineList(select: at);
    }

    private void OnRemoveLine(object? sender, RoutedEventArgs e)
    {
        if (_editing < 0 || _editing >= ActiveCount) return;
        var at = _editing;
        if (CommentaryMode) _commentaryLines.RemoveAt(at);
        else _lines.RemoveAt(at);
        _editing = -1;
        RefreshLineList(select: Math.Min(at, ActiveCount - 1));
        SetStatus(CommentaryMode ? "Remark deleted." : "Line deleted.");
    }

    // ---------- the editor ----------

    /// <summary>Fills the editor from the selected line. Never writes anything back.</summary>
    private void PopulateEditor()
    {
        var has = _editing >= 0 && _editing < ActiveCount;
        Ctl<Control>("LineEditorScroll").IsVisible = has;
        Ctl<Control>("LineEditorEmpty").IsVisible = !has;
        Ctl<Button>("DuplicateLineButton").IsEnabled = has;
        Ctl<Button>("DeleteLineButton").IsEnabled = has;
        if (!has) return;

        _loadingStory = true;
        try
        {
            var spoken = SpokenAt(_editing);
            var first = spoken[0];
            if (CommentaryMode)
            {
                var line = _commentaryLines[_editing];
                SelectChoice(Ctl<ComboBox>("LineEventBox"), line.Event);
                Ctl<Control>("LinePromptPanel").IsVisible = false;
            }
            else
            {
                var line = _lines[_editing];
                SelectChoice(Ctl<ComboBox>("LineTriggerBox"), line.Trigger);
                Ctl<TextBox>("LinePromptBox").Text = line.Prompt ?? "";
                Ctl<Control>("LinePromptPanel").IsVisible = line.Trigger == DialogueTrigger.PlayerTopic || line.Prompt is not null;
                Ctl<TextBox>("LineIdBox").Text = line.Id ?? "";
            }
            Ctl<TextBox>("LineTextBox").Text = first.Text;
            SelectChoice(Ctl<ComboBox>("LineEmotionBox"), first.Emotion);
            Ctl<NumericUpDown>("LineEmotionValueBox").Value = first.EmotionValue;
            PopulateContext(ContextAt(_editing));
        }
        finally { _loadingStory = false; }

        RenderResponses();
        RenderFollowUps();
        RefreshLineHints();
    }

    private void PopulateContext(LineContext c)
    {
        SelectPlaceKeyword(c.LocationKeyword?.FormKey);
        SelectChoice(Ctl<ComboBox>("LineInteriorBox"), c.Interior);
        SelectChoice(Ctl<ComboBox>("LineTimeBox"), c.Time);
        SelectChoice(Ctl<ComboBox>("LineWeatherBox"), c.Weather);
        SelectChoice(Ctl<ComboBox>("LineSneakBox"), c.PlayerSneaking);
        SelectChoice(Ctl<ComboBox>("LineWeaponBox"), c.PlayerWeaponDrawn);
        SelectChoice(Ctl<ComboBox>("LineCombatBox"), c.InCombat);
        SelectChoice(Ctl<ComboBox>("LineFollowingBox"), c.IsFollowing);
        Ctl<NumericUpDown>("LineMinAffinityBox").Value = c.MinAffinity;
        Ctl<NumericUpDown>("LineMaxAffinityBox").Value = c.MaxAffinity;
        Ctl<NumericUpDown>("LineChanceBox").Value = c.ChancePercent;
        Ctl<NumericUpDown>("LineCooldownBox").Value = c.CooldownHours is { } h ? (decimal)h : null;
        Ctl<CheckBox>("LineOnceBox").IsChecked = c.OncePerGame;
    }

    private static void SelectChoice<T>(ComboBox box, T value)
    {
        var items = box.ItemsSource as IEnumerable<Choice<T>> ?? [];
        box.SelectedItem = items.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value));
    }

    private static bool TryChoice<T>(ComboBox box, out T value)
    {
        if (box.SelectedItem is Choice<T> choice) { value = choice.Value; return true; }
        value = default!;
        return false;
    }

    /// <summary>The counter, the warnings, the When summary and what the page cannot show.</summary>
    private void RefreshLineHints()
    {
        if (_editing < 0 || _editing >= ActiveCount) return;
        var spoken = SpokenAt(_editing);
        var length = spoken[0].Text.Length;
        var max = ProfileLinter.MaxLineLength;
        var counter = Ctl<TextBlock>("LineCharCount");
        counter.Text = $"{length} / {max}";
        counter.Foreground = length > max
            ? (Avalonia.Media.IBrush?)this.FindResource("WarningBrush")
            : (Avalonia.Media.IBrush?)this.FindResource("MutedTextBrush");

        var warning = Ctl<TextBlock>("LineTextWarning");
        var p = CurrentPronouns;
        string? problem = null;
        if (spoken.Any(r => r.Text.Length > max))
            problem = $"Longer than {max} characters: the subtitle is cut off and lip sync drifts. Split it into a second sentence.";
        else if (string.IsNullOrWhiteSpace(spoken[0].Text))
            problem = WizardCopy.TypeLineFirst(p);
        else if (!CommentaryMode && _lines[_editing] is { Trigger: DialogueTrigger.PlayerTopic } topic && string.IsNullOrWhiteSpace(topic.Prompt))
            problem = "A topic needs the menu entry the player clicks, or it cannot be selected.";
        warning.Text = problem ?? "";
        warning.IsVisible = problem is not null;

        var context = ContextAt(_editing);
        var summary = LineVocabulary.Summary(context, KeywordName, p);
        Ctl<TextBlock>("LineWhenSummary").Text = summary.Length == 0 ? "Always" : summary;
        var other = LineVocabulary.WithoutControl(context);
        var otherBlock = Ctl<TextBlock>("LineOtherConditions");
        otherBlock.Text = other.Count == 0 ? "" : "Also kept, with no control here: " + string.Join("; ", other) + ".";
        otherBlock.IsVisible = other.Count > 0;
        Ctl<TextBlock>("LineError").IsVisible = false;
    }

    /// <summary>Changes the line in the editor and repaints its row; the only way lines are written.</summary>
    private void EditLine(Func<DialogueLine, DialogueLine> dialogue, Func<CommentaryLine, CommentaryLine> commentary)
    {
        if (!_ready || _loadingStory || _editing < 0 || _editing >= ActiveCount) return;
        if (CommentaryMode) _commentaryLines[_editing] = commentary(_commentaryLines[_editing]);
        else _lines[_editing] = dialogue(_lines[_editing]);
        RepaintEditingRow();
        RefreshLineHints();
        RefreshWorkspaceChrome();
    }

    private void EditContext(Func<LineContext, LineContext> change) =>
        EditLine(l => l with { Context = change(l.Context) }, l => l with { Context = change(l.Context) });

    private static ResponseLine Apply(ResponseLine r, string? text, LineEmotion? emotion, uint? strength) =>
        r with { Text = text ?? r.Text, Emotion = emotion ?? r.Emotion, EmotionValue = strength ?? r.EmotionValue };

    private static IReadOnlyList<ResponseLine> ReplaceAt(IReadOnlyList<ResponseLine> list, int index, ResponseLine value)
    {
        var copy = list.ToList();
        copy[index] = value;
        return copy;
    }

    /// <summary>
    /// The first spoken sentence: Text/Emotion/EmotionValue on a plain line, or Responses[0] on a
    /// line that already says several sentences in a row (Responses then replace Text).
    /// </summary>
    private void EditFirstSentence(string? text = null, LineEmotion? emotion = null, uint? strength = null) =>
        EditLine(
            l => l.Responses.Count > 0
                ? l with { Responses = ReplaceAt(l.Responses, 0, Apply(l.Responses[0], text, emotion, strength)) }
                : l with { Text = text ?? l.Text, Emotion = emotion ?? l.Emotion, EmotionValue = strength ?? l.EmotionValue },
            l => l.Responses.Count > 0
                ? l with { Responses = ReplaceAt(l.Responses, 0, Apply(l.Responses[0], text, emotion, strength)) }
                : l with { Text = text ?? l.Text, Emotion = emotion ?? l.Emotion, EmotionValue = strength ?? l.EmotionValue });

    private void OnLineTyped(object? sender, TextChangedEventArgs e)
    {
        if (!_ready || _loadingStory || sender is not TextBox box) return;
        var text = box.Text ?? "";
        switch (box.Name)
        {
            case "LineTextBox":
                EditFirstSentence(text: text);
                break;
            case "LinePromptBox":
                EditLine(l => l with { Prompt = text.Length == 0 ? null : text }, l => l);
                break;
            case "LineIdBox":
                EditLine(l => l with { Id = string.IsNullOrWhiteSpace(text) ? null : text.Trim() }, l => l);
                break;
        }
    }

    private void OnLineFieldChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loadingStory || sender is not ComboBox box || box.SelectedItem is null) return;
        switch (box.Name)
        {
            case "LineTriggerBox" when TryChoice(box, out DialogueTrigger trigger):
                EditLine(l => l with { Trigger = trigger }, l => l);
                // Only a topic the player picks needs a menu entry; the rest are spoken unprompted.
                Ctl<Control>("LinePromptPanel").IsVisible =
                    trigger == DialogueTrigger.PlayerTopic || _lines[_editing].Prompt is not null;
                break;
            case "LineEventBox" when TryChoice(box, out CommentaryEvent ev):
                EditLine(l => l, l => l with { Event = ev });
                break;
            case "LineEmotionBox" when TryChoice(box, out LineEmotion emotion):
                EditFirstSentence(emotion: emotion);
                break;
            case "LinePlaceBox":
                var formKey = (box.SelectedItem as PickerItem)?.FormKey;
                if (!string.Equals(formKey, CurrentContext().LocationKeyword?.FormKey, StringComparison.OrdinalIgnoreCase))
                    EditContext(c => c with { LocationKeyword = formKey is null ? null : new RecordRef(formKey) });
                break;
            case "LineInteriorBox" when TryChoice(box, out bool? inside):
                EditContext(c => c with { Interior = inside });
                break;
            case "LineTimeBox" when TryChoice(box, out TimeOfDay time):
                EditContext(c => c with { Time = time });
                break;
            case "LineWeatherBox" when TryChoice(box, out WeatherKind weather):
                EditContext(c => c with { Weather = weather });
                break;
            case "LineSneakBox" when TryChoice(box, out bool? sneaking):
                EditContext(c => c with { PlayerSneaking = sneaking });
                break;
            case "LineWeaponBox" when TryChoice(box, out bool? drawn):
                EditContext(c => c with { PlayerWeaponDrawn = drawn });
                break;
            case "LineCombatBox" when TryChoice(box, out bool? fighting):
                EditContext(c => c with { InCombat = fighting });
                break;
            case "LineFollowingBox" when TryChoice(box, out bool? following):
                EditContext(c => c with { IsFollowing = following });
                break;
        }
    }

    private void OnLineNumberChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_ready || _loadingStory || sender is not NumericUpDown box) return;
        int? whole = e.NewValue is { } v ? (int)v : null;
        switch (box.Name)
        {
            case "LineEmotionValueBox":
                EditFirstSentence(strength: (uint)Math.Clamp(whole ?? 50, 0, 100));
                break;
            case "LineMinAffinityBox":
                EditContext(c => c with { MinAffinity = whole });
                break;
            case "LineMaxAffinityBox":
                EditContext(c => c with { MaxAffinity = whole });
                break;
            case "LineChanceBox":
                EditContext(c => c with { ChancePercent = whole });
                break;
            case "LineCooldownBox":
                EditContext(c => c with { CooldownHours = e.NewValue is { } h ? (float)h : null });
                break;
        }
    }

    private void OnLineToggled(object? sender, RoutedEventArgs e)
    {
        if (!_ready || _loadingStory) return;
        var once = Ctl<CheckBox>("LineOnceBox").IsChecked == true;
        EditContext(c => c with { OncePerGame = once });
    }

    // ---------- extra sentences ----------

    private void RenderResponses()
    {
        var host = Ctl<StackPanel>("LineResponsesHost");
        host.Children.Clear();
        if (_editing < 0 || _editing >= ActiveCount) return;
        var responses = CommentaryMode ? _commentaryLines[_editing].Responses : _lines[_editing].Responses;
        Ctl<Expander>("LineResponsesExpander").Header = responses.Count > 1
            ? $"More sentences after this one ({responses.Count - 1})"
            : "More sentences after this one";

        for (var i = 1; i < responses.Count; i++)
        {
            var at = i;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,130,Auto"), ColumnSpacing = 8 };
            var text = new TextBox { Text = responses[i].Text, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            text.TextChanged += (_, _) =>
            {
                if (!_loadingStory) EditResponse(at, r => r with { Text = text.Text ?? "" });
            };
            var emotion = new ComboBox { ItemsSource = LineVocabulary.Emotions, VerticalAlignment = VerticalAlignment.Top };
            emotion.SelectedItem = LineVocabulary.Emotions.First(c => c.Value == responses[i].Emotion);
            emotion.SelectionChanged += (_, _) =>
            {
                if (!_loadingStory && emotion.SelectedItem is Choice<LineEmotion> c) EditResponse(at, r => r with { Emotion = c.Value });
            };
            var remove = new Button { Content = "Remove", VerticalAlignment = VerticalAlignment.Top };
            remove.Classes.Add("small");
            ToolTip.SetTip(remove, "Remove this sentence");
            remove.Click += (_, _) => RemoveResponse(at);
            Grid.SetColumn(emotion, 1);
            Grid.SetColumn(remove, 2);
            row.Children.Add(text);
            row.Children.Add(emotion);
            row.Children.Add(remove);
            host.Children.Add(row);
        }
    }

    private void EditResponse(int index, Func<ResponseLine, ResponseLine> change) =>
        EditLine(
            l => index < l.Responses.Count ? l with { Responses = ReplaceAt(l.Responses, index, change(l.Responses[index])) } : l,
            l => index < l.Responses.Count ? l with { Responses = ReplaceAt(l.Responses, index, change(l.Responses[index])) } : l);

    private void OnAddResponse(object? sender, RoutedEventArgs e)
    {
        // A plain line becomes a run of sentences only now, when the user asks for a second one.
        static IReadOnlyList<ResponseLine> Grow(IReadOnlyList<ResponseLine> responses, string text, LineEmotion emotion, uint value) =>
            responses.Count > 0
                ? [.. responses, new ResponseLine { Text = "" }]
                : [new ResponseLine { Text = text, Emotion = emotion, EmotionValue = value }, new ResponseLine { Text = "" }];
        EditLine(
            l => l with { Responses = Grow(l.Responses, l.Text, l.Emotion, l.EmotionValue) },
            l => l with { Responses = Grow(l.Responses, l.Text, l.Emotion, l.EmotionValue) });
        Ctl<Expander>("LineResponsesExpander").IsExpanded = true;
        RenderResponses();
    }

    private void RemoveResponse(int index)
    {
        EditLine(
            l => index < l.Responses.Count ? l with { Responses = l.Responses.Where((_, i) => i != index).ToList() } : l,
            l => index < l.Responses.Count ? l with { Responses = l.Responses.Where((_, i) => i != index).ToList() } : l);
        RenderResponses();
    }

    // ---------- follow-ups ----------

    private void RenderFollowUps()
    {
        var host = Ctl<WrapPanel>("LineFollowUpsHost");
        host.Children.Clear();
        if (CommentaryMode || _editing < 0 || _editing >= _lines.Count) return;
        var line = _lines[_editing];
        foreach (var id in line.FollowUps)
        {
            var target = _lines.FirstOrDefault(l => l.Id == id);
            var chip = new Button
            {
                Content = (target?.Prompt is { Length: > 0 } prompt ? $"{prompt}  ({id})" : id) + "   ✕",
            };
            chip.Classes.Add("small");
            ToolTip.SetTip(chip, target is null ? $"No line has the id '{id}' yet. Click to remove." : "Click to remove this follow-up");
            var captured = id;
            chip.Click += (_, _) =>
            {
                EditLine(l => l with { FollowUps = l.FollowUps.Where(f => f != captured).ToList() }, l => l);
                RenderFollowUps();
            };
            host.Children.Add(chip);
        }

        var candidates = _lines
            .Where(l => l.Trigger == DialogueTrigger.PlayerTopic && !string.IsNullOrWhiteSpace(l.Id)
                        && l.Id != line.Id && !line.FollowUps.Contains(l.Id!))
            .GroupBy(l => l.Id!).Select(g => g.First())
            .Select(l => new Choice<string>(l.Id!, string.IsNullOrWhiteSpace(l.Prompt) ? l.Id! : $"{l.Prompt}  ({l.Id})"))
            .ToList();
        var add = Ctl<ComboBox>("LineFollowUpAdd");
        _loadingStory = true;
        try
        {
            add.ItemsSource = candidates;
            add.SelectedItem = null;
            add.IsEnabled = candidates.Count > 0;
            add.PlaceholderText = candidates.Count > 0
                ? "Add a follow-up topic…"
                : "Give a topic line an id to offer it here";
        }
        finally { _loadingStory = false; }
    }

    private void OnAddFollowUp(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loadingStory || Ctl<ComboBox>("LineFollowUpAdd").SelectedItem is not Choice<string> pick) return;
        EditLine(l => l with { FollowUps = [.. l.FollowUps, pick.Value] }, l => l);
        RenderFollowUps();
    }

    // ---------- character ----------

    private static IReadOnlyList<string> SplitList(string text) =>
        text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private void OnCharacterTyped(object? sender, TextChangedEventArgs e)
    {
        if (!_ready || _loadingStory || sender is not TextBox box) return;
        var text = box.Text ?? "";
        string? Value() => string.IsNullOrWhiteSpace(text) ? null : text;
        _character = box.Name switch
        {
            "CharSummaryBox" => _character with { Summary = Value() },
            "CharOriginBox" => _character with { Origin = Value() },
            "CharMotivationBox" => _character with { Motivation = Value() },
            "CharSpeechBox" => _character with { SpeechStyle = Value() },
            "CharBackstoryBox" => _character with { Backstory = Value() },
            "CharSecretBox" => _character with { Secret = Value() },
            "CharTraitsBox" => _character with { Traits = SplitList(text) },
            "CharLikesBox" => _character with { Likes = SplitList(text) },
            "CharDislikesBox" => _character with { Dislikes = SplitList(text) },
            "CharTagsBox" => _character with { Tags = SplitList(text) },
            _ => _character,
        };
        RefreshWorkspaceChrome();
    }

    private void OnCharacterToggled(object? sender, RoutedEventArgs e)
    {
        if (!_ready || _loadingStory) return;
        _character = _character with { GiveJournal = Ctl<CheckBox>("CharJournalBox").IsChecked == true };
    }

    private void OnSynthToggled(object? sender, RoutedEventArgs e)
    {
        if (_ready && !_loadingStory) RefreshWorkspaceChrome();
    }

    // ---------- commentary timing ----------

    private void OnCommentaryTimingChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_ready || _loadingStory || sender is not NumericUpDown box || e.NewValue is not { } v) return;
        var value = (int)v;
        _commentary = box.Name switch
        {
            "ComAmbientBox" => _commentary with { AmbientIntervalMinutes = value },
            "ComCooldownBox" => _commentary with { CooldownSeconds = value },
            "ComLowHealthBox" => _commentary with { PlayerLowHealthPercent = value },
            "ComDistanceBox" => _commentary with { MaxDistance = value },
            _ => _commentary,
        };
    }

    // ---------- affinity ----------

    private void OnAffinityToggled(object? sender, RoutedEventArgs e)
    {
        if (!_ready || _loadingStory) return;
        _affinity = _affinity with { Enabled = Ctl<ToggleSwitch>("AffinityEnabledBox").IsChecked == true };
        Ctl<Border>("AffinityOptions").Opacity = _affinity.Enabled ? 1 : 0.55;
        Ctl<Border>("AffinityLevelsCard").Opacity = _affinity.Enabled ? 1 : 0.55;
        RefreshWorkspaceChrome();
    }

    private void OnAffinityNumberChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_ready || _loadingStory || sender is not NumericUpDown box || e.NewValue is not { } v) return;
        var value = (int)v;
        _affinity = box.Name switch
        {
            "AffStartBox" => _affinity with { Start = value },
            "AffMaxBox" => _affinity with { Max = value },
            "AffCombatBox" => _affinity with { PerCombatWon = value },
            "AffDayBox" => _affinity with { PerDayTogether = value },
            "AffLevelBox" => _affinity with { PerLevelUp = value },
            "AffPlaceBox" => _affinity with { PerLocationDiscovered = value },
            _ => _affinity,
        };
    }

    private void RenderThresholds()
    {
        var host = Ctl<StackPanel>("AffThresholdsHost");
        host.Children.Clear();
        for (var i = 0; i < _affinity.Thresholds.Count; i++)
        {
            var at = i;
            var level = _affinity.Thresholds[i];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,150,Auto"), ColumnSpacing = 8 };
            var name = new TextBox { Text = level.Name, PlaceholderText = "Level name" };
            name.TextChanged += (_, _) => EditThreshold(at, t => t with { Name = name.Text ?? "" });
            var rank = new NumericUpDown { Minimum = 0, Maximum = 100, Value = level.Rank, FormatString = "0", MinWidth = 150 };
            rank.ValueChanged += (_, args) =>
            {
                if (args.NewValue is { } r) EditThreshold(at, t => t with { Rank = (int)r });
            };
            var remove = new Button { Content = "Remove" };
            remove.Classes.Add("small");
            ToolTip.SetTip(remove, "Remove this level");
            remove.Click += (_, _) =>
            {
                _affinity = _affinity with { Thresholds = _affinity.Thresholds.Where((_, j) => j != at).ToList() };
                RenderThresholds();
            };
            Grid.SetColumn(rank, 1);
            Grid.SetColumn(remove, 2);
            row.Children.Add(name);
            row.Children.Add(rank);
            row.Children.Add(remove);
            host.Children.Add(row);
        }
    }

    private void EditThreshold(int index, Func<AffinityThreshold, AffinityThreshold> change)
    {
        if (!_ready || _loadingStory || index >= _affinity.Thresholds.Count) return;
        var copy = _affinity.Thresholds.ToList();
        copy[index] = change(copy[index]);
        _affinity = _affinity with { Thresholds = copy };
    }

    private void OnAddThreshold(object? sender, RoutedEventArgs e)
    {
        var top = _affinity.Thresholds.Count == 0 ? 0 : _affinity.Thresholds.Max(t => t.Rank);
        _affinity = _affinity with
        {
            Thresholds = [.. _affinity.Thresholds, new AffinityThreshold { Name = "New level", Rank = Math.Min(100, top + 10) }],
        };
        RenderThresholds();
    }

    // ---------- import, export and the authoring brief ----------

    private string ActiveListPointer => CommentaryMode ? CommentaryList : DialogueTable.DefaultList;

    private async void OnExportLines(object? sender, RoutedEventArgs e)
    {
        try
        {
            var remarks = CommentaryMode;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = remarks ? "Export her remarks as a table" : "Export her lines as a table",
                SuggestedFileName = remarks ? "remarks.csv" : "lines.csv",
                DefaultExtension = "csv",
                FileTypeChoices =
                [
                    new FilePickerFileType("CSV table") { Patterns = ["*.csv"] },
                    new FilePickerFileType("JSON rows") { Patterns = ["*.json"] },
                ],
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            var rows = DialogueTable.Export(BuildProfile(), remarks ? CommentaryList : DialogueTable.DefaultList, out var columns);
            var text = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? DialogueTable.ToJson(rows)
                : DialogueTable.ToCsv(columns, rows);
            await File.WriteAllTextAsync(path, text);
            SetStatus($"Exported {rows.Count} {(remarks ? "remark" : "line")}(s) to {Path.GetFileName(path)}.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not export lines");
            SetStatus("Could not export: " + ex.Message);
        }
    }

    /// <summary>
    /// Reads a CSV or JSON table through the same importer as <c>fforge lines import</c> and adds
    /// its rows after the lines already here. Nothing changes when any row is unusable.
    /// </summary>
    private async void OnImportLines(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_storyView is not (StoryView.Lines or StoryView.Commentary)) ShowStoryView(StoryView.Lines);
            var remarks = CommentaryMode;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = remarks ? "Import remarks from a table" : "Import lines from a table",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Line table") { Patterns = ["*.csv", "*.json"] }],
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;

            var text = await File.ReadAllTextAsync(path);
            var rows = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? DialogueTable.FromJson(text)
                : DialogueTable.FromCsv(text);
            var problems = new List<DialogueTableProblem>();
            var ignored = new List<string>();
            var pointer = remarks ? CommentaryList : DialogueTable.DefaultList;
            var result = DialogueTable.Import(BuildProfile(), pointer, rows, append: true, problems, ignored);
            if (result is null)
            {
                SetStatus("Nothing was imported. " + string.Join("  ",
                    problems.Take(3).Select(p => $"Row {p.Row}, {p.Column}: {p.Message}"))
                    + (problems.Count > 3 ? $"  (+{problems.Count - 3} more)" : ""));
                return;
            }

            // The importer returns the whole list; only the new tail is taken, so the lines
            // already here stay the very records they were.
            int added;
            if (remarks)
            {
                var fresh = result.Commentary.Lines.Skip(_commentaryLines.Count).ToList();
                _commentaryLines.AddRange(fresh);
                added = fresh.Count;
            }
            else
            {
                var fresh = result.Dialogue.Lines.Skip(_lines.Count).ToList();
                _lines.AddRange(fresh);
                added = fresh.Count;
            }
            RefreshLineList(select: ActiveCount - added);
            SetStatus($"Imported {added} {(remarks ? "remark" : "line")}(s) from {Path.GetFileName(path)}."
                      + (ignored.Count > 0 ? $" Ignored column(s): {string.Join(", ", ignored)}." : ""));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not import lines");
            SetStatus("Could not import: " + ex.Message);
        }
    }

    private async void OnCopyBrief(object? sender, RoutedEventArgs e)
    {
        try
        {
            var profile = BuildProfile();
            var hint = _openedPath ?? (string.IsNullOrWhiteSpace(profile.Name) ? "follower" : profile.Name.Trim()) + ".json";
            var brief = AuthoringBrief.Render(profile, hint);
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                SetStatus("No clipboard available on this system.");
                return;
            }
            await clipboard.SetTextAsync(brief);
            SetStatus(_openedPath is null
                ? "Authoring brief copied. Save draft… first so its import commands point at a real file."
                : "Authoring brief copied. Paste it wherever her lines get written, then import the table it returns.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not copy the authoring brief");
            SetStatus("Could not copy the brief: " + ex.Message);
        }
    }
}
