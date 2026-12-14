using System.Text;
using System.Text.Json;

namespace FollowerForge.ModManagers;

/// <summary>
/// Manual Vortex locations chosen in Settings → Vortex setup: the Vortex Skyrim SE folder (the one
/// with profiles\ and mods\), an optional mod staging folder, and an optional Skyrim SE game root.
/// </summary>
public sealed record VortexUserSelection(string VortexFolder, string? StagingFolder, string? GameRoot);

/// <summary>
/// Stores FollowerForge's manual Vortex folder overrides under LocalAppData\FollowerForge.
/// No Vortex-owned file is written; only the paths the user picked are remembered.
/// </summary>
public static class VortexUserSettings
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "vortex-settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static VortexUserSelection? Load(
        string? settingsDirectory = null,
        Action<string>? warning = null)
    {
        var path = SettingsPath(settingsDirectory);
        if (!File.Exists(path)) return null;

        try
        {
            var document = JsonSerializer.Deserialize<SettingsDocument>(File.ReadAllText(path), JsonOptions);
            if (document is null)
            {
                warning?.Invoke($"Vortex settings could not be read: {path}");
                return null;
            }
            if (document.SchemaVersion != CurrentSchemaVersion)
            {
                warning?.Invoke(
                    $"Vortex settings schema {document.SchemaVersion} is not supported; expected {CurrentSchemaVersion}: {path}");
                return null;
            }
            if (string.IsNullOrWhiteSpace(document.VortexFolder))
            {
                warning?.Invoke($"Vortex settings are missing vortexFolder: {path}");
                return null;
            }
            return new VortexUserSelection(
                Clean(document.VortexFolder)!,
                Clean(document.StagingFolder),
                Clean(document.GameRoot));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            warning?.Invoke($"Vortex settings could not be read: {path}. {ex.Message}");
            return null;
        }
    }

    public static void Save(VortexUserSelection selection, string? settingsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (string.IsNullOrWhiteSpace(selection.VortexFolder))
            throw new ArgumentException("Vortex folder is required.", nameof(selection));

        var directory = ResolveSettingsDirectory(settingsDirectory);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, FileName);
        var temporary = Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
        var document = new SettingsDocument(
            CurrentSchemaVersion,
            Clean(selection.VortexFolder)!,
            Clean(selection.StagingFolder),
            Clean(selection.GameRoot));

        try
        {
            using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(JsonSerializer.Serialize(document, JsonOptions));
                writer.WriteLine();
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static void Clear(string? settingsDirectory = null)
    {
        var path = SettingsPath(settingsDirectory);
        if (File.Exists(path)) File.Delete(path);
    }

    public static string SettingsPath(string? settingsDirectory = null) =>
        Path.Combine(ResolveSettingsDirectory(settingsDirectory), FileName);

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim().Trim('"');
        return trimmed.Length == 0 ? null : Path.GetFullPath(trimmed);
    }

    private static string ResolveSettingsDirectory(string? settingsDirectory) =>
        Path.GetFullPath(string.IsNullOrWhiteSpace(settingsDirectory)
            ? ManagerPreference.SettingsDirectory
            : settingsDirectory);

    private sealed record SettingsDocument(int SchemaVersion, string? VortexFolder, string? StagingFolder, string? GameRoot);
}
