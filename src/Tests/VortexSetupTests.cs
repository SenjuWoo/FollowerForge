using FollowerForge.Domain;
using FollowerForge.ModManagers;
using FollowerForge.Ui;
using Serilog;

namespace FollowerForge.Tests;

/// <summary>
/// Settings → Vortex setup: a user whose Vortex data, staging or game folder is not where
/// auto-detection looks (for example under C:\games) can point FollowerForge at it.
/// </summary>
public sealed class VortexSetupTests : IDisposable
{
    private static readonly ILogger Log = new LoggerConfiguration().CreateLogger();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ff_vortex_setup_" + Guid.NewGuid().ToString("N"));

    public VortexSetupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Settings_SaveLoadAndClear_RoundTripTheChosenFolders()
    {
        var selection = new VortexUserSelection(
            Path.Combine(_root, "Vortex", "skyrimse"),
            Path.Combine(_root, "staging"),
            Path.Combine(_root, "games", "Skyrim"));

        VortexUserSettings.Save(selection, _root);
        var loaded = VortexUserSettings.Load(_root);

        Assert.Equal(selection, loaded);
        using var json = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_root, VortexUserSettings.FileName)));
        Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(selection.VortexFolder, json.RootElement.GetProperty("vortexFolder").GetString());

        VortexUserSettings.Clear(_root);
        Assert.Null(VortexUserSettings.Load(_root));
    }

    [Fact]
    public void Settings_CorruptFile_ReturnsNullAndWarns()
    {
        File.WriteAllText(Path.Combine(_root, VortexUserSettings.FileName), "{ not json");
        var warnings = new List<string>();

        var loaded = VortexUserSettings.Load(_root, warnings.Add);

        Assert.Null(loaded);
        Assert.Single(warnings);
        Assert.Contains("could not be read", warnings[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_AcceptsTheVortexRoot_AndResolvesItsSkyrimFolder()
    {
        var root = Path.Combine(_root, "Vortex");
        Directory.CreateDirectory(Path.Combine(root, "skyrimse", "profiles"));
        Directory.CreateDirectory(Path.Combine(root, "skyrimse", "mods"));

        var state = VortexSetupController.Validate(root, "", "");

        Assert.True(state.IsValid, string.Join("; ", state.Errors));
        Assert.Equal(Path.Combine(root, "skyrimse"), state.Selection!.VortexFolder);
        Assert.Null(state.Selection.StagingFolder);
        Assert.Null(state.Selection.GameRoot);
    }

    [Fact]
    public void Validate_RejectsAFolderThatIsNotAVortexGameFolder()
    {
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);

        var state = VortexSetupController.Validate(empty, "", "");

        Assert.False(state.IsValid);
        Assert.Null(state.Selection);
        Assert.Contains(state.Errors, e => e.Contains("profiles", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_RequiresAnExistingStagingFolder_AndAGameFolderWithData()
    {
        var vortex = Path.Combine(_root, "vortex", "skyrimse");
        Directory.CreateDirectory(Path.Combine(vortex, "profiles"));
        var staging = Path.Combine(_root, "staging");
        var game = Path.Combine(_root, "games", "Skyrim Special Edition");
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(game);

        var missingData = VortexSetupController.Validate(vortex, staging, game);
        Assert.False(missingData.IsValid);
        Assert.Contains(missingData.Errors, e => e.Contains("Data", StringComparison.Ordinal));

        Directory.CreateDirectory(Path.Combine(game, "Data"));
        var valid = VortexSetupController.Validate(vortex, staging, game);
        Assert.True(valid.IsValid, string.Join("; ", valid.Errors));
        Assert.Equal(staging, valid.Selection!.StagingFolder);
        Assert.Equal(game, valid.Selection.GameRoot);

        var badStaging = VortexSetupController.Validate(vortex, Path.Combine(_root, "nope"), game);
        Assert.False(badStaging.IsValid);
        Assert.Contains(badStaging.Errors, e => e.Contains("staging", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Discovery_UsesTheChosenFolders_InsteadOfAppDataDefaults()
    {
        var vortexRoot = Path.Combine(_root, "Vortex");
        var vortexGame = Path.Combine(vortexRoot, "skyrimse");
        Directory.CreateDirectory(Path.Combine(vortexGame, "profiles"));
        var staging = Path.Combine(_root, "custom staging");
        Directory.CreateDirectory(Path.Combine(staging, "Mod A"));
        Directory.CreateDirectory(Path.Combine(staging, "Mod B"));
        var game = Path.Combine(_root, "games", "Skyrim Special Edition");
        Directory.CreateDirectory(Path.Combine(game, "Data"));

        var env = new VortexDiscovery(Log).Discover(
            gameRootOverride: null,
            new VortexUserSelection(vortexRoot, staging, game));

        Assert.Equal(ModManagerKind.Vortex, env.Manager);
        Assert.Equal(vortexGame, env.InstancePath);
        Assert.Equal(staging, env.StagingPath);
        Assert.Equal(game, env.GameRootPath);
        Assert.Equal(Path.Combine(game, "Data"), env.GameDataPath);
        Assert.Equal(2, env.StagingModCount);
    }

    [Fact]
    public void Discovery_MissingChosenFolder_PointsAtVortexSetup()
    {
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(Path.Combine(game, "Data"));

        var error = Assert.Throws<DirectoryNotFoundException>(() =>
            new VortexDiscovery(Log).Discover(
                game,
                new VortexUserSelection(Path.Combine(_root, "does-not-exist"), null, null)));

        Assert.Contains("Vortex setup", error.Message, StringComparison.Ordinal);
    }
}
