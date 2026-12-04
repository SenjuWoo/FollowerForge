namespace FollowerForge.Ui;

/// <summary>
/// The window's pages. The numbers are the Ctrl+0..7 shortcuts and stay where they are;
/// Story &amp; lines was added later as 8 and sits between Voice and Combat on the rail
/// (<see cref="WorkspaceSectionOrder.Rail"/>).
/// </summary>
public enum WorkspaceSection
{
    Studio = 0,
    IdentityProgression = 1,
    Appearance = 2,
    VoiceDialogue = 3,
    CombatSkillsTransformation = 4,
    Loadout = 5,
    PlacementRoutines = 6,
    ReviewValidationBuild = 7,
    StoryLines = 8,
}

public sealed class WorkspaceNavigator
{
    private readonly Stack<WorkspaceSection> _history = [];

    public WorkspaceSection Current { get; private set; } = WorkspaceSection.Studio;

    public void Open(WorkspaceSection section)
    {
        if (section == Current) return;
        _history.Push(Current);
        Current = section;
    }

    public bool OpenShortcut(int shortcut)
    {
        if (shortcut is < 0 or > 7) return false;
        Open((WorkspaceSection)shortcut);
        return true;
    }

    public bool Back()
    {
        if (_history.Count == 0) return false;
        Current = _history.Pop();
        return true;
    }

    public void ClearHistory() => _history.Clear();
}

public static class WorkspaceSectionOrder
{
    /// <summary>The rail from top to bottom, which is also the order Continue walks.</summary>
    public static IReadOnlyList<WorkspaceSection> Rail { get; } =
    [
        WorkspaceSection.Studio,
        WorkspaceSection.IdentityProgression,
        WorkspaceSection.Appearance,
        WorkspaceSection.VoiceDialogue,
        WorkspaceSection.StoryLines,
        WorkspaceSection.CombatSkillsTransformation,
        WorkspaceSection.Loadout,
        WorkspaceSection.PlacementRoutines,
        WorkspaceSection.ReviewValidationBuild,
    ];

    /// <summary>The page after <paramref name="section"/> on the rail, or null on the last one.</summary>
    public static WorkspaceSection? Next(WorkspaceSection section)
    {
        var at = Rail.ToList().IndexOf(section);
        return at >= 0 && at < Rail.Count - 1 ? Rail[at + 1] : null;
    }
}

public static class WorkspaceSectionNames
{
    public static string DisplayName(this WorkspaceSection section) => section switch
    {
        WorkspaceSection.Studio => "Home",
        WorkspaceSection.IdentityProgression => "Identity",
        WorkspaceSection.Appearance => "Look",
        WorkspaceSection.VoiceDialogue => "Voice",
        WorkspaceSection.StoryLines => "Story & lines",
        WorkspaceSection.CombatSkillsTransformation => "Combat",
        WorkspaceSection.Loadout => "Gear",
        WorkspaceSection.PlacementRoutines => "Place",
        WorkspaceSection.ReviewValidationBuild => "Review & build",
        _ => section.ToString(),
    };
}
