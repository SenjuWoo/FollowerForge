using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using FollowerForge.AssetIndex;
using FollowerForge.BuildPipeline;
using FollowerForge.Domain;
using FollowerForge.SkyrimRecords;

namespace FollowerForge.Ui;

/// <summary>
/// The frame around the pages: the rail and its status dots, the live character card, Home's
/// follower library, the Place page's categories, settings, remembered expanders, debounced
/// search and the pre-build check. Also the small preview seams the screenshot tool uses.
/// </summary>
public partial class WizardWindow
{
    /// <summary>False in the screenshot tool, so a render never overwrites the user's settings.</summary>
    public static bool PersistUiState { get; set; } = true;

    /// <summary>True in the screenshot tool: no mod setup is read; <see cref="Preview"/> fills the lists.</summary>
    public static bool SkipSetupLoad { get; set; }

    private const double NarrowWidth = 1180;
    private const double CardWidth = 288;

    /// <summary>Her place. Held here, not by the list, so filtering the list can never drop it.</summary>
    private LocationItem? _selectedPlace;
    private bool _restoringPlace;
    private LocationCategory? _placeCategory;
    private bool _cardFloating;
    private bool _previewReady;
    private bool _libraryPreview;
    private bool _findingsPreview;
    private int _precheckGeneration;
    private readonly Dictionary<string, DispatcherTimer> _debounce = [];
    private readonly Dictionary<string, bool> _expanderState = new(StringComparer.Ordinal);

    // ---------- debounce ----------

