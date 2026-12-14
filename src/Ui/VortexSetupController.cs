using FollowerForge.ModManagers;

namespace FollowerForge.Ui;

public sealed record VortexSetupState(
    VortexUserSelection? Selection,
    string Summary,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool IsValid => Selection is not null && Errors.Count == 0;
}

/// <summary>
/// Testable, UI-agnostic validation for the Vortex setup dialog. It reads no game files and writes
/// no settings; the dialog shows this result and the wizard owns persistence and the re-index.
/// </summary>
public static class VortexSetupController
{
    public static string DefaultVortexFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Vortex", VortexDiscovery.GameId);

    /// <param name="vortexFolder">Vortex Skyrim SE folder, or the Vortex root that contains it.</param>
    /// <param name="stagingFolder">Optional mod staging folder; empty = manifest or &lt;Vortex folder&gt;\mods.</param>
    /// <param name="gameRoot">Optional Skyrim SE root (the one with Data\); empty = automatic detection.</param>
    public static VortexSetupState Validate(string? vortexFolder, string? stagingFolder, string? gameRoot)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        string? resolvedVortex = null;
        var rawVortex = Clean(vortexFolder, "Vortex folder", errors);
        if (rawVortex is null && errors.Count == 0)
        {
            errors.Add($"Choose your Vortex Skyrim SE folder — usually {DefaultVortexFolder} — or use "
                + "\"Return to automatic detection\".");
        }
        else if (rawVortex is not null)
        {
            // Accepting the Vortex root too: the user may browse to ...\Vortex and see skyrimse inside.
            var full = rawVortex;
            var nested = Path.Combine(full, VortexDiscovery.GameId);
            if (!string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(full)), VortexDiscovery.GameId,
                    StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(nested))
                full = nested;

            if (!Directory.Exists(full))
            {
                errors.Add($"That folder does not exist: {full}");
            }
            else
            {
                var hasProfiles = Directory.Exists(Path.Combine(full, "profiles"));
                var hasMods = Directory.Exists(Path.Combine(full, "mods"));
                if (!hasProfiles && !hasMods)
                {
                    errors.Add($"That folder has no profiles\\ or mods\\ folder, so it is not the Vortex Skyrim SE "
                        + $"folder. Pick the folder named '{VortexDiscovery.GameId}' (usually inside %APPDATA%\\Vortex) "
                        + "or the Vortex folder that contains it.");
                }
                else
                {
                    if (!hasProfiles)
                        warnings.Add("There is no profiles\\ folder there yet. Vortex creates it the first time it "
                            + "manages Skyrim SE from this folder; FollowerForge reads the load order once it exists.");
                    resolvedVortex = full;
                }
            }
        }

        string? resolvedStaging = null;
        var rawStaging = Clean(stagingFolder, "Mod staging folder", errors);
        if (rawStaging is not null)
        {
            if (!Directory.Exists(rawStaging))
                errors.Add($"The mod staging folder does not exist: {rawStaging}. Leave the box empty to use "
                    + "Vortex's own deployment manifest (or <Vortex folder>\\mods).");
            else
                resolvedStaging = rawStaging;
        }

        string? resolvedGame = null;
        var rawGame = Clean(gameRoot, "Skyrim SE folder", errors);
        if (rawGame is not null)
        {
            if (!GameRootResolver.HasData(rawGame))
                errors.Add($"The Skyrim SE folder has no Data folder: {rawGame}. Pick the folder that holds "
                    + "SkyrimSE.exe and Data\\. Leave the box empty to let FollowerForge find the game.");
            else
                resolvedGame = rawGame;
        }

        var summary = "Vortex data:  " + (resolvedVortex ?? "(not chosen)") + Environment.NewLine
            + "Staging:      " + (resolvedStaging ?? @"(Vortex deployment manifest, else <Vortex data>\mods)") + Environment.NewLine
            + "Game folder:  " + (resolvedGame ?? "(automatic — every Steam library, then FFORGE_GAME_PATH)");

        var selection = errors.Count == 0 && resolvedVortex is not null
            ? new VortexUserSelection(resolvedVortex, resolvedStaging, resolvedGame)
            : null;
        return new VortexSetupState(selection, summary, errors, warnings);
    }

    private static string? Clean(string? value, string label, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim().Trim('"');
        if (trimmed.Length == 0) return null;
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"{label} is not a valid path: {trimmed}");
            return null;
        }
    }
}
