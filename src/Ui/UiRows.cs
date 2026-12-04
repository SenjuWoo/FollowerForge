using FollowerForge.BuildPipeline;
using FollowerForge.Domain;

namespace FollowerForge.Ui;

/// <summary>One built follower on the Home page.</summary>
public sealed class LibraryCard(LibraryEntry entry, string? race)
{
    public LibraryEntry Entry { get; } = entry;
    public string Name => Entry.Name;
    public string Initial => Entry.Name.Trim() is { Length: > 0 } n ? n[..1].ToUpperInvariant() : "?";
    public string Subtitle => race is { Length: > 0 } ? $"{race}  ·  {Entry.PluginName}" : Entry.PluginName;
    public string BuiltText { get; init; } = "";
    public bool NeedsRebuild => Entry.NeedsRebuild;
}

/// <summary>One finding on the Review page: from the pre-build check or from the last build.</summary>
public sealed class FindingRow(ValidationSeverity severity, string code, string message, string? fix = null, string? where = null)
{
    public ValidationSeverity Severity { get; } = severity;
    public string Code { get; } = code;
    public string Message { get; } = message;
    public string? Fix { get; } = fix;
    public bool HasFix => !string.IsNullOrWhiteSpace(Fix);
    public string? Where { get; } = where;
    public bool HasWhere => !string.IsNullOrWhiteSpace(Where);

    public string Badge => Severity switch
    {
        ValidationSeverity.Error => "MUST FIX",
        ValidationSeverity.Warning => "CHECK",
        _ => "INFO",
    };

    public bool ChipBad => Severity == ValidationSeverity.Error;
    public bool ChipWarn => Severity == ValidationSeverity.Warning;
    public bool ChipDim => Severity is not (ValidationSeverity.Error or ValidationSeverity.Warning);

    public static FindingRow From(ValidationFinding finding) => new(finding.Severity, finding.Code, finding.Message);

    public static FindingRow From(ProfileIssue issue, ValidationSeverity severity) =>
        new(severity, issue.Code, issue.Message, issue.Fix, issue.Path);
}

/// <summary>
/// A dialogue or commentary line as the Story page lists it. It points at the line by position;
/// the line itself stays in the window's list, in the order it was loaded. The row repaints in
/// place while the line is edited, so typing never rebuilds the list or loses the selection.
/// </summary>
public sealed class LineRow(int index, string chip, string text, string conditions, bool tooLong)
    : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Position in the underlying list.</summary>
    public int Index { get; } = index;
    public string Chip { get; private set; } = chip;
    public string Text { get; private set; } = text;
    public string Conditions { get; private set; } = conditions;
    public bool HasConditions => Conditions.Length > 0;
    public bool TooLong { get; private set; } = tooLong;

    public void Update(string chip, string text, string conditions, bool tooLong)
    {
        (Chip, Text, Conditions, TooLong) = (chip, text, conditions, tooLong);
        foreach (var name in new[] { nameof(Chip), nameof(Text), nameof(Conditions), nameof(HasConditions), nameof(TooLong) })
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}

/// <summary>An unmet requirement on the character card; clicking it jumps to the control that fixes it.</summary>
public sealed class TodoItem(WorkspaceSection section, string text)
{
    public WorkspaceSection Section { get; } = section;
    public string Text { get; } = text;
}

/// <summary>A small label chip on the character card (race, voice, class, place).</summary>
public sealed class CardChip(string label, string value, bool set)
{
    public string Label { get; } = label;
    public string Value { get; } = value;
    public bool IsSet { get; } = set;
    public bool IsUnset => !IsSet;
}
