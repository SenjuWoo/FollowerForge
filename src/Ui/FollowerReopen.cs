using FollowerForge.BuildPipeline;
using FollowerForge.Domain;

namespace FollowerForge.Ui;

/// <summary>
/// Turns a follower that was already built back into something the window can show.
///
/// Every build writes <c>rebuild-profile.json</c> beside the plugin — the complete input it was
/// built from. Until 3.8.0 nothing could read it back, so changing one thing about a finished
/// follower meant choosing all of her again. This is the part of that which needs no window: where
/// the file is, how her belongings divide between the pickers, and which settings the window has
/// no control for and would therefore drop on the next build. Kept pure so it can be tested.
/// </summary>
public static class FollowerReopen
{
    public const string ProfileFileName = PackageLayout.ProfileFile;

    /// <summary>
    /// Accepts the profile file itself or the follower's folder, because the folder is what the
    /// build shows and what "Open output folder" opens.
    /// </summary>
    public static string? FindProfileFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var trimmed = path.Trim().Trim('"');
        if (File.Exists(trimmed)) return trimmed;
        if (!Directory.Exists(trimmed)) return null;
        // One follower's folder holds exactly one profile. A pack holds several, and guessing
        // which one was meant would open the wrong follower.
        var found = PackageLayout.FindAll(trimmed, ProfileFileName);
        return found.Count == 1 ? found[0] : null;
    }

    public static FollowerProfile Load(string path)
    {
        var file = FindProfileFile(path)
            ?? throw new FileNotFoundException(
                $"No single {ProfileFileName} was found at '{path}'. Choose the file itself, or the folder "
                + "of one follower FollowerForge built.", path);
        return ProfileIo.Load(file);
    }

    /// <summary>How a built follower's belongings divide between the window's pickers.</summary>
    public sealed record Loadout(
        IReadOnlyList<string> Armor,
        IReadOnlyList<string> Weapons,
        IReadOnlyList<string> Belongings,
        int BelongingsCount,
        IReadOnlyList<string> Ammo,
        int AmmoCount,
        IReadOnlyList<string> Spells,
        IReadOnlyList<string> Perks,
        IReadOnlyList<string> NoLongerInstalled);

    /// <summary>
    /// A saved profile holds one inventory list; the window keeps armor, weapons and belongings in
    /// separate pickers. Anything the catalogue no longer knows is reported rather than carried:
    /// it could not be shown, so it could not be removed, and it would fail the next build.
    /// </summary>
    /// <param name="kindOf">What the catalogue says a record is, or null when it is not installed.</param>
    public static Loadout SplitLoadout(FollowerProfile profile, Func<string, IndexedRecordType?> kindOf)
    {
        var armor = new List<string>();
        var weapons = new List<string>();
        var belongings = new List<string>();
        var ammo = new List<string>();
        var spells = new List<string>();
        var perks = new List<string>();
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var belongingsCount = 1;

        foreach (var item in profile.EquippedArmor.Concat(profile.InventoryItems))
        {
            if (!seen.Add(item.FormKey)) continue;
            switch (kindOf(item.FormKey))
            {
                case null: missing.Add(item.FormKey); break;
                case IndexedRecordType.Armor: armor.Add(item.FormKey); break;
                case IndexedRecordType.Weapon: weapons.Add(item.FormKey); break;
                default:
                    belongings.Add(item.FormKey);
                    belongingsCount = Math.Max(belongingsCount, item.Count);
                    break;
            }
        }

        Sort(profile.Ammo, ammo);
        Sort(profile.Spells, spells);
        Sort(profile.Perks, perks);
        var ammoCount = profile.Ammo.Count == 0 ? 100 : Math.Max(1, profile.Ammo.Max(a => a.Count));

        return new Loadout(armor, weapons, belongings, belongingsCount, ammo, ammoCount, spells, perks, missing);

        void Sort(IReadOnlyList<RecordRef> source, List<string> target)
        {
            foreach (var item in source)
            {
                if (!seen.Add(item.FormKey)) continue;
                if (kindOf(item.FormKey) is null) missing.Add(item.FormKey);
                else target.Add(item.FormKey);
            }
        }
    }

    /// <summary>0 protected, 1 essential, 2 mortal — the order the window lists them in.</summary>
    public static int MortalityIndex(FollowerProfile profile) =>
        profile.Essential ? 1 : profile.Protected ? 0 : 2;

    /// <summary>
    /// Settings a profile can hold that the window has no control for and does NOT carry into the
    /// next build. Only the redistribution declaration is left: it is a statement the author must
    /// make again, never something a reopened file makes on their behalf.
    /// </summary>
    public static IReadOnlyList<string> SettingsTheWindowCannotShow(FollowerProfile profile)
    {
        var notes = new List<string>();
        if (profile.RedistributionPermission is not null)
            notes.Add("the redistribution declaration — tick it again yourself if it still holds");
        return notes;
    }

    /// <summary>
    /// Settings the window has no control for but keeps exactly as they were (see
    /// <see cref="Carry"/>). Named after loading so nobody is surprised they are still there.
    /// </summary>
    public static IReadOnlyList<string> KeptWithoutControl(FollowerProfile profile)
    {
        var notes = new List<string>();
        var placement = profile.Placement;

        if (IsHandPlaced(placement))
            notes.Add($"a hand-placed position (cell {placement.Cell!.FormKey}) until you choose a place");

        var derived = "FF_" + new string(profile.Name.Where(char.IsLetterOrDigit).ToArray()) + ".esp";
        if (!profile.PluginName.Equals(derived, StringComparison.OrdinalIgnoreCase))
            notes.Add($"the plugin name {profile.PluginName} while her name stays the same");
        if (!string.IsNullOrWhiteSpace(profile.EditorIdPrefix))
            notes.Add($"the EditorID prefix {profile.EditorIdPrefix}");
        if (profile.Level.ScaleWithPlayer && Math.Abs(profile.Level.PlayerLevelMult - 1.0) > 0.0005)
            notes.Add($"a level multiplier of {profile.Level.PlayerLevelMult:0.###}");
        if (profile.Behavior.ExtraPackages.Count > 0)
            notes.Add($"{profile.Behavior.ExtraPackages.Count} extra AI package(s)");
        if (profile.Strategy != OutputStrategy.PackLocalReference || profile.HubPluginName is not null)
            notes.Add("the shared-hub output strategy");
        if (profile.Appearance.CharGenNifPath is not null || profile.Appearance.JslotPath is not null)
            notes.Add("an explicit head mesh or preset path while the face stays the same");
        if (profile.Ai is not { Assistance: 2, Morality: 0, Energy: 50 }
            || profile.Ai.Aggression != (profile.Ai.Confidence == 4 ? 1 : 0))
            notes.Add("custom AI values other than temperament");
        if (profile.EnemyToAlly.TomeName is { Length: > 0 })
            notes.Add("a custom spell tome name");
        if (profile.BuildTimestampUnix > 0)
            notes.Add("a pinned build timestamp");
        return notes;
    }

    /// <summary>
    /// True when the window's face choice names the same export the opened profile had. RaceMenu
    /// writes "&lt;name&gt;_head.nif" while a saved profile may carry the bare name (or the reverse),
    /// and an opened profile can also have no export name at all (explicit paths only); both
    /// count as unchanged, so her appearance block stands instead of being reset to defaults.
    /// </summary>
    public static bool SameFaceExport(string? opened, string? built) =>
        opened is null
            ? built is null
            : built is not null
              && (opened.Equals(built, StringComparison.OrdinalIgnoreCase)
                  || opened.Equals(built + "_head", StringComparison.OrdinalIgnoreCase)
                  || built.Equals(opened + "_head", StringComparison.OrdinalIgnoreCase));

    /// <summary>A position given as a cell and coordinates rather than a place from the library.</summary>
    public static bool IsHandPlaced(PlacementSpec placement) =>
        placement.LocationId is null && placement.Cell is { } cell
        && (placement.Worldspace is not null
            || placement is not { X: 0f, Y: 0f, Z: 0f }
            || !cell.FormKey.Equals("01A270:Skyrim.esm", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The profile the window builds, with everything it has no control for taken from the
    /// profile it opened. The window writes only what it shows; without this, opening a follower
    /// and pressing Build silently reset her EditorID prefix, plugin name, level multiplier,
    /// hand-placed position, extra packages and the rest to defaults.
    ///
    /// Her story, commentary, affinity and every dialogue field are not handled here: the window
    /// holds those as the opened records and edits them field by field, so they arrive intact.
    /// </summary>
    /// <param name="opened">The profile last opened (file, draft or template); null for a blank start.</param>
    /// <param name="built">What the window's controls say.</param>
    /// <param name="placeChosen">True when a place from the library is selected on the Place page.</param>
    public static FollowerProfile Carry(FollowerProfile? opened, FollowerProfile built, bool placeChosen)
    {
        if (opened is null) return built;

        var sameName = string.Equals(opened.Name.Trim(), built.Name.Trim(), StringComparison.Ordinal);
        var sameFace = SameFaceExport(opened.Appearance.CharGenExportName, built.Appearance.CharGenExportName);

        return built with
        {
            EditorIdPrefix = opened.EditorIdPrefix,
            PluginName = sameName && !string.IsNullOrWhiteSpace(opened.PluginName) ? opened.PluginName : built.PluginName,
            Strategy = opened.Strategy,
            HubPluginName = opened.HubPluginName,
            FrameworkIntegration = opened.FrameworkIntegration,
            BuildTimestampUnix = opened.BuildTimestampUnix,
            Level = built.Level with { PlayerLevelMult = opened.Level.PlayerLevelMult },
            Behavior = built.Behavior with { ExtraPackages = opened.Behavior.ExtraPackages },
            Ai = built.Ai with
            {
                // Aggression follows the temperament box; an opened value survives only while
                // the temperament it came with is unchanged.
                Aggression = built.Ai.Confidence == opened.Ai.Confidence ? opened.Ai.Aggression : built.Ai.Aggression,
                Assistance = opened.Ai.Assistance,
                Morality = opened.Ai.Morality,
                Energy = opened.Ai.Energy,
            },
            EnemyToAlly = built.EnemyToAlly with { TomeName = opened.EnemyToAlly.TomeName },
            // Same face: the opened appearance block (explicit paths, head parts, tints) stands.
            Appearance = sameFace ? opened.Appearance : built.Appearance,
            Placement = !placeChosen && IsHandPlaced(opened.Placement) ? opened.Placement : built.Placement,
        };
    }

    /// <summary>The line shown after a follower is loaded: what came back, and what did not.</summary>
    public static string Describe(
        FollowerProfile profile, IReadOnlyList<string> notInstalled, IReadOnlyList<string> notShown,
        IReadOnlyList<string>? kept = null)
    {
        var text = $"Loaded {profile.Name}. Change what you like and build again.";
        if (notInstalled.Count > 0)
            text += $" {notInstalled.Count} choice(s) are not in your load order any more and were left out: "
                    + string.Join(", ", notInstalled.Take(4))
                    + (notInstalled.Count > 4 ? $" and {notInstalled.Count - 4} more" : "") + ".";
        if (kept is { Count: > 0 })
            text += " Kept as it was, with no control here: " + string.Join("; ", kept) + ".";
        if (notShown.Count > 0)
            text += " This window has no control for, and will not keep: " + string.Join("; ", notShown) + ".";
        return text;
    }
}