    /// <summary>Runs <paramref name="action"/> once typing pauses, instead of on every key.</summary>
    private void Debounce(string key, Action action, int milliseconds = 180)
    {
        if (!_debounce.TryGetValue(key, out var timer))
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            _debounce[key] = timer;
        }
        timer.Stop();
        timer.Tick -= OnDebounceTick;
        timer.Tag = action;
        timer.Tick += OnDebounceTick;
        timer.Start();
    }

    private static void OnDebounceTick(object? sender, EventArgs e)
    {
        if (sender is not DispatcherTimer { Tag: Action action } timer) return;
        timer.Stop();
        action();
    }

    // ---------- remembered expanders ----------

    private static string ExpanderStorePath => Path.Combine(
        Path.GetDirectoryName(UiPreferencesStore.DefaultPath)!, "ui-expanders.json");

    /// <summary>Every named expander opens the way the user last left it.</summary>
    private void RememberExpanders()
    {
        if (PersistUiState)
        {
            try
            {
                if (File.Exists(ExpanderStorePath)
                    && JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(ExpanderStorePath)) is { } saved)
                    foreach (var (name, open) in saved) _expanderState[name] = open;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Could not read remembered expanders");
            }
        }

        foreach (var expander in this.GetLogicalDescendants().OfType<Expander>().Where(x => x.Name is { Length: > 0 }))
        {
            if (_expanderState.TryGetValue(expander.Name!, out var open)) expander.IsExpanded = open;
            expander.PropertyChanged += (s, e) =>
            {
                if (e.Property == Expander.IsExpandedProperty && s is Expander x)
                    _expanderState[x.Name!] = x.IsExpanded;
            };
        }
    }

    private void SaveExpanders()
    {
        if (!PersistUiState) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ExpanderStorePath)!);
            File.WriteAllText(ExpanderStorePath, JsonSerializer.Serialize(_expanderState));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not save remembered expanders");
        }
    }

    // ---------- settings ----------

    private void OnOpenSettings(object? sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        CloseCommandPalette();
        Ctl<Grid>("SettingsOverlay").IsVisible = true;
        Ctl<ComboBox>("ThemeBox").Focus();
    }

    private void OnCloseSettings(object? sender, RoutedEventArgs e) => CloseSettings();

    private void CloseSettings()
    {
        if (_ready) Ctl<Grid>("SettingsOverlay").IsVisible = false;
    }

    private void OnSettingsScrimPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender)) CloseSettings();
    }

    private void OnPaletteScrimPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender)) CloseCommandPalette();
    }

    private void OnOpenLogFolder(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(UiLog.Directory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{UiLog.Directory.TrimEnd(Path.DirectorySeparatorChar)}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open the log folder");
            SetStatus("Could not open the log folder: " + ex.Message);
        }
    }

    // ---------- the character card ----------

    private void ApplyCardLayout(double width)
    {
        var narrow = width < NarrowWidth;
        // Home is the library: the draft's card would only repeat the "Continue" strip there.
        var home = _navigator.Current == WorkspaceSection.Studio;
        var docked = !narrow && !home;
        // Hiding the card does not shrink its column: without this the pages kept being measured
        // narrower than the window and got clipped on the right (they never scroll sideways).
        Ctl<Grid>("WorkspaceGrid").ColumnDefinitions[2].Width = new GridLength(docked ? CardWidth : 0);
        if (!narrow || home) _cardFloating = false;
        Ctl<Border>("DossierPanel").IsVisible = docked || _cardFloating;
        Ctl<Button>("DossierToggleButton").IsVisible = narrow && !home;
        Ctl<Button>("DossierCloseButton").IsVisible = narrow;
    }

    private void OnOpenDossier(object? sender, RoutedEventArgs e)
    {
        _cardFloating = true;
        ApplyCardLayout(Bounds.Width > 0 ? Bounds.Width : Width);
    }

    private void OnCloseDossier(object? sender, RoutedEventArgs e) => CloseFloatingCard();

    private void CloseFloatingCard()
    {
        _cardFloating = false;
        ApplyCardLayout(Bounds.Width > 0 ? Bounds.Width : Width);
    }

    private void OnCardBuild(object? sender, RoutedEventArgs e)
    {
        CloseFloatingCard();
        OpenSection(WorkspaceSection.ReviewValidationBuild);
        OnBuild(sender, e);
    }

    /// <summary>An unmet item on the card: open its page and put the cursor on the control that fixes it.</summary>
    private void OnTodoClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: TodoItem todo }) return;
        CloseFloatingCard();
        OpenSection(todo.Section);
        var target = todo.Section switch
        {
            WorkspaceSection.IdentityProgression => "NameBox",
            WorkspaceSection.Appearance => "RaceSearch",
            WorkspaceSection.VoiceDialogue => "VoiceSearch",
            WorkspaceSection.CombatSkillsTransformation => "ClassSearch",
            WorkspaceSection.PlacementRoutines => "PlaceSearch",
            WorkspaceSection.StoryLines => "LineSearch",
            _ => null,
        };
        if (todo.Section == WorkspaceSection.StoryLines) ShowStoryView(StoryView.Lines);
        if (target is not null) Dispatcher.UIThread.Post(() => this.FindControl<Control>(target)?.Focus(), DispatcherPriority.Background);
    }

    /// <summary>True when she keeps a hand-placed position from the profile she was opened from.</summary>
    private bool KeptHandPlacement() =>
        _selectedPlace is null && _opened is not null && FollowerReopen.IsHandPlaced(_opened.Placement);

    private static void SetDot(Border dot, ReadinessLevel? level)
    {
        dot.Classes.Set("good", level == ReadinessLevel.Complete);
        dot.Classes.Set("ok", level == ReadinessLevel.InProgress);
        dot.Classes.Set("warn", level == ReadinessLevel.NeedsAttention);
        dot.Classes.Set("bad", level == ReadinessLevel.Error);
    }

    /// <summary>Race, class and combat-style picks show on the card, so a pick repaints it (debounced).</summary>
    private void OnPickerChanged(object? sender, SelectionChangedEventArgs e) =>
        Debounce("chrome", RefreshWorkspaceChrome);

    /// <summary>Repaints everything that summarises the draft: rail dots, card, Home strip, top bar.</summary>
    private void RefreshWorkspaceChrome()
    {
        if (!_ready) return;

        var name = Ctl<TextBox>("NameBox").Text?.Trim() ?? "";
        var plugin = Ctl<TextBox>("PluginBox").Text?.Trim() ?? "";
        var setupReady = _env is not null || _previewReady;
        var draft = new WorkspaceDraftSummary(
            EnvironmentReady: setupReady,
            CatalogueReady: setupReady && !_indexing,
            IsIndexing: _indexing && !_previewReady,
            Name: name,
            PluginName: plugin,
            HasRace: Picked("RaceList") is not null,
            HasFace: Ctl<ListBox>("FaceList").SelectedItem is FaceItem,
            HasVoice: Picked("VoiceList") is not null,
            CustomLineCount: _lines.Count,
            HasClass: Picked("ClassList") is not null,
            HasCombatStyle: Picked("CstyList") is not null,
            ArmorCount: _selectedArmor.Count,
            WeaponCount: _selectedWeapons.Count,
            SpellCount: _selectedSpells.Count,
            PerkCount: _selectedPerks.Count,
            HasPlacement: _selectedPlace is not null || KeptHandPlacement(),
            HasBlockingBuildError: _lastBuildHadMustFix);
        var readiness = WorkspaceReadiness.Evaluate(draft);
        _nextRecommended = WorkspaceReadiness.NextRecommended(readiness);

        // One dot per row. Optional pages stay grey until something is chosen on them.
        for (var i = 0; i < readiness.Count; i++)
            SetDot(Ctl<Border>($"NavStatus{i}"), readiness[i].Level == ReadinessLevel.Optional ? null : readiness[i].Level);
        var storyProblems = StoryProblemCount();
        SetDot(Ctl<Border>("NavStatus7"), storyProblems > 0 ? ReadinessLevel.NeedsAttention : HasStory ? ReadinessLevel.Complete : null);

        // Top bar and Home's "continue" strip.
        Ctl<TextBlock>("TopFollowerName").Text = name.Length == 0 ? "New follower" : name;
        var started = name.Length > 0 || _opened is not null;
        Ctl<Border>("DraftStrip").IsVisible = started;
        Ctl<TextBlock>("DraftInitial").Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?";
        Ctl<TextBlock>("NextActionTitle").Text = name.Length == 0 ? "Unnamed follower in progress" : $"Continue with {name}";
        Ctl<TextBlock>("NextActionDetail").Text = _nextRecommended.Section == WorkspaceSection.ReviewValidationBuild
            ? "Everything required is set. Review and build."
            : $"Next: {_nextRecommended.Action.ToLowerInvariant()} on {_nextRecommended.Section.DisplayName()}.";

        // The card: who she is, what is set, and only what is still missing.
        Ctl<TextBlock>("DossierInitial").Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?";
        Ctl<TextBlock>("DossierName").Text = name.Length == 0 ? "Unnamed follower" : name;
        Ctl<TextBlock>("DossierPlugin").Text = plugin.Length == 0 ? "No plugin name yet" : plugin;
        var summary = Ctl<TextBlock>("DossierSummary");
        summary.Text = _character.Summary ?? "";
        summary.IsVisible = !string.IsNullOrWhiteSpace(_character.Summary);

        string placeText = _selectedPlace?.Location.Name ?? (KeptHandPlacement() ? "Hand-placed" : "Whiterun (default)");
        Ctl<ItemsControl>("DossierChips").ItemsSource = new[]
        {
            new CardChip("Race", Picked("RaceList")?.Display ?? "not chosen", Picked("RaceList") is not null),
            new CardChip("Voice", Picked("VoiceList")?.Display ?? "not chosen", Picked("VoiceList") is not null),
            new CardChip("Class", Picked("ClassList")?.Display ?? "not chosen", Picked("ClassList") is not null),
            new CardChip("Place", placeText, draft.HasPlacement),
        };

        var required = readiness.Where(r => r.Section is WorkspaceSection.IdentityProgression or WorkspaceSection.Appearance
            or WorkspaceSection.VoiceDialogue or WorkspaceSection.CombatSkillsTransformation
            or WorkspaceSection.PlacementRoutines).ToList();
        var done = required.Count(r => r.Level == ReadinessLevel.Complete);
        Ctl<TextBlock>("DossierReadiness").Text = $"{done} of {required.Count}";
        Ctl<ProgressBar>("DossierProgress").Maximum = required.Count;
        Ctl<ProgressBar>("DossierProgress").Value = done;

        var todo = required.Where(r => r.Level != ReadinessLevel.Complete)
            .Select(r => new TodoItem(r.Section, r.Level == ReadinessLevel.InProgress ? r.Summary : r.Action))
            .ToList();
        if (storyProblems > 0)
            todo.Add(new TodoItem(WorkspaceSection.StoryLines, $"Fix {storyProblems} line(s) that are empty or too long"));
        if (_lastBuildHadMustFix)
            todo.Add(new TodoItem(WorkspaceSection.ReviewValidationBuild, "Fix what the last build reported"));
        Ctl<ItemsControl>("DossierTodo").ItemsSource = todo;
        Ctl<Control>("DossierAllSet").IsVisible = todo.Count == 0;
        Ctl<TextBlock>("DossierStory").Text = "Story: " + StorySummary();

        // Settings, the rail's environment line, and the Review page's build card.
        Ctl<TextBlock>("EnvironmentState").Text = _previewReady
            ? Ctl<TextBlock>("EnvironmentState").Text
            : _env is null
                ? (_indexing ? "Reading your setup…" : "Setup needs attention")
                : $"{_env.ManagerLabel}{(_indexing ? " · indexing" : "")}";
        Ctl<TextBlock>("SettingsManagerLine").Text = _env is null
            ? (_previewReady ? Ctl<TextBlock>("EnvironmentState").Text : "Still reading your setup.")
            : $"Using {_env.ManagerLabel} with {_env.EnabledPluginCount:N0} enabled plugins.";

        var buildable = setupReady && !(_indexing && !_previewReady) && name.Length > 0;
        Ctl<TextBlock>("BuildReadyTitle").Text = !setupReady || (_indexing && !_previewReady)
            ? "Reading your setup…"
            : name.Length == 0
                ? CurrentPronouns.Fill("{Subject} needs a name first")
                : todo.Count == 0 ? $"{name} is ready to build" : $"{name} can be built";
        Ctl<TextBlock>("BuildReadyDetail").Text = todo.Count == 0
            ? $"Writes {(plugin.Length == 0 ? "her plugin" : plugin)} and everything it needs into one installable mod."
            : $"{todo.Count} thing(s) on the card are still open; anything left unchosen uses a safe default.";
        Ctl<Button>("CardBuildButton").IsEnabled = buildable;
    }

    // ---------- Home: the follower library ----------

    /// <summary>Reads the built followers off the UI thread and shows them as cards.</summary>
    private async void RefreshLibrary(bool announce = false)
    {
        if (_libraryPreview || SkipSetupLoad) return;
        try
        {
            var roots = LibraryRoots();
            var races = _vanillaRaces.Concat(_customRaces).Concat(_creatureRaces)
                .GroupBy(r => r.FormKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Display, StringComparer.OrdinalIgnoreCase);
            var (entries, cards) = await Task.Run(() =>
            {
                var found = FollowerLibrary.Scan(roots);
                var built = found.Select(entry =>
                {
                    string? race = null;
                    try
                    {
                        var key = FollowerReopen.Load(entry.ProfilePath).Race.FormKey;
                        race = races.TryGetValue(key, out var display) ? display : null;
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                    {
                        // The card still opens the folder; the race line is only a convenience.
                    }
                    return new LibraryCard(entry, race) { BuiltText = "Built " + Ago(entry.BuiltUtc) };
                }).ToList();
                return (found, built);
            });
            if (_libraryPreview) return;
            ShowLibrary(cards);
            if (announce && RebuildNotice(entries) is { Length: > 0 } notice)
                Ctl<TextBlock>("StatusLine").Text += notice;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not scan built followers");
            Ctl<TextBlock>("LibrarySummary").Text = "Could not look for built followers: " + ex.Message;
        }
    }

    private void ShowLibrary(IReadOnlyList<LibraryCard> cards)
    {
        Ctl<ItemsControl>("LibraryCards").ItemsSource = cards;
        Ctl<Control>("LibraryCards").IsVisible = cards.Count > 0;
        Ctl<Border>("LibraryEmpty").IsVisible = cards.Count == 0;
        var stale = cards.Count(c => c.NeedsRebuild);
        Ctl<TextBlock>("LibrarySummary").Text = cards.Count == 0
            ? "Nothing built yet."
            : $"{cards.Count} follower{(cards.Count == 1 ? "" : "s")} built"
              + (stale > 0 ? $" · {stale} need a rebuild" : " · all current");
    }

    private void OnCardOpen(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: LibraryCard card } || !RequireSetup("open a follower")) return;
        LoadIntoWindow(card.Entry.ProfilePath);
    }

    private void OnCardRebuild(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: LibraryCard card } || !RequireSetup("rebuild")) return;
        RunRebuild([card.Entry]);
    }

    private void OnCardMore(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: LibraryCard card }) return;
        var entry = card.Entry;
        var plugin = FindPlugin(entry);
        var options = new List<CommandOption>
        {
            new("Open " + entry.Name, "Load her into the window to change and rebuild her",
                () => { if (RequireSetup("open a follower")) LoadIntoWindow(entry.ProfilePath); }),
            new("Rebuild " + entry.Name, "From her own profile, into the folder she is in now",
                () => { if (RequireSetup("rebuild")) RunRebuild([entry]); }),
            new("Pack " + entry.Name, "Her folder as one installable zip", () => SavePack([entry.FolderPath])),
            new("Show her folder", DiagnosticsReport.Redact(entry.FolderPath), () => ShowFolder(entry.FolderPath)),
        };
        if (plugin is not null)
            options.Add(new CommandOption("Repair her plugin", "Writes a fixed copy; the original is not changed",
                () => RepairPlugin(plugin)));
        OpenChooser($"{entry.Name} — choose an action…", options);
    }

    private static string? FindPlugin(LibraryEntry entry)
    {
        var direct = Path.Combine(entry.FolderPath, entry.PluginName);
        if (File.Exists(direct)) return direct;
        try
        {
            return Directory.EnumerateFiles(entry.FolderPath, entry.PluginName, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void ShowFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            SetStatus("That folder is gone.");
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{folder.TrimEnd(Path.DirectorySeparatorChar)}\"",
            UseShellExecute = true,
        });
    }

    private void OnBrowseProfile(object? sender, RoutedEventArgs e) => BrowseForProfile(sender, e);

    // ---------- new follower ----------

    private void OnNewFollower(object? sender, RoutedEventArgs e)
    {
        var options = new List<CommandOption>
        {
            new("Blank follower", "Start from nothing; every choice is yours", StartBlank),
        };
        foreach (var kit in Enum.GetValues<CharacterArchetype>())
        {
            var captured = kit;
            options.Add(new CommandOption($"{kit} kit", KitDetail(kit), () => StartFromKit(captured)));
        }
        options.Add(new CommandOption("Open profile JSON…", "Any rebuild-profile.json or saved draft",
            () => BrowseForProfile(null, new RoutedEventArgs())));
        OpenChooser("Start a new follower — pick a kit or start blank…", options);
    }

    private static string KitDetail(CharacterArchetype kit) => kit switch
    {
        CharacterArchetype.Warrior => "Sword and shield, heavy armor, a few starter lines",
        CharacterArchetype.Archer => "Bow, arrows and light armor",
        CharacterArchetype.Mage => "Destruction and robes",
        CharacterArchetype.Rogue => "Daggers, sneak and leather",
        CharacterArchetype.Healer => "Restoration support who keeps you standing",
        CharacterArchetype.Spellsword => "Blade in one hand, spell in the other",
        _ => kit.ToString(),
    };

    private void StartBlank()
    {
        var blank = new FollowerProfile
        {
            Name = "",
            PluginName = "",
            Female = true,
            Race = new RecordRef(VanillaForms.NordRace.ToString()),
            VoiceType = new RecordRef(VanillaForms.FemaleEvenTonedVoice.ToString()),
            Class = new RecordRef(VanillaForms.CombatWarrior1HClass.ToString()),
            Placement = new PlacementSpec { Cell = new RecordRef(VanillaForms.WhiterunWorldPersistentCell.ToString()) },
        };
        OpenFollower(blank);
        // A blank sheet carries nothing over.
        _opened = null;
        _openedPath = null;
        OpenSection(WorkspaceSection.IdentityProgression);
        SetStatus(WizardCopy.NeedsName(CurrentPronouns));
        Ctl<TextBox>("NameBox").Focus();
    }

    private void StartFromKit(CharacterArchetype kit)
    {
        if (!RequireSetup("start from a kit")) return;
        var profile = CharacterTemplates.New("", kit, female: true, synthesize: false) with { Name = "", PluginName = "" };
        OpenFollower(profile);
        _opened = null;
        _openedPath = null;
        OpenSection(WorkspaceSection.IdentityProgression);
        SetStatus($"{kit} kit loaded. " + WizardCopy.NeedsName(CurrentPronouns));
        Ctl<TextBox>("NameBox").Focus();
    }

    // ---------- Place ----------

    private void OnPlaceHostileToggled(object? sender, RoutedEventArgs e)
    {
        if (_ready) RefreshPlaces();
    }

    /// <summary>
    /// Search, category and hostility over every place the library knows (about 4000). The list
    /// virtualises, so all matches are shown; nothing is cut at a few hundred any more.
    /// </summary>
    private void RefreshPlaces()
    {
        if (!_ready) return;
        var count = Ctl<TextBlock>("PlaceCountLine");
        if (_library is null)
        {
            count.Text = "PLACES LOAD WITH YOUR SETUP";
            UpdatePlaceSelectedLine();
            return;
        }

        var hostile = Ctl<ToggleSwitch>("PlaceHostileBox").IsChecked == true;
        var query = Ctl<TextBox>("PlaceSearch").Text;
        var matches = LocationLibraryBuilder.Search(_library, query, int.MaxValue, null, hostile)
            .Where(l => l.Placeable).ToList();
        var byCategory = matches.GroupBy(l => l.Category).ToDictionary(g => g.Key, g => g.Count());
        if (_placeCategory is { } c && !byCategory.ContainsKey(c)) _placeCategory = null;
        RenderPlaceChips(matches.Count, byCategory);

        var shown = (_placeCategory is { } wanted ? matches.Where(l => l.Category == wanted) : matches)
            .Select(l => new LocationItem(l)).ToList();
        var list = Ctl<ListBox>("PlaceList");
        _restoringPlace = true;
        try
        {
            list.ItemsSource = shown;
            list.SelectedItem = _selectedPlace is null
                ? null
                : shown.FirstOrDefault(i => i.Location.Id.Equals(_selectedPlace.Location.Id, StringComparison.OrdinalIgnoreCase));
            if (list.SelectedItem is not null) list.ScrollIntoView(list.SelectedItem);
        }
        finally { _restoringPlace = false; }

        var hidden = hostile ? 0 : _library.Locations.Count(l => l.Hostile && l.Placeable);
        count.Text = $"{shown.Count:N0} PLACE{(shown.Count == 1 ? "" : "S")}"
                     + (hidden > 0 ? $"  ·  {hidden:N0} HOSTILE HIDDEN" : "");
        UpdatePlaceSelectedLine();
    }

    private void RenderPlaceChips(int total, IReadOnlyDictionary<LocationCategory, int> byCategory)
    {
        var host = Ctl<WrapPanel>("PlaceCategoryChips");
        host.Children.Clear();
        host.Children.Add(PlaceChip($"All  {total:N0}", null));
        foreach (var category in Enum.GetValues<LocationCategory>())
            if (byCategory.TryGetValue(category, out var n))
                host.Children.Add(PlaceChip($"{CategoryName(category)}  {n:N0}", category));
    }

    private ToggleButton PlaceChip(string label, LocationCategory? category)
    {
        var chip = new ToggleButton { Content = label, IsChecked = _placeCategory == category };
        chip.Classes.Add("filter");
        chip.Click += (_, _) =>
        {
            _placeCategory = category;
            RefreshPlaces();
        };
        return chip;
    }

    internal static string CategoryName(LocationCategory category) => category switch
    {
        LocationCategory.PlayerHome => "Player home",
        _ => category.ToString(),
    };

    private void OnPlaceSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _restoringPlace) return;
        if (Ctl<ListBox>("PlaceList").SelectedItem is not LocationItem picked) return;
        _selectedPlace = picked;
        UpdatePlaceSelectedLine();
        RefreshWorkspaceChrome();
    }

    private void ChoosePlace(LocationItem place)
    {
        _selectedPlace = place;
        if (place.Location.Hostile) Ctl<ToggleSwitch>("PlaceHostileBox").IsChecked = true;
        RefreshPlaces();
        RefreshWorkspaceChrome();
    }

    private void UpdatePlaceSelectedLine()
    {
        var p = CurrentPronouns;
        Ctl<TextBlock>("PlaceSelectedLine").Text = _selectedPlace is { } place
            ? p.Fill($"{{Subject}} waits at {place.Display}.")
            : KeptHandPlacement()
                ? p.Fill("{Subject} keeps the hand-placed spot from {possessive} profile until you pick a place.")
                : p.Fill("No place chosen: {subject} waits outside Whiterun.");
    }

    private async void OnRescanPlaces(object? sender, RoutedEventArgs e)
    {
        if (_env is null)
        {
            SetStatus("Places can be rescanned once your setup has loaded.");
            return;
        }
        var button = Ctl<Button>("RescanPlacesButton");
        button.IsEnabled = false;
        Ctl<Control>("RescanProgressPanel").IsVisible = true;
        try
        {
            var env = _env;
            LocationLibraryBuilder.Invalidate();
            var library = await Task.Run(() => new LocationLibraryBuilder(Log).Build(env));
            _library = library;
            if (_selectedPlace is { } kept)
                _selectedPlace = library.Locations.FirstOrDefault(l => l.Id == kept.Location.Id) is { } again
                    ? new LocationItem(again)
                    : kept;
            RefreshPlaces();
            SetStatus($"Found {library.Locations.Count:N0} places in your load order.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Rescanning places failed");
            SetStatus("Could not rescan places: " + ex.Message);
        }
        finally
        {
            button.IsEnabled = true;
            Ctl<Control>("RescanProgressPanel").IsVisible = false;
        }
    }

    // ---------- Review: the pre-build check and findings ----------

    private void OnCheckProfile(object? sender, RoutedEventArgs e) => RunPrecheck();

    /// <summary>
    /// Runs the same checks as <c>fforge validate</c> on the profile the window would build, off
    /// the UI thread. Its findings carry the fix text the build's own findings do not.
    /// </summary>
    private async void RunPrecheck()
    {
        if (!_ready || _findingsPreview) return;
        var state = Ctl<TextBlock>("PrecheckState");
        if (_env is null)
        {
            state.Text = "The check runs once your setup has loaded.";
            return;
        }
        var generation = ++_precheckGeneration;
        state.Text = "Checking…";
        try
        {
            var json = JsonSerializer.Serialize(BuildProfile(), ProfileIo.Options);
            var library = _library;
            var voices = _voiceModels;
            var report = await Task.Run(() =>
            {
                var dbPath = CatalogBuilder.DefaultDbPath;
                using var catalog = File.Exists(dbPath) ? new CatalogDb(dbPath, Log) : null;
                return new ProfileLinter(catalog, library, voices).Lint(json);
            });
            if (generation != _precheckGeneration) return;
            var rows = report.Failures.Select(i => FindingRow.From(i, ValidationSeverity.Error))
                .Concat(report.Warnings.Select(i => FindingRow.From(i, ValidationSeverity.Warning)))
                .ToList();
            ShowPrecheck(rows);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Pre-build check failed");
            if (generation == _precheckGeneration) state.Text = "The check could not run: " + ex.Message;
        }
    }

    private void ShowPrecheck(IReadOnlyList<FindingRow> rows)
    {
        Ctl<ItemsControl>("PrecheckList").ItemsSource = rows;
        var errors = rows.Count(r => r.Severity == ValidationSeverity.Error);
        var warnings = rows.Count - errors;
        Ctl<TextBlock>("PrecheckState").Text = rows.Count == 0
            ? "No problems found in what she is made of."
            : $"{errors} to fix and {warnings} to check before building.";
    }

    private void ShowBuildFindings(IReadOnlyList<ValidationFinding> findings, bool built)
    {
        var rows = findings.Select(FindingRow.From).ToList();
        var mustFix = rows.Where(r => r.Severity == ValidationSeverity.Error).ToList();
        var warnings = rows.Where(r => r.Severity == ValidationSeverity.Warning).ToList();
        var info = rows.Where(r => r.Severity is not (ValidationSeverity.Error or ValidationSeverity.Warning)).ToList();
        Ctl<ItemsControl>("MustFixList").ItemsSource = mustFix;
        Ctl<ItemsControl>("WarningList").ItemsSource = warnings;
        Ctl<ItemsControl>("InformationList").ItemsSource = info;
        Ctl<TextBlock>("MustFixHeader").IsVisible = mustFix.Count > 0;
        Ctl<TextBlock>("WarningHeader").IsVisible = warnings.Count > 0;
        var infoExpander = Ctl<Expander>("InformationExpander");
        infoExpander.IsVisible = info.Count > 0;
        infoExpander.Header = $"Information ({info.Count})";
        Ctl<TextBlock>("LastBuildState").Text = built
            ? (mustFix.Count + warnings.Count == 0
                ? $"Built {DateTime.Now:HH:mm}. No problems found."
                : $"Built {DateTime.Now:HH:mm} with {warnings.Count} thing(s) to check.")
            : $"Stopped at {DateTime.Now:HH:mm}: {mustFix.Count} must be fixed before she can be built.";
    }

    // ---------- preview seams (screenshot tool) ----------

    /// <summary>Synthetic content for the screenshot tool, so shots never show a real load order.</summary>
    public sealed record UiPreview(
        string Manager,
        string Detail,
        LocationLibrary Places,
        IReadOnlyList<PickerItem> Races,
        IReadOnlyList<PickerItem> Voices,
        IReadOnlyList<PickerItem> Classes,
        IReadOnlyList<PickerItem> Styles,
        IReadOnlyList<PickerItem> Armor,
        IReadOnlyList<PickerItem> Weapons,
        IReadOnlyList<PickerItem> Keywords);

    public void Preview(UiPreview preview)
    {
        _previewReady = true;
        _indexing = false;
        _library = preview.Places;
        _vanillaRaces = preview.Races;
        _voices = preview.Voices;
        _classes = preview.Classes;
        _styles = preview.Styles;
        _armorTorso = preview.Armor;
        _weapons = preview.Weapons;
        _placeKeywords = preview.Keywords;
        Ctl<TextBlock>("EnvironmentState").Text = preview.Manager;
        Ctl<TextBlock>("EnvLine").Text = preview.Detail;
        Fill("RaceList", _races, "Nord");
        Fill("ClassList", _classes, null);
        Fill("CstyList", _styles, null);
        Fill("ArmorTorsoList", _armorTorso, null);
        Fill("WeaponList", _weapons, null);
        RefreshVoices();
        FillPlaceKeywords();
        RefreshPlaces();
        SetStatus("Ready.");
    }

    public void PreviewLibrary(IReadOnlyList<LibraryCard> cards)
    {
        _libraryPreview = true;
        ShowLibrary(cards);
    }

    public void PreviewFindings(IReadOnlyList<FindingRow> precheck, IReadOnlyList<ValidationFinding> build)
    {
        _findingsPreview = true;
        ShowPrecheck(precheck);
        ShowBuildFindings(build, built: false);
        _lastBuildHadMustFix = build.Any(f => f.Severity == ValidationSeverity.Error);
        RefreshWorkspaceChrome();
    }

    public void ShowPage(WorkspaceSection section) => OpenSection(section);

    public void ShowStorySegment(string segment) => ShowStoryView(segment switch
    {
        "lines" => StoryView.Lines,
        "commentary" => StoryView.Commentary,
        "affinity" => StoryView.Affinity,
        _ => StoryView.Character,
    });

    /// <summary>Selects the n-th visible row of the lines list.</summary>
    public void SelectStoryRow(int position)
    {
        var list = Ctl<ListBox>("LineList");
        if (list.ItemsSource is IReadOnlyList<LineRow> rows && position < rows.Count) list.SelectedItem = rows[position];
    }

    public int StoryRowCount => (Ctl<ListBox>("LineList").ItemsSource as IReadOnlyList<LineRow>)?.Count ?? 0;

    public void SelectPlaceCategory(LocationCategory? category)
    {
        _placeCategory = category;
        RefreshPlaces();
    }

    public void ShowSettings() => OpenSettings();

    public void ShowCommandPalette() => OpenCommandPalette();

    public void ShowNewFollowerChooser() => OnNewFollower(null, new RoutedEventArgs());

    /// <summary>What Escape does to the settings panel and the palette.</summary>
    public void CloseOverlays()
    {
        CloseSettings();
        CloseCommandPalette();
    }
}
