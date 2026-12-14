using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using FollowerForge.ModManagers;

namespace FollowerForge.Ui;

public sealed record VortexSetupResult(VortexUserSelection? Selection, bool ReturnToAutomatic);

/// <summary>
/// Settings → Vortex setup: lets the user type or browse the Vortex Skyrim SE folder, an optional
/// staging folder and an optional game folder when automatic detection cannot find them.
/// </summary>
public partial class VortexSetupWindow : Window
{
    private VortexSetupState? _state;

    public VortexSetupWindow() : this(null) { }

    public VortexSetupWindow(VortexUserSelection? current)
    {
        AvaloniaXamlLoader.Load(this);
        if (current is not null)
        {
            Ctl<TextBox>("VortexPathBox").Text = current.VortexFolder;
            Ctl<TextBox>("StagingPathBox").Text = current.StagingFolder ?? "";
            Ctl<TextBox>("GamePathBox").Text = current.GameRoot ?? "";
        }
        else if (Directory.Exists(VortexSetupController.DefaultVortexFolder))
        {
            // Start from the usual location so most users only have to pick the game folder, if that.
            Ctl<TextBox>("VortexPathBox").Text = VortexSetupController.DefaultVortexFolder;
        }
        foreach (var name in new[] { "VortexPathBox", "StagingPathBox", "GamePathBox" })
            Ctl<TextBox>(name).TextChanged += (_, _) => ValidateCurrent();
        ValidateCurrent();
    }

    private T Ctl<T>(string name) where T : Control => this.FindControl<T>(name)!;

    private async void OnBrowseVortex(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolder("Choose the Vortex Skyrim SE folder (profiles and mods)");
        if (folder is null) return;
        Ctl<TextBox>("VortexPathBox").Text = folder;
        ValidateCurrent();
    }

    private async void OnBrowseStaging(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolder("Choose the Vortex mod staging folder");
        if (folder is null) return;
        Ctl<TextBox>("StagingPathBox").Text = folder;
        ValidateCurrent();
    }

    private async void OnBrowseGame(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolder("Choose the Skyrim Special Edition folder (contains Data)");
        if (folder is null) return;
        Ctl<TextBox>("GamePathBox").Text = folder;
        ValidateCurrent();
    }

    private async Task<string?> PickFolder(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private void ValidateCurrent()
    {
        _state = VortexSetupController.Validate(
            Ctl<TextBox>("VortexPathBox").Text,
            Ctl<TextBox>("StagingPathBox").Text,
            Ctl<TextBox>("GamePathBox").Text);
        Ctl<TextBlock>("ResolvedSummary").Text = _state.Summary;
        Ctl<TextBlock>("ValidationText").Text = FormatMessages(_state);
        Ctl<Button>("UseButton").IsEnabled = _state.IsValid;
    }

    private static string FormatMessages(VortexSetupState state)
    {
        if (state.Errors.Count > 0)
            return "Cannot use these folders:" + Environment.NewLine
                + string.Join(Environment.NewLine, state.Errors.Select(error => "- " + error));
        if (state.Warnings.Count > 0)
            return "Ready, with warnings:" + Environment.NewLine
                + string.Join(Environment.NewLine, state.Warnings.Select(warning => "- " + warning));
        return "Ready to read this Vortex setup. Empty optional boxes keep automatic detection.";
    }

    private void OnUse(object? sender, RoutedEventArgs e)
    {
        ValidateCurrent();
        if (_state?.Selection is null) return;
        Close(new VortexSetupResult(_state.Selection, ReturnToAutomatic: false));
    }

    private void OnAutomatic(object? sender, RoutedEventArgs e) =>
        Close(new VortexSetupResult(null, ReturnToAutomatic: true));

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
