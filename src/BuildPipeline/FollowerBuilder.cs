using System.Text.Json;
using System.Text.Json.Serialization;
using FollowerForge.AssetIndex;
using FollowerForge.Domain;
using FollowerForge.ModManagers;
using FollowerForge.SkyrimRecords;
using FollowerForge.Validation;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Serilog;

namespace FollowerForge.BuildPipeline;

/// <summary>
/// Atomic follower build: compile → write to a private staging dir → validate (ship-gate +
/// Mutagen reopen) → emit manifests → publish to the workspace. Nothing is written outside the
/// workspace; game/staging are read-only and guarded.
/// </summary>
public sealed class FollowerBuilder(ILogger log)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public sealed record BuildResult(
        bool Success,
        string OutputDirectory,
        string PluginPath,
        FollowerManifest Manifest,
        ValidationReport Validation);

    /// <param name="workspaceRoot">Root of the FollowerForge workspace (must be writable).</param>
    /// <param name="location">
    /// Explicit spawn point. Normally left null: the builder resolves
    /// <see cref="PlacementSpec.LocationId"/> from the location library.
    /// </param>
    /// <param name="publishRoot">
    /// Optional user-chosen parent for the published follower folder. When set, the plugin
    /// lands in <c>publishRoot\\Name</c> (so a Vortex/MO2 mods folder becomes one installable
    /// mod per follower) and that explicit destination is allowed even if it sits under a
    /// manager staging root. Staging still uses <paramref name="workspaceRoot"/>.
    /// </param>
    public BuildResult Build(
        FollowerProfile profile,
        EnvironmentSnapshot env,
        string workspaceRoot,
        SpawnLocation? location = null,
        CatalogDb? catalog = null,
        string? publishRoot = null)
    {
        var guard = EnvironmentDiscovery.CreateGuard(env);
        guard.EnsureWritable(workspaceRoot);
        var finalParent = string.IsNullOrWhiteSpace(publishRoot)
            ? Path.Combine(workspaceRoot, "builds")
            : Path.GetFullPath(publishRoot.Trim().Trim('"'));
        if (!string.IsNullOrWhiteSpace(publishRoot))
        {
            // An explicit mods destination must never exempt the game or saves.
            var hardGuard = new WriteGuard();
            hardGuard.Protect(env.GameRootPath);
            hardGuard.Protect(env.GameDataPath);
            hardGuard.Protect(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games", "Skyrim Special Edition"));
            hardGuard.EnsureWritable(finalParent);
            guard.Allow(finalParent);
        }
        guard.EnsureWritable(finalParent);

        var report = new ValidationReport();
        profile = HydrateProfile(profile, env, catalog, report);
        var buildTimeUtc = ResolveBuildTime(profile);
        ValidateProfileReferences(profile, catalog, report);
        var buildId = DeterministicBuildId(profile);
        var staging = Path.Combine(workspaceRoot, ".staging", buildId);
        var finalDir = Path.Combine(finalParent, SafeName(profile.Name));

        // Clean staging (idempotent, deterministic).
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);

        // Materialise the MO2 hardlink plugin view once so every open-by-filename path
        // (records, cells, master expansion) sees mod-only masters such as SOSVoices.esm.
        // Vortex keeps PluginReadRoot == GameDataPath; no view work.
        var pluginReadRoot = EnsurePluginReadRoot(env, log);

        // 1. Compile. Resolve the source combat style first when the profile asks to clone it,
        //    keeping the source plugin open until compilation has duplicated the record.
        var compiler = new FollowerCompiler(log);
        using var resolver = new RecordResolver(pluginReadRoot, log,
            mk => Mo2PathResolver.ResolvePlugin(env, mk.FileName.String));
        ICombatStyleGetter? cstyToClone = null;
        if (profile.CombatStyle is { CloneIntoPlugin: true } cs)
        {
            cstyToClone = resolver.ResolveCombatStyle(cs.Style.FormKey);
            if (cstyToClone is null)
                report.Add(ValidationSeverity.Warning, "CSTY_CLONE_UNRESOLVED",
                    $"Combat style {cs.Style.FormKey} could not be opened for cloning; referencing it instead.");
        }
        location ??= ResolveLocation(profile, report);

        // Fetch the target cell's own definition so the placement override reproduces its
        // lighting/flags instead of blanking them. Library locations and manual Placement.Cell
        // both need this — previously manual Cell was ignored and cellSource stayed null.
        using var cellSources = new CellSourceResolver(pluginReadRoot, log,
            mk => Mo2PathResolver.ResolvePlugin(env, mk.FileName.String));
        ICellGetter? cellSource = null;
        if (location is not null)
        {
            cellSource = cellSources.Resolve(Mutagen.Bethesda.Plugins.FormKey.Factory(location.PlacementCellFormKey));
            if (cellSource is null)
                report.Add(ValidationSeverity.Warning, "LOCATION_CELL_UNREADABLE",
                    $"Could not read '{location.Display}' from {location.RequiredPlugin}; " +
                    "the placement override may not carry the room's lighting.");
        }
        else if (profile.Placement.Cell is { } manualCell)
        {
            cellSource = cellSources.Resolve(Mutagen.Bethesda.Plugins.FormKey.Factory(manualCell.FormKey));
            if (cellSource is null)
                report.Add(ValidationSeverity.Warning, "LOCATION_CELL_UNREADABLE",
                    $"Could not read manual placement cell {manualCell.FormKey}; " +
                    "the placement override may not carry the room's lighting.");
        }

        // The voice type's EditorID names the folder the game reads voice files from, so it has to
        // come from the record itself rather than from the display name shown in the wizard.
        var voiceTypeEditorId = resolver.ResolveVoiceTypeEditorId(profile.VoiceType.FormKey);
        if (VoiceSuitability.Blocker(voiceTypeEditorId) is { } voiceBlocker)
            report.Add(ValidationSeverity.Error, "VOICE_UNSUITABLE",
                $"'{voiceTypeEditorId}' is a {voiceBlocker} and cannot be used for a follower.");
        ReportVoiceCoverage(profile, report);
        ReportCreatureRace(profile, catalog, report);
        ReportMarriage(profile, voiceTypeEditorId, report);
        if ((profile.Dialogue.HasContent || profile.Commentary.HasContent) && voiceTypeEditorId is null)
            report.Add(ValidationSeverity.Error, "DIALOGUE_VOICE_UNRESOLVED",
                $"Custom dialogue needs the EditorID of voice type {profile.VoiceType.FormKey}, " +
                "which could not be read from its plugin. The lines would be silent.");

        var vampireRace = ResolveVampireRace(profile, catalog, report);

        // A preset carries the head parts it was built with, and each one names a FormList of the
        // races it may be used on. Built as a race that is not in that list, the part is still
        // written and the engine silently leaves it off her. The race compared is the one the NPC
        // will actually carry, so a vampire is judged against the vampire race rather than exempted.
        ReportHeadPartRaces(profile.Appearance,
            (vampireRace ?? FormKey.Factory(profile.Race.FormKey)).ToString(),
            key => resolver.ResolveHeadPart(key,
                catalog is null ? null : listKey => catalog.GetRecord(listKey)?.WinningPlugin,
                catalog is null ? null : lookupKey => catalog.GetRecord(lookupKey) is not null),
            report, catalogueAvailable: catalog is not null);

        var alternateSpawns = ResolveAlternateSpawns(profile, cellSources, report);

        // RaceMenu's tint slots are positions in the race's tint-mask list, not the TINP index the
        // NPC record stores (Nord female skin tone is 24, not 0). Read the mask list of the race
        // she will actually carry (vampire form included) so the compiler can map each layer.
        var tintMaskIndices = resolver.ResolveRaceTintMaskIndices(
            (vampireRace ?? FormKey.Factory(profile.Race.FormKey)).ToString(),
            profile.Female,
            catalog is null ? null : key => catalog.GetRecord(key)?.WinningPlugin);
        if (tintMaskIndices is not null)
        {
            var unmapped = profile.Appearance.TintLayers
                .Where(tint => tint.Index >= tintMaskIndices.Count)
                .Select(tint => tint.Index)
                .Distinct()
                .OrderBy(index => index)
                .ToList();
            if (unmapped.Count > 0)
                report.Add(ValidationSeverity.Warning, "PRESET_TINT_UNMAPPED",
                    $"The preset names tint slot(s) {string.Join(", ", unmapped)}, which her race has no "
                    + "tint mask for; those layers were left out. If the preset was saved on another "
                    + "race, re-save it with RaceMenu on this race.");
        }

        // Outdoor placements also need the worldspace record itself: the plugin carries it as the
        // parent of the cell, and an empty one would replace the real worldspace's settings.
        var compiled = compiler.Compile(profile, location, cstyToClone, cellSource, voiceTypeEditorId,
            vampireRace, alternateSpawns, cellSources.ResolveWorldspace, tintMaskIndices);

        // 2. Write plugin into the package's Data-relative root.
        var pluginRel = profile.PluginName;
        var stagedPlugin = Path.Combine(staging, pluginRel);
        var writer = new PluginWriter(log);
        IReadOnlyList<ModKey>? masterOrder = null;
        string? masterRoot = null;
        // Master chain expansion must open real TES4 headers. Under MO2 those live in the
        // hardlink plugin view (and underlying mod folders), never only in Steam Data.
        if (env.ActiveProfileId is not null && Directory.Exists(pluginReadRoot))
        {
            var (entries, _) = new LoadOrderBuilder(log).BuildEntryList(env);
            masterOrder = PluginLists.ImplicitBaseMasters
                .Concat(entries.Where(e => e.Enabled).Select(e => e.PluginFileName))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => ModKey.FromFileName(name))
                .ToList();
            masterRoot = pluginReadRoot;
        }
        writer.Write(compiled.Mod, stagedPlugin, masterOrder, masterRoot);

        // 3. Validate: ship-gate header rules + Mutagen reopen.
        //    Masters are computed by Mutagen at write time, so read them back from the file.
        EspHeaderValidator.Validate(stagedPlugin, report, requireEsl: true);
        IReadOnlyList<string> masters = compiled.Masters;
        try
        {
            var reopened = writer.Reopen(stagedPlugin);
            masters = reopened.Masters;
            if (reopened.NpcCount < 1)
                report.Add(ValidationSeverity.Error, "REOPEN_NPC", "Reopened plugin has no NPC records");
            if (!reopened.IsLight)
                report.Add(ValidationSeverity.Error, "REOPEN_ESL", "Reopened plugin is not ESL-flagged");
        }
        catch (Exception ex)
        {
            report.Add(ValidationSeverity.Error, "REOPEN_FAIL", $"Mutagen could not reopen the plugin: {ex.Message}");
        }

        // 4. Follower-correctness validation.
        FollowerValidator.ValidateFile(stagedPlugin, profile, report);
        ValidateInstalledMasters(masters, env, catalog, report);
        ValidateMasterClosure(profile, masters, catalog, report, compiled.CombatStyleCloned);
        ValidateEquipmentSlots(profile, catalog, report);
        ValidateVoiceCapability(profile, report, catalog);
        ReportSharingRequirements(masters, report, catalog);

        // 4b. Dialogue audio and the SEQ file. Both need the master list read back from the
        //     written plugin, so this runs after the reopen above.
        BuildDialogueAssets(profile, compiled, staging, masters, voiceTypeEditorId, report);

        // 4c. The evolution script, when the user opted into it.
        WriteEvolutionScript(profile, compiled, staging, report);
        WriteTransformScript(profile, compiled, staging, report);
        WriteRandomSpawnScript(compiled, staging, report);
        WriteSummonScript(profile, compiled, staging, report);
        WriteCommentaryScript(profile, compiled, staging, report);

        // 5. FaceGen dirty-swap (optional — only when the profile names a CharGen export).
        var faceGen = RunFaceGen(profile, compiled, env, staging, report, catalog, resolver);

        // 5b. Appearance assets: swap in free modder's resources, or copy into the author's own
        //     hub (which requires a written redistribution declaration).
        var hubResult = ApplyHubAssets(profile, faceGen, env, staging, report, catalog);

        // 5c. Her hostile form is a second NPC, and FaceGen is found by FormID. Done after the hub
        //     stage so the copy carries the same retargeted texture paths as the original.
        if (compiled.EnemyToAlly is { } hostile
            && MirrorFaceGen(staging, profile.PluginName, compiled.NpcFormKey.ID, hostile.EnemyNpc.ID) > 0)
            report.Add(ValidationSeverity.Info, "E2A_FACE_COPIED",
                "Her hostile form uses the same face files as her ally form.");

        // 6. Manifests (using the written master list).
        // Reports go in FollowerForge\<plugin>\, not the package root: the package is installed
        // into Data as it stands, and root-level files of the same name from every follower are
        // what Vortex and MO2 reported as conflicts.
        var reports = Path.Combine(staging, PackageLayout.ReportFolder(profile.PluginName));
        Directory.CreateDirectory(reports);
        var manifest = BuildManifest(profile, compiled, masters, faceGen?.Result, buildTimeUtc);
        WriteJson(Path.Combine(reports, PackageLayout.ManifestFile), manifest);
        WriteJson(Path.Combine(reports, PackageLayout.ProfileFile), profile);
        WriteJson(Path.Combine(reports, "source-assets.json"), BuildSourceAssets(profile, faceGen, hubResult));
        WriteJson(Path.Combine(reports, "dependency-report.json"), BuildDependencyReport(profile, masters, faceGen, catalog));
        File.WriteAllText(Path.Combine(reports, "credits.md"), BuildCredits(profile, masters, faceGen, buildTimeUtc));
        // Said once, only when she actually carries a script.
        if (compiled.Evolution is not null || compiled.Transformation is not null
            || compiled.RandomSpawn is not null || compiled.EnemyToAlly is not null
            || compiled.Character?.CommentaryQuest is not null)
            report.Add(ValidationSeverity.Warning, "SCRIPTED_FOLLOWER", FrameworkNote);

        File.WriteAllText(Path.Combine(reports, "build-report.html"), BuildReportHtml(profile, manifest, report));
        TestingNotes.Write(reports, profile, compiled, location);
        SharePackageDocuments.WriteAll(staging, profile, masters, hubResult, reports);
        StampGeneratedTree(staging, buildTimeUtc);

        // 6. Publish atomically only if valid.
        if (report.HasErrors)
        {
            log.Error("Build for {Name} FAILED validation; not publishing.", profile.Name);
            return new BuildResult(false, staging, stagedPlugin, manifest, report);
        }

        DirectoryPublisher.Publish(staging, finalDir, log);
        var publishedPlugin = Path.Combine(finalDir, pluginRel);
        log.Information("Published follower {Name} → {Dir}", profile.Name, finalDir);
        return new BuildResult(true, finalDir, publishedPlugin, manifest, report);
    }

    /// <summary>
    /// Turns the profile's LocationId into a real spawn point. A missing library or unknown id
    /// is reported, never silently ignored — otherwise the follower would quietly appear in
    /// Whiterun instead of where the user chose.
    /// </summary>
    private SpawnLocation? ResolveLocation(FollowerProfile profile, ValidationReport report)
    {
        var id = profile.Placement.LocationId;
        if (string.IsNullOrWhiteSpace(id)) return null;

        var library = LocationLibraryBuilder.Load();
        if (library is null)
        {
            report.Add(ValidationSeverity.Error, "LOCATION_NO_LIBRARY",
                $"Profile asks for location '{id}' but no library exists. Run 'FollowerForge.Cli.exe locations --scan'.");
            return null;
        }

        var match = library.Locations.FirstOrDefault(l => l.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            report.Add(ValidationSeverity.Error, "LOCATION_UNKNOWN",
                $"Location '{id}' is not in the library ({library.Locations.Count} places known).");
            return null;
        }
        if (!match.Placeable)
        {
            report.Add(ValidationSeverity.Error, "LOCATION_NOT_PLACEABLE",
                $"'{match.Display}' is an outdoor grid cell from an older library; rescan the locations " +
                "('FollowerForge.Cli.exe locations --scan') or pick another place.");
            return null;
        }
        return match;
    }

    /// <summary>
    /// Makes old profiles safe to rebuild and turns a RaceMenu selection into complete,
    /// serialized NPC-record appearance. The original export assets are still resolved later.
    /// </summary>
    private FollowerProfile HydrateProfile(
        FollowerProfile profile,
        EnvironmentSnapshot env,
        CatalogDb? catalog,
        ValidationReport report)
    {
        var equipped = profile.EquippedArmor;
        if (equipped.Count == 0 && catalog is not null)
        {
            equipped = profile.InventoryItems
                .Where(item => catalog.GetRecord(item.FormKey)?.Type == IndexedRecordType.Armor)
                .ToList();
        }

        var inventory = profile.InventoryItems.ToList();
        foreach (var armor in equipped)
            if (!inventory.Any(item => item.FormKey.Equals(
                    armor.FormKey, StringComparison.OrdinalIgnoreCase)))
                inventory.Add(armor);

        var appearance = profile.Appearance;
        AppearanceSpec? parsedAppearance = null;
        if (appearance.JslotPath is { } explicitJslot && File.Exists(explicitJslot))
        {
            parsedAppearance = new CharGenDiscovery(log).ReadJslotAppearance(explicitJslot);
        }
        else if (!string.IsNullOrWhiteSpace(appearance.CharGenExportName))
        {
            var export = FindCharGenExport(appearance.CharGenExportName, env);
            parsedAppearance = export?.PresetAppearance;
            if (export is null)
            {
                report.Add(ValidationSeverity.Error, "FACE_EXPORT_MISSING",
                    $"RaceMenu face export '{appearance.CharGenExportName}' is no longer present.");
            }
            else if (parsedAppearance is null)
            {
                report.Add(ValidationSeverity.Error, "FACE_PRESET_MISSING",
                    $"'{appearance.CharGenExportName}' has a head export but no readable matching jslot. " +
                    "Export/save the RaceMenu preset with the same name so the NPC record can match the head.");
            }
        }

        if (parsedAppearance is not null)
        {
            // Counted in the same read as the rest of the preset instead of re-parsing the file.
            ReportPresetBodyShape(parsedAppearance.BodyMorphCount, report);

            appearance = appearance with
            {
                HeadParts = appearance.HeadParts.Count > 0
                    ? appearance.HeadParts
                    : parsedAppearance.HeadParts,
                HeadPartTypes = appearance.HeadParts.Count > 0
                    ? appearance.HeadPartTypes
                    : parsedAppearance.HeadPartTypes,
                Weight = parsedAppearance.Weight,
                FaceMorphs = appearance.FaceMorphs.Count > 0
                    ? appearance.FaceMorphs
                    : parsedAppearance.FaceMorphs,
                FacePresets = appearance.FacePresets.Count > 0
                    ? appearance.FacePresets
                    : parsedAppearance.FacePresets,
                TintLayers = appearance.TintLayers.Count > 0
                    ? appearance.TintLayers
                    : parsedAppearance.TintLayers,
                FaceTextures = appearance.FaceTextures.Count > 0
                    ? appearance.FaceTextures
                    : parsedAppearance.FaceTextures,
                HairColorArgb = appearance.HairColorArgb ?? parsedAppearance.HairColorArgb,
                SkinToneRgba = appearance.SkinToneRgba ?? parsedAppearance.SkinToneRgba,
                HeadTextureSet = appearance.HeadTextureSet ?? parsedAppearance.HeadTextureSet,
                SliderCount = parsedAppearance.SliderCount,
                SculptedVertices = parsedAppearance.SculptedVertices,
            };
            ReportSliderOnlyPreset(appearance, report);
        }

        appearance = ResolveComplexion(appearance, catalog, report);

        // Surfaced on the FINAL appearance, so the warning states what the NPC record will
        // actually carry — whether the gap came from an old preset or from an unresolved ref.
        if (appearance.UnresolvedHeadParts > 0)
            report.Add(ValidationSeverity.Warning, "PRESET_HEADPART_UNRESOLVED",
                $"{appearance.UnresolvedHeadParts} head part(s) in the preset could not be resolved to a record — "
                + "her hair/eyes/brows may be missing in game. Enable the mod that provides them and "
                + "re-save the preset with RaceMenu.");
        if (appearance.TintLayers.Count > 0 && appearance.HeadTextureSet is null)
            report.Add(ValidationSeverity.Warning, "PRESET_NO_HEAD_TEXTURE",
                "The appearance carries tint layers but no head texture set (complexion) — her face will "
                + "use her race's default complexion while the tint carries the preset's colors, so face "
                + "and body tones can disagree. Re-save the preset with RaceMenu so it records the "
                + "complexion it was built on, and install that complexion mod."
                + (appearance.FaceTextures.Count > 0
                    ? $" Its {appearance.FaceTextures.Count} face texture path(s) did not match any installed TextureSet record either."
                    : ""));

        ReportHeadParts(appearance, catalog, report);

        return profile with
        {
            Appearance = appearance,
            EquippedArmor = equipped,
            InventoryItems = inventory,
        };
    }

    /// <summary>
    /// Warns when a preset's whole shape lives in RaceMenu sliders with nothing sculpted.
    ///
    /// Only two things reach a follower's face: the vanilla 19 morphs, which go on the NPC
    /// record, and geometry, which is baked into the exported head mesh. RaceMenu's extra
    /// sliders (CME_/EFM_/SPG_) are neither — they move the head's NODES on a live actor, which
    /// is why the same preset can look right on your character and flat on a follower. Measured
    /// on this install: no chargen .tri defines a single one of those names as a vertex morph.
    ///
    /// A preset that also sculpts is fine: sculpt is real geometry and bakes.
    /// </summary>
    /// <summary>
    /// Says what pinning a body costs. Leaving it null is the normal case: she then wears whatever
    /// body the player installed, which is what OBody needs in order to reshape her at all.
    /// </summary>
    internal static void ReportPinnedBody(RecordRef? skin, ValidationReport report)
    {
        if (skin is null) return;

        report.Add(ValidationSeverity.Info, "BODY_PINNED",
            $"Her body is pinned to skin record {skin.FormKey}, so the mod that defines it becomes "
            + "a hard requirement for anyone who installs her, and OBody will no longer reshape "
            + "her. Leave the body empty to use whatever body the player already has.");
    }

    private static void ReportSliderOnlyPreset(AppearanceSpec appearance, ValidationReport report)
    {
        if (appearance.SliderCount < 10 || appearance.SculptedVertices > 0) return;

        report.Add(ValidationSeverity.Warning, "FACE_SLIDERS_WITHOUT_SCULPT",
            $"This preset shapes the face with {appearance.SliderCount} RaceMenu slider values and "
            + "sculpts nothing. Those sliders move the head's nodes on a live actor — they are not "
            + "geometry, and an NPC has nowhere to store them, so she will come out flatter than "
            + "the preset looks on your own character. To carry the look across, sculpt the face "
            + "in RaceMenu's Sculpt tab (even roughly) before exporting the head, or start from a "
            + "preset that already has sculpt data.");
    }

    /// <summary>
    /// Names a head part the engine will not put on her. A head part's `ValidRaces` field holds a
    /// FormList of races, not a race — reading it as a race is what made 3.7.5 and 3.7.6 compare a
    /// FormList's FormID against a race's and always find a mismatch, and it is why 3.7.6 needed a
    /// same-plugin shortcut that guessed. Membership in the list is the fact the engine acts on.
    ///
    /// A list that cannot be read is reported as unknown. Guessing either way would be worse than
    /// saying nothing, because a confident wrong answer is what this audit exists to stop.
    /// </summary>
    internal static void ReportHeadPartRaces(
        AppearanceSpec appearance, string npcRace,
        Func<string, HeadPartFacts?> lookup, ValidationReport report,
        bool catalogueAvailable = true)
    {
        // Pair every preset part with its resolved record so a warning can name the exact part
        // instead of collapsing several bad parts into one sentence about "a head part". The slot
        // label comes from the record's own type: the preset's `type` field and the HDPT TypeEnum
        // are different vocabularies, and printing both produced contradictions like "Misc is a
        // Face head part". The record is what the engine acts on.
        var parts = new List<(string Key, HeadPartFacts Facts)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < appearance.HeadParts.Count; i++)
        {
            var key = appearance.HeadParts[i].FormKey;
            // Two slots can name one record; that is one part with one problem.
            if (!seen.Add(key)) continue;
            var presetSlot = i < appearance.HeadPartTypes.Count && appearance.HeadPartTypes[i] >= 0
                ? HeadPartSlotName(appearance.HeadPartTypes[i])
                : "unknown slot";
            if (lookup(key) is not { } facts)
            {
                // No answer at all. Silence here let an unusable preset part pass unreported.
                report.Add(ValidationSeverity.Warning, "PRESET_HEADPART_MISSING",
                    $"'{key}' ({presetSlot}) could not be looked up, so whether it is installed for her is "
                    + "unknown. Nothing about that part is claimed either way.");
                continue;
            }
            if (facts.Missing)
            {
                report.Add(ValidationSeverity.Warning, "PRESET_HEADPART_MISSING",
                    facts.MissingPlugin
                        ? $"'{key}' ({presetSlot}) is not installed: {facts.MissingIn} does not exist in this "
                          + "load order, so the game will drop that part. Reinstall that mod, or re-save the "
                          + "preset without it."
                        : $"'{key}' ({presetSlot}) is named by the preset, but {facts.MissingIn} does not contain "
                          + "it, so the game will drop that part. The preset and the installed plugins disagree — "
                          + "re-save the preset in game, or install the plugin that defines it.");
                continue;
            }
            parts.Add((key, facts));
        }
        if (parts.Count == 0) return;

        static string Name(string key, HeadPartFacts facts) =>
            $"'{facts.EditorId ?? "unnamed"}' ({key}, {facts.Type ?? "unknown slot"})";

        if (!catalogueAvailable)
            report.Add(ValidationSeverity.Info, "PRESET_HEADPART_BASE_RECORDS",
                "No catalogue was built for this run, so head parts and their race lists were read from the "
                + "plugins that define them. A later plugin overriding either record is not seen here — this "
                + "report covers defining records only.");
        else if (parts.Any(p => p.Facts.OverrideUnchecked))
            report.Add(ValidationSeverity.Info, "PRESET_HEADPART_OVERRIDES_UNCHECKED",
                "The catalogue has no entry for "
                + string.Join(", ", parts.Where(p => p.Facts.OverrideUnchecked).Select(p => p.Key))
                + ", so whether a later plugin overrides those records was never checked. They were read from "
                + "the plugins that define them. A missing index entry is not proof that nothing overrides them.");

        // One warning per affected part, each naming the reason it could not be judged.
        foreach (var (key, facts) in parts)
        {
            if (facts.RecordUnreadable)
            {
                report.Add(ValidationSeverity.Warning, "PRESET_HEADPART_RECORD_UNKNOWN",
                    $"{Name(key, facts)} is overridden by {facts.PartOverriddenBy}, which could not be "
                    + "opened, so what that part allows is unknown. The record it replaces is not used for a "
                    + "verdict, because the game does not read it.");
                continue;
            }

            if (facts.ValidRacesFormList is not null && facts.ValidRaceFormKeys is null)
                report.Add(ValidationSeverity.Warning, "PRESET_HEADPART_RACE_UNKNOWN",
                    $"{Name(key, facts)} names race list "
                    + $"{facts.ValidRacesFormListEditorId ?? facts.ValidRacesFormList}, which could not be read, "
                    + "so whether it applies to her is unknown. "
                    + (facts.ValidRacesOverriddenBy is { } winner
                        ? $"That list is overridden by {winner}, and the override could not be opened."
                        : "Check the list in xEdit before trusting either answer."));
        }

        var excluded = parts.Where(p =>
            p.Facts.ValidRaceFormKeys is { } races
            && !races.Any(race => string.Equals(race, npcRace, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        foreach (var (key, facts) in excluded)
            report.Add(ValidationSeverity.Warning, "PRESET_HEADPART_OTHER_RACE",
                $"{Name(key, facts)} is a {facts.Type ?? "head"} head part whose race list "
                + $"({facts.ValidRacesFormListEditorId ?? facts.ValidRacesFormList}) does not contain {npcRace}, "
                + $"so the game will leave it off her. The list holds: {string.Join(", ", facts.ValidRaceFormKeys!)}. "
                + "Head parts come with the preset: re-save the preset on her race, or build her as the race "
                + "the preset was made on.");

        // A part with no restriction is applied to every race, so a preset made on another race still
        // ships that race's hair. The mesh is modelled around a skull she does not have, which is
        // what leaves hair sitting low and oversized around a follower's jaw.
        var unrestrictedHair = parts.FirstOrDefault(p =>
            p.Facts.ValidRacesFormList is null
            && string.Equals(p.Facts.Type, "Hair", StringComparison.OrdinalIgnoreCase));
        if (excluded.Count > 0 && unrestrictedHair.Facts is not null)
        {
            // A custom-race mod keeps its meshes under DWRaces\<Race>\; naming that race turns
            // "your hair sits wrong" into "this hair was built for a TigerKhajiit skull".
            var hairRace = RaceFromMeshPath(unrestrictedHair.Facts.ModelPath);
            report.Add(ValidationSeverity.Warning, "PRESET_HAIR_OTHER_RACE",
                $"The preset's hair ({Name(unrestrictedHair.Key, unrestrictedHair.Facts)}, "
                + $"mesh {unrestrictedHair.Facts.ModelPath ?? "path unknown"}) carries no race restriction at all, "
                + "so the game puts it on every race — including hers. It was modelled for the preset's head, not "
                + "the one she will have, which is what makes a custom follower's hair sit wrong on her skull."
                + (hairRace is null
                    ? ""
                    : $" The mesh lives in the {hairRace} race folder, so it was built for a {hairRace} head.")
                + " Build her as the preset's race, or use a preset made for hers.");
        }
    }

    /// <summary>
    /// The race a head-part mesh was built for, when the path names one. Custom-race mods keep their
    /// parts under `DWRaces/&lt;Race&gt;/...`; vanilla parts carry no race in the path at all.
    /// </summary>
    internal static string? RaceFromMeshPath(string? meshPath)
    {
        if (string.IsNullOrWhiteSpace(meshPath)) return null;
        var parts = meshPath.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
            if (parts[i].Equals("DWRaces", StringComparison.OrdinalIgnoreCase)
                || parts[i].Equals("Races", StringComparison.OrdinalIgnoreCase))
                return parts[i + 1];
        return null;
    }

    /// <summary>
    /// States what the NPC record's head-part list will actually contain, by slot. GitHub issue #2
    /// ("hair below the head") has stayed open for four versions because a build never said which
    /// hair it wrote: a screenshot of a displaced mesh cannot be traced back to a record. Naming
    /// the slot, the FormID and the EditorID turns the next report into something to check rather
    /// than guess at.
    ///
    /// Two arrangements are reported because the game cannot honour them. Skyrim applies one part
    /// per slot, so a preset naming two hairs loses one; and a preset naming no Hair part at all
    /// builds a bald follower while every other screen stays green.
    /// </summary>
    internal static void ReportHeadParts(
        AppearanceSpec appearance, CatalogDb? catalog, ValidationReport report)
    {
        if (appearance.HeadParts.Count == 0) return;

        var slots = new List<(int Slot, string Key)>();
        for (var i = 0; i < appearance.HeadParts.Count; i++)
        {
            var key = appearance.HeadParts[i].FormKey;
            var slot = i < appearance.HeadPartTypes.Count ? appearance.HeadPartTypes[i] : -1;
            slots.Add((slot, key));
            var editorId = catalog?.GetRecord(key)?.EditorId;
            report.Add(ValidationSeverity.Info, "PRESET_HEADPART",
                $"{HeadPartSlotName(slot)} = {key}"
                + (editorId is null ? " (not in the catalogue)" : $" \"{editorId}\""));
        }

        foreach (var duplicate in slots
                     .Where(entry => entry.Slot >= 0)
                     .GroupBy(entry => entry.Slot)
                     .Where(group => group.Count() > 1))
            report.Add(ValidationSeverity.Warning, "PRESET_HEADPART_DUPLICATE",
                $"The preset names {duplicate.Count()} head parts for the {HeadPartSlotName(duplicate.Key)} "
                + "slot. Skyrim applies one part per slot, so only the first is used and the rest are "
                + "dropped without a word. Clear the extra entry in RaceMenu and re-save the preset.");

        if (slots.All(entry => entry.Slot != HeadPartSlot.Hair))
            report.Add(ValidationSeverity.Warning, "PRESET_NO_HAIR_PART",
                "The preset names head parts but none of them is a Hair part, so she will be bald in "
                + "game even though the preset showed hair. Hair that comes from a wig (an armor piece "
                + "rather than a head part) never reaches an NPC; pick a real hair part in RaceMenu and "
                + "re-save the preset.");
    }

    /// <summary>Skyrim's head-part slot values, as an NPC record's PNAM list uses them.</summary>
    private static class HeadPartSlot
    {
        public const int Misc = 0;
        public const int Face = 1;
        public const int Eyes = 2;
        public const int Hair = 3;
        public const int FacialHair = 4;
        public const int Scar = 5;
        public const int Eyebrows = 6;
    }

    private static string HeadPartSlotName(int slot) => slot switch
    {
        HeadPartSlot.Misc => "Misc",
        HeadPartSlot.Face => "Face",
        HeadPartSlot.Eyes => "Eyes",
        HeadPartSlot.Hair => "Hair",
        HeadPartSlot.FacialHair => "FacialHair",
        HeadPartSlot.Scar => "Scar",
        HeadPartSlot.Eyebrows => "Eyebrows",
        _ => $"slot {slot}",
    };

    /// <summary>
    /// RaceMenu writes the head texture set as a bare "Plugin.esp|001234" string with no hint of
    /// whether the plugin is light, so the local id can be off by the ESL mask. Confirm the id
    /// really names a TXST, try the light form, and otherwise return null — a complexion is worth
    /// a warning, never a failed build.
    /// </summary>
    private static RecordRef? ResolveHeadTexture(
        RecordRef? candidate, CatalogDb? catalog)
    {
        if (candidate is null || catalog is null) return candidate;
        if (catalog.GetRecord(candidate.FormKey)?.Type == IndexedRecordType.TextureSet)
            return candidate;

        var separator = candidate.FormKey.IndexOf(':');
        if (separator > 0
            && uint.TryParse(candidate.FormKey[..separator], System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var localId))
        {
            var light = new RecordRef($"{localId & 0xFFF:X6}{candidate.FormKey[separator..]}");
            if (catalog.GetRecord(light.FormKey)?.Type == IndexedRecordType.TextureSet)
                return light;
        }
        return null;
    }

    /// <summary>
    /// Resolves the appearance's face texture set (complexion) against the catalogue. The preset's
    /// own headTexture is checked first; when RaceMenu omitted it (some 0.5 saves do), the preset's
    /// faceTextures paths are matched to an installed TextureSet instead of falling back to the
    /// race default. Reports when a named complexion is missing or when a path match was used.
    /// </summary>
    internal static AppearanceSpec ResolveComplexion(
        AppearanceSpec appearance, CatalogDb? catalog, ValidationReport report)
    {
        if (catalog is null) return appearance;
        var headTexture = ResolveHeadTexture(appearance.HeadTextureSet, catalog);
        if (headTexture is null && appearance.FaceTextures.Count > 0)
            headTexture = ResolveHeadTextureFromPaths(appearance.FaceTextures, catalog, report);
        if (headTexture is null && appearance.HeadTextureSet is { } named)
            report.Add(ValidationSeverity.Warning, "FACE_HEAD_TEXTURE_UNRESOLVED",
                $"The preset's face texture set ({named.FormKey}) is not in the active load order. "
                + "She will use her race's default complexion, which can show as a seam at the neck.");
        return appearance with { HeadTextureSet = headTexture };
    }

    /// <summary>
    /// Matches a preset's faceTextures paths to an installed TextureSet record. Used when the
    /// preset omitted actor.headTexture (RaceMenu 0.5 saves can) so her complexion is still the
    /// one she was built with instead of the race default.
    /// </summary>
    private static RecordRef? ResolveHeadTextureFromPaths(
        IReadOnlyList<FaceTextureRef> faceTextures, CatalogDb catalog, ValidationReport report)
    {
        var match = catalog.FindTextureSetByFaceTextures(faceTextures);
        if (match is null) return null;
        report.Add(ValidationSeverity.Info, "FACE_HEAD_TEXTURE_FROM_PATHS",
            $"The preset did not record a complexion field, so it was matched by its face texture paths: "
            + $"{match.FormKey} ({match.EditorId ?? "no EditorID"}). Her face texture set is pinned to it.");
        return new RecordRef(match.FormKey);
    }

    private CharGenExport? FindCharGenExport(string name, EnvironmentSnapshot env) =>
        new CharGenDiscovery(log).Discover(env)
            .FirstOrDefault(export =>
                string.Equals(export.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(export.Name, name + "_head", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Runs the appearance-asset stage and records what it did, including the author's
    /// redistribution declaration when they built their own hub.
    /// </summary>
    private HubAssetPackager.Result? ApplyHubAssets(
        FollowerProfile profile, FaceGenOutcome? faceGen, EnvironmentSnapshot env,
        string staging, ValidationReport report, CatalogDb? catalog)
    {
        if (faceGen?.Result.FaceGeomPath is not { } geomRel) return null;
        if (profile.Hub == HubMode.ReferenceInstalled) return null;

        var raceEditorId = catalog?.GetRecord(profile.Race.FormKey)?.EditorId;
        var result = new HubAssetPackager(log).Apply(
            profile.Hub,
            faceGeomPath: Path.Combine(staging, geomRel),
            stagingRoot: staging,
            raceEditorId: raceEditorId,
            ownHubPrefix: profile.OwnHubPrefix,
            redistributionPermission: profile.RedistributionPermission,
            env, catalog, report);

        if (profile.Hub == HubMode.FreeHubs && result.Retargeted > 0)
            report.Add(ValidationSeverity.Info, "HUB_FREE_USED",
                $"{result.Retargeted} skin map(s) now come from {string.Join(", ", result.HubsUsed)} " +
                "(a free modder's resource) instead of your own skin mod.");

        if (profile.Hub == HubMode.OwnHub)
        {
            Directory.CreateDirectory(Path.Combine(staging, PackageLayout.ReportFolder(profile.PluginName)));
            File.WriteAllText(Path.Combine(staging, PackageLayout.ReportFolder(profile.PluginName), "PERMISSIONS.md"),
                HubAssetPackager.BuildPermissionsDocument(
                    profile.Name, profile.OwnHubPrefix, profile.RedistributionPermission, result.Assets));
            if (result.Copied > 0)
                report.Add(ValidationSeverity.Info, "HUB_OWN_BUILT",
                    $"Copied {result.Copied} file(s) into your '{profile.OwnHubPrefix}' hub. " +
                    "Check PERMISSIONS.md before sharing — permission is yours to verify.");
        }
        return result;
    }

    /// <summary>
    /// Spells out which mods a downloader will need. Choices like a custom race or a modded
    /// outfit quietly become hard requirements, and that should never be a surprise.
    /// </summary>
    private static void ReportSharingRequirements(
        IReadOnlyList<string> masters, ValidationReport report, CatalogDb? catalog)
    {
        var extra = masters
            .Where(m => !PluginLists.ImplicitBaseMasters.Contains(m, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (extra.Count == 0)
        {
            report.Add(ValidationSeverity.Info, "SHARING_VANILLA_ONLY",
                "She needs nothing but the base game — safe to share with anyone.");
            return;
        }
        foreach (var plugin in extra)
        {
            var mod = catalog?.GetPluginSourceMod(plugin);
            report.Add(ValidationSeverity.Info, "SHARING_REQUIRES",
                $"Anyone who installs her also needs: {plugin}{(mod is null ? "" : $"  (from \"{mod}\")")}");
        }
    }

    /// <summary>Warns when the chosen voice type is not known to carry follower dialogue.</summary>
    private static void ValidateVoiceCapability(FollowerProfile profile, ValidationReport report, CatalogDb? catalog)
    {
        if (catalog is null) return;
        var voice = catalog.GetRecord(profile.VoiceType.FormKey);
        if (voice?.DetailJson is null) return;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(voice.DetailJson);
            if (!doc.RootElement.TryGetProperty("Capability", out var cap)) return;
            var capability = cap.GetString();
            if (capability is "NonFollowerCapable")
                report.Add(ValidationSeverity.Warning, "VOICE_NOT_FOLLOWER",
                    $"Voice '{voice.EditorId}' has no vanilla follower dialogue — recruit/trade/wait will be " +
                    "silent unless you add dialogue (e.g. a follower framework or Mantella).");
            else if (capability is "Unknown")
                report.Add(ValidationSeverity.Warning, "VOICE_UNKNOWN",
                    $"Voice '{voice.EditorId}' follower coverage is unverified; test recruit/trade/wait in-game.");
        }
        catch (System.Text.Json.JsonException) { /* detail malformed — skip */ }
    }

    /// <summary>
    /// Copies the compiled evolution script next to the plugin, and says plainly that this is
    /// the experimental path.
    ///
    /// The plugin references the script by name, so a missing .pex means the follower loads and
    /// plays but never evolves — silent, and exactly the kind of thing to fail the build over
    /// rather than ship.
    /// </summary>
    private void WriteEvolutionScript(FollowerProfile profile, FollowerCompiler.CompileResult compiled,
        string staging, ValidationReport report)
    {
        if (compiled.Evolution is null) return;

        if (!CopyBundledScript(EvolutionCompiler.ScriptName, staging, report, "EVOLUTION_SCRIPT_MISSING",
                "The evolution script is not bundled with this build, so she would never evolve."))
            return;

        report.Add(ValidationSeverity.Warning, "EVOLUTION_EXPERIMENTAL",
            $"She carries the EXPERIMENTAL evolution script ({profile.Evolution.Phases} phases, " +
            $"{profile.Evolution.CombatsPerPhase} fights each). This is the only script Follower " +
            "Forge writes, and scripts persist in save files — test her on a save you can throw " +
            "away before committing to a playthrough.");

        log.Information("Wrote Scripts/{Script}.pex", EvolutionCompiler.ScriptName);
    }

    /// <summary>
    /// Copies the transformation script when she has something to turn into.
    ///
    /// A werewolf needs nothing installed beyond Skyrim — only WerewolfBeastRace. The vanilla
    /// beast-form visual spell is not used; it re-applies the wolf race after combat. A custom
    /// transformation points at the user's own records, so those mods become requirements.
    /// </summary>
    private void WriteTransformScript(FollowerProfile profile, FollowerCompiler.CompileResult compiled,
        string staging, ValidationReport report)
    {
        if (compiled.Transformation is not { } transformation) return;

        if (!CopyBundledScript(TransformCompiler.ScriptName, staging, report, "TRANSFORM_SCRIPT_MISSING",
                "The transformation script is not bundled with this build, so she would never change form."))
            return;

        var what = transformation.Kind == TransformKind.Werewolf
            ? "a werewolf, using the game's own beast race"
            : "her chosen form";
        report.Add(ValidationSeverity.Warning, "TRANSFORM_EXPERIMENTAL",
            $"She turns into {what} when a fight starts"
            + (profile.Transformation.RevertOutOfCombat ? " and back afterwards" : " and stays that way")
            + ". This is EXPERIMENTAL and adds a script; scripts persist in save files. Note that "
            + "a beast form cannot wear or wield her equipment — that is Skyrim's behaviour, and "
            + "reverting restores it.");

        log.Information("Wrote Scripts/{Script}.pex", TransformCompiler.ScriptName);
    }

    /// <summary>
    /// Extracts one bundled script (and its source, so the shipped code is auditable) into the
    /// package. Returns false when the script is missing from this build, which is an error
    /// rather than a silent no-op: the plugin references it by name and would do nothing.
    /// </summary>
    private static bool CopyBundledScript(string scriptName, string staging, ValidationReport report,
        string missingCode, string missingMessage)
    {
        var assembly = typeof(FollowerBuilder).Assembly;
        var names = assembly.GetManifestResourceNames();
        var compiled = names.FirstOrDefault(n => n.EndsWith(scriptName + ".pex", StringComparison.OrdinalIgnoreCase));
        if (compiled is null)
        {
            report.Add(ValidationSeverity.Error, missingCode, missingMessage);
            return false;
        }

        var target = Path.Combine(staging, "Scripts", scriptName + ".pex");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using (var input = assembly.GetManifestResourceStream(compiled)!)
        using (var output = File.Create(target))
            input.CopyTo(output);

        if (names.FirstOrDefault(n => n.EndsWith(scriptName + ".psc", StringComparison.OrdinalIgnoreCase))
            is { } source)
        {
            var sourceTarget = Path.Combine(staging, "Scripts", "Source", scriptName + ".psc");
            Directory.CreateDirectory(Path.GetDirectoryName(sourceTarget)!);
            using var input = assembly.GetManifestResourceStream(source)!;
            using var output = File.Create(sourceTarget);
            input.CopyTo(output);
        }
        return true;
    }

    /// <summary>
    /// Turns the profile's alternate location ids into real spawn points.
    ///
    /// An id that is not in the library is reported rather than skipped: silently dropping one
    /// would give her fewer possible starts than the user asked for, with nothing to show why.
    /// </summary>
    private List<(SpawnLocation Location, ICellGetter? CellSource)> ResolveAlternateSpawns(
        FollowerProfile profile, CellSourceResolver cellSources, ValidationReport report)
    {
        var resolved = new List<(SpawnLocation, ICellGetter?)>();
        // Enemy-to-Ally spots are where her HOSTILE form waits, so they feed the same machinery.
        var ids = profile.EnemyToAlly.IsUsable
            ? profile.EnemyToAlly.LocationIds
            : profile.Placement.AlternateLocationIds;
        if (ids.Count == 0) return resolved;

        var library = LocationLibraryBuilder.Load();
        if (library is null)
        {
            report.Add(ValidationSeverity.Error, "SPAWN_NO_LIBRARY",
                "Alternate spawn points were chosen but no location library exists. "
                + "Run 'FollowerForge.Cli.exe locations --scan'.");
            return resolved;
        }

        foreach (var id in ids.Take(RandomSpawnCompiler.MaxSpots))
        {
            var match = library.Locations.FirstOrDefault(l => l.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                report.Add(ValidationSeverity.Error, "SPAWN_UNKNOWN_LOCATION",
                    $"Alternate spawn point '{id}' is not in the location library.");
                continue;
            }
            if (!match.Placeable)
            {
                report.Add(ValidationSeverity.Error, "SPAWN_NOT_PLACEABLE",
                    $"'{match.Display}' cannot hold a marker (exterior grid cell), so it cannot "
                    + "be an alternate spawn point.");
                continue;
            }
            resolved.Add((match, cellSources.Resolve(FormKey.Factory(match.PlacementCellFormKey))));
        }

        if (ids.Count > RandomSpawnCompiler.MaxSpots)
            report.Add(ValidationSeverity.Warning, "SPAWN_TOO_MANY",
                $"Only the first {RandomSpawnCompiler.MaxSpots} alternate spawn points are used.");
        return resolved;
    }

    /// <summary>Ships the random-spawn script when she has more than one possible start.</summary>
    private void WriteRandomSpawnScript(FollowerCompiler.CompileResult compiled, string staging,
        ValidationReport report)
    {
        if (compiled.RandomSpawn is not { } spawn) return;

        if (!CopyBundledScript(RandomSpawnCompiler.ScriptName, staging, report, "SPAWN_SCRIPT_MISSING",
                "The random-spawn script is not bundled with this build, so she would always "
                + "start in the same place."))
            return;

        report.Add(ValidationSeverity.Info, "SPAWN_RANDOM",
            $"She starts at one of {spawn.Markers.Count} place(s) chosen at random. This uses our "
            + "own script, so it does not conflict with the Enemy-to-Ally mods, which all ship "
            + "the same shared one.");
        log.Information("Wrote Scripts/{Script}.pex", RandomSpawnCompiler.ScriptName);
    }

    /// <summary>
    /// Ships the summon script and explains the loop the player is signing up for.
    ///
    /// The chain has one failure mode worth stating plainly: if she is set up as an enemy but has
    /// nowhere to be found, she can never be beaten and therefore never recruited. The spec
    /// refuses to emit anything in that case, and this reports it.
    /// </summary>
    private void WriteSummonScript(FollowerProfile profile, FollowerCompiler.CompileResult compiled,
        string staging, ValidationReport report)
    {
        if (profile.EnemyToAlly.Enabled && compiled.EnemyToAlly is null)
        {
            report.Add(ValidationSeverity.Error, "E2A_NO_LOCATIONS",
                "She is set up as an enemy to defeat, but no places were chosen for her hostile "
                + "form to appear. She could never be found, beaten, or recruited.");
            return;
        }
        if (compiled.EnemyToAlly is null) return;

        if (!CopyBundledScript(EnemyToAllyCompiler.ScriptName, staging, report, "E2A_SCRIPT_MISSING",
                "The summon script is not bundled with this build, so she could be beaten but "
                + "never summoned."))
            return;

        report.Add(ValidationSeverity.Info, "E2A_ENABLED",
            "Enemy to ally: her hostile form waits at one of the chosen places. Beat her, take "
            + "the spell tome she is carrying, read it, and the spell summons her to you as a "
            + "follower. She does not exist in the world until then.");
        log.Information("Wrote Scripts/{Script}.pex", EnemyToAllyCompiler.ScriptName);
    }

    /// <summary>
    /// Ships the commentary/affinity script when she has commentary lines or affinity on.
    /// Without either, nothing is written and she carries no script for it.
    /// </summary>
    private void WriteCommentaryScript(FollowerProfile profile, FollowerCompiler.CompileResult compiled,
        string staging, ValidationReport report)
    {
        if (compiled.Character?.CommentaryQuest is null) return;

        if (!CopyBundledScript(CharacterCompiler.ScriptName, staging, report, "COMMENTARY_SCRIPT_MISSING",
                "The commentary script is not bundled with this build, so she would never remark on "
                + "anything and her affinity would never change."))
            return;

        var parts = new List<string>();
        if (profile.Commentary.HasContent)
            parts.Add($"remarks on {profile.Commentary.Lines.Select(l => l.Event).Distinct().Count()} kind(s) of event");
        if (profile.Affinity.Enabled)
            parts.Add($"an affinity from {profile.Affinity.EffectiveStart} to {profile.Affinity.EffectiveMax}");
        report.Add(ValidationSeverity.Warning, "COMMENTARY_EXPERIMENTAL",
            $"She carries the EXPERIMENTAL commentary script ({string.Join(" and ", parts)}). Scripts "
            + "persist in save files; test her on a save you can throw away first.");
        log.Information("Wrote Scripts/{Script}.pex", CharacterCompiler.ScriptName);
    }

    /// <summary>
    /// Followers that carry a script can misbehave if a follower framework also manages them.
    /// Worth saying once, at the end, rather than repeating on every script feature.
    /// </summary>
    private const string FrameworkNote =
        "Scripted followers can behave oddly if you also import them into a follower framework "
        + "(NFF, EFF and similar). Ordinary followers are fine; this only applies to the "
        + "experimental options above. If something misbehaves, try not importing her.";

    /// <summary>
    /// Says whether she can actually be married, and what that costs the downloader.
    ///
    /// Vanilla only lets eight voice types marry (the VoicesMarriageNeutral list). Relationship
    /// Dialogue Overhaul ships its own marriage dialogue for roughly 28 more, so on a modded
    /// setup far more followers can marry than vanilla allows — but anyone installing her then
    /// needs RDO too. Reporting from the vanilla list alone would call perfectly good voices
    /// unmarriageable.
    /// </summary>
    private static void ReportMarriage(FollowerProfile profile, string? voiceTypeEditorId,
        ValidationReport report)
    {
        if (!profile.Marriageable) return;

        var library = VoiceCoverageScanner.Load();
        if (library is null)
        {
            report.Add(ValidationSeverity.Warning, "MARRIAGE_UNKNOWN",
                "Cannot tell whether this voice can marry — run 'FollowerForge.Cli.exe voice-coverage --scan' once "
                + "and rebuild. Only eight voice types can marry in vanilla.");
            return;
        }

        var support = library.Marriage.FirstOrDefault(m =>
            m.VoiceFormKey.Equals(profile.VoiceType.FormKey, StringComparison.OrdinalIgnoreCase));
        var name = voiceTypeEditorId ?? profile.VoiceType.FormKey;

        if (support is null)
        {
            report.Add(ValidationSeverity.Warning, "MARRIAGE_VOICE_UNSUPPORTED",
                $"'{name}' has no marriage dialogue in your load order, so the wedding option will "
                + "never appear however high her relationship is. Pick a voice that supports it, "
                + "or leave her unmarried.");
            return;
        }

        if (support.Vanilla)
        {
            report.Add(ValidationSeverity.Info, "MARRIAGE_VANILLA",
                $"'{name}' can marry with no extra mods — it is one of the eight voices in the "
                + "base game's own marriage list.");
            return;
        }

        // Base-game files are not a "requirement" anyone needs telling about.
        var others = support.Plugins
            .Where(p => !PluginLists.ImplicitBaseMasters.Contains(p, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (others.Count == 0) return;

        report.Add(ValidationSeverity.Warning, "MARRIAGE_NEEDS_MOD",
            $"'{name}' can only marry because of {string.Join(", ", others)}. Anyone who installs "
            + "her needs that too, or the wedding option will not appear for them.");
    }

    /// <summary>
    /// Says what a creature race costs her, and refuses the one combination that cannot work.
    ///
    /// A creature race has no head data, so no face can ever be built for it — asking for a
    /// RaceMenu export on a dragon is not a warning, it is impossible. The rest (equipment,
    /// dialogue) degrades rather than fails, so it is reported and left to the user.
    ///
    /// Measured on the reference mods: HSF Baby Dragon's BabyDragonRaceFire has no head data at
    /// all, while Steadfast Machine's Maiden — despite being a dwarven mech — DOES, which is why
    /// she is a normal custom race here and builds a face like anyone else.
    /// </summary>
    private static void ReportCreatureRace(FollowerProfile profile, CatalogDb? catalog,
        ValidationReport report)
    {
        if (catalog is null) return;
        var record = catalog.GetRecord(profile.Race.FormKey);
        if (record is null) return;

        var option = RaceSuitability.Classify(record);
        if (option.Class != RaceClass.Creature) return;

        if (profile.Appearance.CharGenExportName is { Length: > 0 } face)
        {
            report.Add(ValidationSeverity.Error, "CREATURE_RACE_HAS_NO_FACE",
                $"'{option.Name}' is a creature race with no head data, so the face '{face}' "
                + "cannot be built for her. Clear the face, or pick a race that has one.");
            return;
        }

        report.Add(ValidationSeverity.Warning, "CREATURE_RACE",
            $"'{option.Name}' is a creature race. She will use its own model and animations, but "
            + "she has no face to customise, equipment will usually not show, and dialogue "
            + "depends entirely on what that race's mod provides.");
    }

    /// <summary>
    /// Finds the vampire form of her race.
    ///
    /// Vampire races follow an EditorID convention (&lt;race&gt;Vampire) that all eleven vanilla
    /// playable races and the custom-race mods that support vampirism both use. A race with no
    /// vampire form is an ERROR, not a shrug: the alternative is handing someone a follower they
    /// asked to be a vampire who simply is not one, with nothing to explain why.
    /// </summary>
    private static FormKey? ResolveVampireRace(FollowerProfile profile, CatalogDb? catalog,
        ValidationReport report)
    {
        if (!profile.IsVampire) return null;
        if (catalog is null) return null;

        var race = catalog.GetRecord(profile.Race.FormKey);
        if (race?.EditorId is not { Length: > 0 } raceEditorId)
        {
            report.Add(ValidationSeverity.Error, "VAMPIRE_RACE_UNREADABLE",
                $"Could not read race {profile.Race.FormKey}, so her vampire form cannot be found.");
            return null;
        }

        // Already a vampire race: nothing to swap, and the keywords still get added.
        if (VampireRaces.IsVampireRace(raceEditorId)) return FormKey.Factory(race.FormKey);

        var wanted = VampireRaces.VariantEditorId(raceEditorId);
        var match = catalog.SearchRecords(IndexedRecordType.Race, wanted, 200)
            .FirstOrDefault(r => string.Equals(r.EditorId, wanted, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            report.Add(ValidationSeverity.Error, "VAMPIRE_RACE_MISSING",
                $"'{raceEditorId}' has no vampire form ('{wanted}' is not installed), so she "
                + "cannot be made a vampire. Pick a vanilla race, or a custom race whose mod "
                + "ships a vampire variant.");
            return null;
        }
        return FormKey.Factory(match.FormKey);
    }

    /// <summary>
    /// Reports the dialogue this follower inherits for free from her voice type.
    ///
    /// Mods like Relationship Dialogue Overhaul need nothing in the generated plugin — they key
    /// their lines to a voice type, so she is covered the moment she uses one. What is worth
    /// saying is how much she gains and from where, and (when she gains nothing) that a different
    /// voice would give her more.
    /// </summary>
    private static void ReportVoiceCoverage(FollowerProfile profile, ValidationReport report)
    {
        var library = VoiceCoverageScanner.Load();
        if (library is null) return;   // never scanned; silence beats a misleading "0 lines"

        var match = library.Voices.FirstOrDefault(v =>
            v.VoiceFormKey.Equals(profile.VoiceType.FormKey, StringComparison.OrdinalIgnoreCase));
        if (match is null || match.TotalLines == 0)
        {
            report.Add(ValidationSeverity.Warning, "VOICE_NO_EXTRA_DIALOGUE",
                "No installed mod adds dialogue for this voice type, so she only says what the " +
                "base game gives her. A vanilla follower voice would inherit far more.");
            return;
        }

        var top = match.Contributions.Take(4).Select(c => $"{c.Plugin} (+{c.Lines})");
        report.Add(ValidationSeverity.Info, "VOICE_EXTRA_DIALOGUE",
            $"She inherits ~{match.TotalLines:N0} extra line(s) from {match.Contributions.Count} " +
            $"installed mod(s) via her voice type: {string.Join(", ", top)}" +
            (match.Contributions.Count > 4 ? ", …" : "") +
            ". Anyone who installs her needs those mods to hear them.");
    }

    /// <summary>
    /// Emits everything the custom dialogue needs beyond the records themselves: the SEQ file
    /// that starts the quest in an existing save, and one .fuz of lipsynced audio per line.
    ///
    /// Failures here are errors rather than warnings on purpose. A follower whose dialogue quietly
    /// does not start, or whose lines are silent, looks identical to a working one until the user
    /// is standing in front of her in-game.
    /// </summary>
    private void BuildDialogueAssets(FollowerProfile profile, FollowerCompiler.CompileResult compiled,
        string staging, IReadOnlyList<string> masters, string? voiceTypeEditorId, ValidationReport report)
    {
        var commentaryQuest = compiled.Character?.CommentaryQuest;
        if (compiled.Dialogue is not { } dialogue)
        {
            // Affinity without any line still needs its quest started in existing saves.
            if (commentaryQuest is { } onlyQuest && !report.HasErrors)
                SeqWriter.Write(staging, profile.PluginName, [onlyQuest], (byte)masters.Count);
            return;
        }
        // Synthesis is the slow part of a build; there is no point spending it on a package that
        // has already failed validation and will not be published.
        if (report.HasErrors)
        {
            log.Warning("Skipping dialogue audio — the build has already failed validation");
            return;
        }

        // The plugin's own records live at the index just past its masters; SeqWriter needs that
        // to write full FormIDs. Anything else and the quest silently never starts. The
        // commentary quest is start-game-enabled too, so it belongs in the same file.
        FormKey[] seqQuests = commentaryQuest is { } cq ? [dialogue.Quest, cq] : [dialogue.Quest];
        var seqRel = SeqWriter.Write(staging, profile.PluginName, seqQuests, (byte)masters.Count);
        log.Information("Wrote {Seq} for dialogue quest {Quest}", seqRel, dialogue.QuestEditorId);

        if (!profile.Dialogue.Synthesize)
        {
            report.Add(ValidationSeverity.Warning, "DIALOGUE_SILENT",
                $"{dialogue.Lines.Count} custom line(s) will show as subtitles only — voice " +
                "synthesis is turned off, so she will mouth them silently.");
            return;
        }

        var catalog = new VoiceModelCatalog();
        using var synth = new VoiceSynthesizer(catalog, log);
        if (!synth.Available)
        {
            report.Add(ValidationSeverity.Error, "DIALOGUE_NO_XVASYNTH",
                "Voiced dialogue was requested but xVASynth (with its lip_fuz plugin) was not " +
                $"found at {catalog.Root}. Install it, or turn voice synthesis off to ship the " +
                "lines as silent subtitles deliberately.");
            return;
        }

        var spoken = 0;
        foreach (var line in dialogue.Lines)
        {
            var target = Path.Combine(staging, line.VoiceRelativePath);
            var result = synth.SpeakAsync(voiceTypeEditorId ?? string.Empty, line.Text, target)
                .GetAwaiter().GetResult();
            if (result.Success) { spoken++; continue; }

            report.Add(ValidationSeverity.Error, "DIALOGUE_SYNTH_FAILED",
                $"Could not voice \"{Shorten(line.Text)}\": {result.Error}");
        }

        if (spoken > 0)
            log.Information("Voiced {Count}/{Total} lines", spoken, dialogue.Lines.Count);
    }

    private static string Shorten(string text) =>
        text.Length <= 48 ? text : text[..45] + "…";

    /// <summary>FaceGen result plus the appearance mods the face requires (from the jslot).</summary>
    internal sealed record FaceGenOutcome(FaceGenResult Result, IReadOnlyList<string> RequiredPlugins);

    /// <summary>Resolves and runs the FaceGen dirty-swap when the profile names a CharGen export.</summary>
    private FaceGenOutcome? RunFaceGen(
        FollowerProfile profile, FollowerCompiler.CompileResult compiled, EnvironmentSnapshot env,
        string staging, ValidationReport report, CatalogDb? catalog, RecordResolver records)
    {
        var app = profile.Appearance;
        var (nifPath, ddsPath, requiredPlugins) = ResolveCharGen(app, env, catalog);
        if (nifPath is null)
        {
            if (!string.IsNullOrWhiteSpace(app.CharGenNifPath))
                report.Add(ValidationSeverity.Error, "FACE_NIF_MISSING",
                    $"The selected head mesh is missing: {app.CharGenNifPath}. Restore it or clear the face selection.");
            else if (string.IsNullOrWhiteSpace(app.CharGenExportName)
                     && !(catalog?.GetRecord(profile.Race.FormKey) is { } race
                          && RaceSuitability.Classify(race).Class == RaceClass.Creature))
                // With no FaceGen head the engine assembles her head at runtime from the record,
                // which is the known source of low-detail, blocky, dark-faced NPCs.
                report.Add(ValidationSeverity.Warning, "FACEGEN_NONE",
                    "She has no exported head, so the game builds her face on the fly when she loads. "
                    + "That usually looks wrong in game: a darker or mismatched face colour at the neck, "
                    + "and blocky or untextured hair. Two fixes: export a head for her with RaceMenu "
                    + "(the face export in RaceMenu's menu) and pick it here, or open her plugin in the "
                    + "Creation Kit, select her actor and press Ctrl+F4 to generate her head files.");
            return null;
        }

        var headParts = SourceMeshResolver.DescribeHeadParts(app, key => records.ResolveHeadPart(key,
            catalog is null ? null : k => catalog.GetRecord(k)?.WinningPlugin));
        using var meshes = new SourceMeshResolver(env, catalog, log);

        FaceGen.FaceGenSwapper.TextureResolver resolver =
            rel => ResolveFaceTexture(rel, env, catalog);

        var req = new FaceGen.FaceGenSwapper.Request(
            SourceNifPath: nifPath,
            SourceDdsPath: ddsPath,
            PluginName: profile.PluginName,
            NpcFormId: compiled.NpcFormKey.ID,
            DataRoot: staging,
            ActorEditorId: compiled.NpcEditorId,
            NpcFormKey: compiled.NpcFormKey.ToString(),
            ReportFolder: PackageLayout.ReportFolder(profile.PluginName),
            HeadParts: headParts,
            HairColorArgb: app.HairColorArgb);

        var result = new FaceGen.FaceGenSwapper(log).Swap(req, resolver, meshes.Resolve);
        report.AddRange(result.Findings);
        // One line every surface can agree on: the console, the HTML report and the manifest all
        // read this status instead of inferring "done" from a copied file.
        report.Add(ValidationSeverity.Info, "FACEGEN_STATUS",
            $"FaceGen: {FaceGenResult.Describe(result.Status)}."
            + (result.CkHandoffPath is { } handoff ? $" Handoff report: {handoff}" : ""));
        return new FaceGenOutcome(result, requiredPlugins);
    }

    /// <summary>
    /// Gives a second NPC in the same plugin the first one's FaceGen files. The game looks a face
    /// up by the NPC's own FormID, so the hostile form of an Enemy-to-Ally follower needs files
    /// under her own id or she shows the engine's fallback head while her ally form looks right.
    /// Returns how many files were copied; nothing is copied when no face was built.
    /// </summary>
    internal static int MirrorFaceGen(string dataRoot, string pluginName, uint fromFormId, uint toFormId)
    {
        if (fromFormId == toFormId) return 0;

        var copied = 0;
        foreach (var (folder, extension) in new[]
                 {
                     (Path.Combine("meshes", "actors", "character", "facegendata", "facegeom"), ".nif"),
                     (Path.Combine("textures", "actors", "character", "facegendata", "facetint"), ".dds"),
                 })
        {
            var directory = Path.Combine(dataRoot, folder, pluginName);
            var source = Path.Combine(directory, fromFormId.ToString("X8") + extension);
            if (!File.Exists(source)) continue;
            File.Copy(source, Path.Combine(directory, toFormId.ToString("X8") + extension), overwrite: true);
            copied++;
        }
        return copied;
    }

    /// <summary>
    /// Resolves a NIF texture against the catalogue first, then MO2 mods / deployed Data.
    /// The fallback matters for valid Vortex hardlinks absent from a stale/incomplete manifest,
    /// and for MO2 loose files that never appear in Steam Data.
    /// It is read-only and rejects paths that escape Data under Vortex.
    /// </summary>
    public static (bool Resolved, string? Container) ResolveFaceTexture(
        string relPath, EnvironmentSnapshot env, CatalogDb? catalog)
    {
        if (catalog?.AssetExists(relPath) == true)
            return (true, "load order catalogue");

        var normalized = relPath.Replace('/', '\\').TrimStart('\\');
        if (normalized.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[5..];

        if (env.Manager == ModManagerKind.Mo2)
        {
            var mo2Path = Mo2PathResolver.ResolveRelative(env, normalized);
            if (mo2Path is not null) return (true, "MO2 mod file");
        }

        var dataRoot = Path.GetFullPath(env.GameDataPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(dataRoot, normalized));
        if (!candidate.StartsWith(dataRoot, StringComparison.OrdinalIgnoreCase))
            return (false, null);
        return File.Exists(candidate)
            ? (true, "deployed Data file")
            : (false, null);
    }

    /// <summary>Back-compat overload for tests that only supply a single Data root.</summary>
    public static (bool Resolved, string? Container) ResolveFaceTexture(
        string relPath, string gameDataPath, CatalogDb? catalog) =>
        ResolveFaceTexture(relPath, new EnvironmentSnapshot
        {
            Manager = ModManagerKind.Vortex,
            ManagerLabel = "Vortex",
            GameRootPath = Path.GetDirectoryName(gameDataPath) ?? gameDataPath,
            GameDataPath = gameDataPath,
            PluginDataPath = gameDataPath,
            InstancePath = gameDataPath,
            StagingPath = gameDataPath,
            ProfilesPath = gameDataPath,
            RuntimePluginsTxtPath = gameDataPath,
        }, catalog);

    /// <summary>Finds the CharGen NIF/DDS (explicit paths win; else by export name) and its jslot plugins.</summary>
    private (string? Nif, string? Dds, IReadOnlyList<string> RequiredPlugins) ResolveCharGen(
        AppearanceSpec app, EnvironmentSnapshot env, CatalogDb? catalog)
    {
        if (app.CharGenNifPath is not null && File.Exists(app.CharGenNifPath))
            return (app.CharGenNifPath, app.CharGenTintPath, ReadJslotPlugins(app.JslotPath));

        if (app.CharGenExportName is null) return (null, null, []);

        var export = FindCharGenExport(app.CharGenExportName, env);
        if (export is null)
        {
            log.Warning("CharGen export '{Name}' not found; building without FaceGen.", app.CharGenExportName);
            return (null, null, []);
        }
        return (export.NifPath, export.TintDdsPath, export.RequiredPlugins);
    }

    private IReadOnlyList<string> ReadJslotPlugins(string? jslotPath) =>
        jslotPath is not null && File.Exists(jslotPath)
            ? new CharGenDiscovery(log).ReadJslotPlugins(jslotPath)
            : [];

    internal static FollowerManifest BuildManifest(
        FollowerProfile profile, FollowerCompiler.CompileResult c, IReadOnlyList<string> masters,
        FaceGenResult? faceGen, DateTimeOffset buildTimeUtc) => new()
    {
        Name = profile.Name,
        PluginName = profile.PluginName,
        NpcFormKey = c.NpcFormKey.ToString(),
        NpcEditorId = c.NpcEditorId,
        PlacedFormKey = c.PlacedFormKey.ToString(),
        Strategy = profile.Strategy,
        Masters = masters,
        RaceFormKey = profile.Race.FormKey,
        VoiceFormKey = profile.VoiceType.FormKey,
        CombatStyleFormKey = profile.CombatStyle?.Style.FormKey,
        // The plugin is the source of truth: a clone that fallback-referenced an existing style did
        // not clone, whatever the profile asked for.
        CombatStyleCloned = c.CombatStyleCloned,
        HasFaceGen = faceGen?.Status is FaceGenStatus.Complete or FaceGenStatus.Partial,
        FaceGenStatus = faceGen is { } fg ? FaceGenResult.Describe(fg.Status) : "not attempted",
        GeneratedAtUtc = buildTimeUtc.UtcDateTime.ToString("O"),
        GeneratorVersion = AppVersion.Current,
    };

    internal static SourceAssetsManifest BuildSourceAssets(FollowerProfile profile, FaceGenOutcome? faceGen,
        HubAssetPackager.Result? hub)
    {
        var assets = new List<SourceAssetEntry>();
        // Pack-local/hub modes copy no shared assets; only the generated FaceGen files are shipped.
        // A partial conversion still put files in the package, so they are listed — labelled as
        // incomplete, because source-assets.json is what a user reads to see what she carries.
        if (faceGen is { Result: { Status: FaceGenStatus.Complete or FaceGenStatus.Partial } r })
        {
            var suffix = r.Status == FaceGenStatus.Complete ? "" : " (incomplete: tint path left as exported)";
            if (r.FaceGeomPath is not null)
                assets.Add(new SourceAssetEntry(r.FaceGeomPath, "generated", null, true, "FaceGen NIF" + suffix));
            if (r.FaceTintPath is not null)
                assets.Add(new SourceAssetEntry(r.FaceTintPath, "generated", null, true, "FaceGen tint DDS" + suffix));
            foreach (var t in r.Textures.Where(t => !t.Resolved))
                assets.Add(new SourceAssetEntry(t.Path, "unresolved", null, false, "referenced texture (missing)"));
        }

        // Every texture her face uses, where it came from, and whether we repointed it.
        foreach (var a in hub?.Assets ?? [])
        {
            var role = a.RetargetedTo is null
                ? $"{a.Kind} (referenced from your mods)"
                : $"{a.Kind} -> {a.RetargetedTo}";
            assets.Add(new SourceAssetEntry(a.RelPath, a.Container ?? "unresolved", a.SourceMod,
                Copied: a.RetargetedTo is not null && a.RetargetedTo.StartsWith("textures\\", StringComparison.OrdinalIgnoreCase)
                        && profile.Hub == HubMode.OwnHub,
                role));
        }
        return new SourceAssetsManifest(profile.Strategy, profile.RedistributionPermission, assets);
    }

    private static DependencyReport BuildDependencyReport(
        FollowerProfile profile, IReadOnlyList<string> masters, FaceGenOutcome? faceGen, CatalogDb? catalog)
    {
        var entries = new List<DependencyEntry>();
        foreach (var m in masters)
        {
            var reason = m.Equals("Skyrim.esm", StringComparison.OrdinalIgnoreCase)
                ? "Base game (records, factions, placement worldspace)"
                : "Referenced record (race/voice/class/combat style/outfit/item)";
            // Provenance: which Vortex staging mod supplied this master.
            var sourceMod = catalog?.GetPluginSourceMod(m);
            entries.Add(new DependencyEntry(m, reason, sourceMod));
        }
        // Appearance mods the FaceGen head references (hair/eye/skin) are hard requirements to see the face.
        var recommended = faceGen?.RequiredPlugins.ToList() ?? [];

        var warnings = new List<string>();
        if (faceGen is { Result.Textures: { } texs })
            foreach (var missing in texs.Where(t => !t.Resolved))
                warnings.Add($"Face references a texture not in the load order: {missing.Path}");
        if (profile.Strategy == OutputStrategy.PortableStandalone && profile.RedistributionPermission is null)
            warnings.Add("Portable Standalone selected but no redistribution permission declared — asset copying is blocked.");
        return new DependencyReport(entries, recommended, warnings);
    }

    private static string BuildCredits(
        FollowerProfile profile, IReadOnlyList<string> masters, FaceGenOutcome? faceGen,
        DateTimeOffset buildTimeUtc)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"# Credits — {profile.Name}");
        sb.AppendLine();
        sb.AppendLine($"Generated by FollowerForge on {buildTimeUtc:yyyy-MM-dd}.");
        sb.AppendLine();
        sb.AppendLine("## Plugin masters");
        foreach (var m in masters) sb.AppendLine($"- {m}");
        if (faceGen is { RequiredPlugins.Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## Appearance requirements (from the RaceMenu preset)");
            sb.AppendLine("These mods supply the hair/eyes/skin the face uses and are REQUIRED to see it correctly:");
            foreach (var p in faceGen.RequiredPlugins) sb.AppendLine($"- {p}");
        }
        sb.AppendLine();
        sb.AppendLine("## Notes");
        sb.AppendLine("- This follower references records/assets from the mods listed above; those mods are required.");
        if (profile.Strategy != OutputStrategy.PortableStandalone)
            sb.AppendLine("- No third-party assets were copied. Appearance/body/voice mods used by the face remain hard requirements.");
        return sb.ToString();
    }

    private static string BuildReportHtml(
        FollowerProfile profile, FollowerManifest manifest, ValidationReport report)
    {
        var rows = string.Join("\n", report.Findings.Select(f =>
            $"<tr class=\"{f.Severity.ToString().ToLowerInvariant()}\"><td>{f.Severity}</td><td>{f.Code}</td><td>{System.Net.WebUtility.HtmlEncode(f.Message)}</td></tr>"));
        var masters = string.Join(", ", manifest.Masters);
        return $$"""
            <!doctype html><html><head><meta charset="utf-8"><title>FollowerForge — {{profile.Name}}</title>
            <style>
              body{font-family:Segoe UI,Arial,sans-serif;margin:2rem;color:#eee;background:#1e1e24}
              h1{color:#c8a24b} table{border-collapse:collapse;width:100%;margin-top:1rem}
              td,th{border:1px solid #444;padding:.4rem .6rem;text-align:left}
              .error{background:#5a1f1f}.warning{background:#5a4a1f}.info{background:#1f3a5a}
              .kv td:first-child{color:#c8a24b;width:16rem}
            </style></head><body>
            <h1>FollowerForge — {{profile.Name}}</h1>
            <table class="kv">
              <tr><td>Plugin</td><td>{{profile.PluginName}}</td></tr>
              <tr><td>NPC FormKey</td><td>{{manifest.NpcFormKey}} ({{manifest.NpcEditorId}})</td></tr>
              <tr><td>Placed ACHR</td><td>{{manifest.PlacedFormKey}}</td></tr>
              <tr><td>Strategy</td><td>{{manifest.Strategy}}</td></tr>
              <tr><td>Masters</td><td>{{masters}}</td></tr>
              <tr><td>FaceGen</td><td>{{FaceGenPlayerText.Summary(manifest.FaceGenStatus)}}</td></tr>
            </table>
            <h2>Validation</h2>
            <table><tr><th>Severity</th><th>Code</th><th>Message</th></tr>
            {{rows}}
            </table></body></html>
            """;
    }

    private static void WriteJson<T>(string path, T value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, Json));

    private static DateTimeOffset ResolveBuildTime(FollowerProfile profile) =>
        profile.BuildTimestampUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(profile.BuildTimestampUnix)
            : DateTimeOffset.UtcNow;

    /// <summary>
    /// File.Copy can preserve a 2019-era source FaceGen timestamp. Normalize every generated
    /// file and directory to this build's real (or explicitly pinned) time so Explorer and
    /// Vortex show the follower as newly built.
    /// </summary>
    private static void StampGeneratedTree(string root, DateTimeOffset buildTimeUtc)
    {
        var utc = buildTimeUtc.UtcDateTime;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, utc);
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(p => p.Length))
            Directory.SetLastWriteTimeUtc(dir, utc);
        Directory.SetLastWriteTimeUtc(root, utc);
    }

    /// <summary>Record types the engine accepts inside an NPC's container item list.</summary>
    private static readonly IndexedRecordType[] CarryableTypes =
    [
        IndexedRecordType.Armor, IndexedRecordType.Weapon, IndexedRecordType.Book,
        IndexedRecordType.MiscItem, IndexedRecordType.Ingestible, IndexedRecordType.Ingredient,
        IndexedRecordType.Ammo,
    ];

    /// <summary>
    /// Skyrim stores a non-localized plugin's strings in ONE single-byte codepage (Windows-1252
    /// for a Western install), so Cyrillic, Greek and CJK cannot survive: Mutagen writes '?' for
    /// each. Western accents (Ëlïna, Ökÿ) encode fine and are left alone. Writing a different
    /// codepage would only shift the breakage to everyone whose game is not that language, so the
    /// build says what will be lost instead of silently mangling her name.
    /// </summary>
    internal static void ReportUnencodableName(string name, ValidationReport report)
    {
        var lost = name.Where(c => c > 0xFF).Distinct().ToList();
        if (lost.Count == 0) return;

        report.Add(ValidationSeverity.Warning, "NAME_CHARACTERS_LOST",
            $"Her name contains {lost.Count} character(s) Skyrim cannot store in a plugin "
            + $"({string.Join(" ", lost)}) — the game will show '?' for each. Western European "
            + "accents (é ü ñ ö) are fine; Cyrillic, Greek and CJK are not, because a plugin holds "
            + "one single-byte codepage. Rename her using Latin characters to avoid this.");
    }

    /// <summary>
    /// A RaceMenu preset can carry a whole body shape in its "bodyMorphs" block — OBody and
    /// BodySlide write their sliders there. An NPC record has nowhere to put that: it stores head
    /// data, not a body. So the shape is lost on export, and until now nothing said so.
    /// The fix on the player's side is a BodySlide/OBody preset for her, not a plugin field.
    /// </summary>
    internal static void ReportPresetBodyShape(int shapedSliders, ValidationReport report)
    {
        if (shapedSliders <= 0) return;

        report.Add(ValidationSeverity.Warning, "PRESET_BODY_NOT_TRANSFERRED",
            $"The RaceMenu preset shapes {shapedSliders} body slider(s), and a plugin cannot "
            + "store a body — an NPC record holds head data only. Her face comes across exactly; "
            + "her body will be whatever the player has installed. To give her that exact shape, "
            + "save it as a BodySlide/OBody preset for her instead. RaceMenu overlays (tattoos, "
            + "warpaint and scars applied as overlay layers) do not transfer either.");
    }

    /// <summary>
    /// Both a legacy outfit and hand-picked armor is a supported combination, and the outfit
    /// wins: Skyrim decides what an NPC initially wears from DefaultOutfit, so the picked pieces
    /// stay in her pack rather than on her body. The two live on different pages and look like
    /// they combine, so say plainly which one the game will honour.
    /// </summary>
    internal static void ReportOutfitOverridesArmor(
        FollowerProfile profile, RecordRef outfit, CatalogDb? catalog, ValidationReport report)
    {
        if (profile.EquippedArmor.Count == 0) return;

        var record = catalog?.GetRecord(outfit.FormKey);
        var name = record is null
            ? outfit.FormKey
            : !string.IsNullOrWhiteSpace(record.DisplayName) ? record.DisplayName!
            : !string.IsNullOrWhiteSpace(record.EditorId) ? record.EditorId!
            : outfit.FormKey;

        report.Add(ValidationSeverity.Warning, "OUTFIT_OVERRIDES_ARMOR",
            $"She will start in '{name}', not the {profile.EquippedArmor.Count} armor piece(s) "
            + "you picked — an outfit decides what an NPC initially wears. Those pieces are "
            + "still in her inventory, so you can trade them to her in game. Clear the outfit if "
            + "you want her wearing your own selection instead.");
    }

    internal static void ValidateProfileReferences(
        FollowerProfile profile, CatalogDb? catalog, ValidationReport report)
    {
        if (catalog is null) return;

        Check(profile.Race, "race", [IndexedRecordType.Race]);
        Check(profile.VoiceType, "voice", [IndexedRecordType.VoiceType]);
        Check(profile.Class, "class", [IndexedRecordType.Class]);
        if (profile.CombatStyle is { } combat)
            Check(combat.Style, "combat style", [IndexedRecordType.CombatStyle]);
        if (profile.Outfit is { } outfit)
        {
            Check(outfit, "legacy outfit", [IndexedRecordType.Outfit]);
            ReportOutfitOverridesArmor(profile, outfit, catalog, report);
        }
        if (profile.SkinArmor is { } skin)
            Check(skin, "body/skin armor", [IndexedRecordType.Armor]);
        ReportPinnedBody(profile.SkinArmor, report);
        ReportUnencodableName(profile.Name, report);
        foreach (var armor in profile.EquippedArmor)
            Check(armor, "initially equipped armor/accessory", [IndexedRecordType.Armor]);
        // InventoryItems is everything she carries, not just what she fights in: the lore step
        // adds books, keepsakes, food and ingredients here too. Gating this on Armor/Weapon
        // failed every build that used the lore step.
        foreach (var item in profile.InventoryItems)
            Check(item, "equipment/inventory item", CarryableTypes);
        foreach (var ammo in profile.Ammo)
            Check(ammo, "arrows/bolts", [IndexedRecordType.Ammo]);
        foreach (var spell in profile.Spells)
            Check(spell, "spell", [IndexedRecordType.Spell]);
        foreach (var perk in profile.Perks)
            Check(perk, "perk", [IndexedRecordType.Perk]);

        var duplicates = profile.InventoryItems
            .GroupBy(i => i.FormKey, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicates.Count > 0)
            report.Add(ValidationSeverity.Error, "INVENTORY_DUPLICATE",
                $"Duplicate equipment/inventory FormKeys: {string.Join(", ", duplicates)}");

        void Check(RecordRef reference, string label, IndexedRecordType[] allowed)
        {
            var record = catalog.GetRecord(reference.FormKey);
            if (record is null)
            {
                report.Add(ValidationSeverity.Error, "REFERENCE_MISSING",
                    $"Selected {label} does not exist in the active Vortex catalogue: {reference.FormKey}");
                return;
            }
            if (!allowed.Contains(record.Type))
                report.Add(ValidationSeverity.Error, "REFERENCE_WRONG_TYPE",
                    $"Selected {label} {reference.FormKey} is {record.Type}, expected {string.Join("/", allowed)}.");
        }
    }

    private static void ValidateInstalledMasters(
        IReadOnlyList<string> masters, EnvironmentSnapshot env, CatalogDb? catalog,
        ValidationReport report)
    {
        if (catalog is null) return;
        foreach (var master in masters)
        {
            if (Mo2PathResolver.PluginIsInstalled(env, master)) continue;
            var where = env.Manager == ModManagerKind.Mo2
                ? "the active MO2 profile (mods/overwrite) or game Data"
                : "Skyrim Data";
            report.Add(ValidationSeverity.Error, "MASTER_FILE_MISSING",
                $"Generated plugin requires {master}, but it is not installed in {where}.");
        }
    }

    /// <summary>
    /// Ensures MO2's FollowerForge hardlink view contains every enabled load-order plugin, then
    /// returns the directory that open-by-filename APIs must use. Vortex: game Data.
    /// </summary>
    public static string EnsurePluginReadRoot(EnvironmentSnapshot env, ILogger log)
    {
        if (env.Manager == ModManagerKind.Mo2 && env.ActiveProfileId is not null)
        {
            try
            {
                var (entries, _) = new LoadOrderBuilder(log).BuildEntryList(env);
                new Mo2DataView(log).Ensure(env, entries);
            }
            catch (Exception ex)
            {
                log.Warning(ex,
                    "Could not materialise MO2 plugin view; master expansion may fail for mod-only masters.");
            }
        }
        return env.PluginReadRoot;
    }

    private static void ValidateMasterClosure(
        FollowerProfile profile, IReadOnlyList<string> writtenMasters, CatalogDb? catalog,
        ValidationReport report, bool combatStyleCloned = false)
    {
        if (catalog is null) return;

        var selected = new List<RecordRef>
        {
            profile.Race, profile.VoiceType, profile.Class,
        };
        // A cloned combat style is a COPY living in this plugin, so its origin is not a master
        // any more — that is the whole point of copying it. Requiring it here failed builds for
        // styles from mods like Nether's Follower Framework even though the written plugin was
        // correct. Only a style we merely reference keeps its source as a dependency.
        if (profile.CombatStyle is { } combat && !combatStyleCloned) selected.Add(combat.Style);
        if (profile.Outfit is { } outfit) selected.Add(outfit);
        if (profile.SkinArmor is { } skin) selected.Add(skin);
        selected.AddRange(profile.EquippedArmor);
        selected.AddRange(profile.InventoryItems);
        selected.AddRange(profile.Spells);
        selected.AddRange(profile.Perks);

        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in selected)
        {
            var record = catalog.GetRecord(reference.FormKey);
            if (record is null) continue;
            required.Add(record.SourcePlugin);
            // RequiredMasters describes the winning plugin. It is the authoritative origin
            // chain only when that winner is also the plugin that owns the FormKey.
            if (record.WinningPlugin.Equals(record.SourcePlugin, StringComparison.OrdinalIgnoreCase))
                required.UnionWith(record.RequiredMasters);
        }
        required.Remove(profile.PluginName);

        var missing = required
            .Where(m => !writtenMasters.Contains(m, StringComparer.OrdinalIgnoreCase))
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count > 0)
            report.Add(ValidationSeverity.Error, "MASTER_CHAIN_INCOMPLETE",
                $"Generated plugin omitted required origin/master-chain entries: {string.Join(", ", missing)}");
    }

    private static void ValidateEquipmentSlots(
        FollowerProfile profile, CatalogDb? catalog, ValidationReport report)
    {
        if (catalog is null) return;

        var selectedArmor = profile.EquippedArmor
            .Select(item => catalog.GetRecord(item.FormKey))
            .Where(record => record?.Type == IndexedRecordType.Armor)
            .ToList();
        if (selectedArmor.Count == 0 && profile.Outfit is null)
            report.Add(ValidationSeverity.Warning, "NO_STARTING_ARMOR",
                "No actual armor/accessory records or legacy outfit were selected; the follower may spawn without clothing.");
        // The outfit-plus-armor case is reported once, by ReportOutfitOverridesArmor, which
        // names the outfit and states outright which one the engine honours. The warning
        // that used to live here said "may choose" about something that is not in doubt.

        var bySlot = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in profile.EquippedArmor)
        {
            var record = catalog.GetRecord(item.FormKey);
            if (record?.Type != IndexedRecordType.Armor) continue;
            if (record.DetailJson is null)
            {
                report.Add(ValidationSeverity.Warning, "ARMOR_SLOTS_UNKNOWN",
                    $"Could not read biped slots for {record.DisplayName ?? record.EditorId ?? item.FormKey}; verify it equips in game.");
                continue;
            }
            try
            {
                using var doc = JsonDocument.Parse(record.DetailJson);
                if (!doc.RootElement.TryGetProperty("BipedSlots", out var slots)
                    || slots.GetArrayLength() == 0)
                {
                    report.Add(ValidationSeverity.Warning, "ARMOR_SLOTS_EMPTY",
                        $"{record.DisplayName ?? record.EditorId ?? item.FormKey} occupies no reported biped slot.");
                    continue;
                }
                foreach (var slot in slots.EnumerateArray()
                             .Select(s => s.GetString())
                             .Where(s => !string.IsNullOrWhiteSpace(s)))
                {
                    if (!bySlot.TryGetValue(slot!, out var occupants))
                        bySlot[slot!] = occupants = [];
                    occupants.Add(record.DisplayName ?? record.EditorId ?? item.FormKey);
                }
            }
            catch (JsonException)
            {
                report.Add(ValidationSeverity.Warning, "ARMOR_SLOTS_INVALID",
                    $"Stored armor-slot data is invalid for {record.DisplayName ?? record.EditorId ?? item.FormKey}.");
            }
        }

        var conflicts = bySlot
            .Where(pair => pair.Value.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(pair => $"{pair.Key}: {string.Join(" + ", pair.Value.Distinct(StringComparer.OrdinalIgnoreCase))}")
            .ToList();
        if (conflicts.Count > 0)
            report.Add(ValidationSeverity.Warning, "EQUIPMENT_SLOT_CONFLICT",
                "Some selected armor pieces cannot be worn together: " + string.Join("; ", conflicts));
    }

    /// <summary>Stable id from the profile so rebuilds reuse the same staging slot.</summary>
    private static string DeterministicBuildId(FollowerProfile profile)
    {
        var basis = $"{profile.PluginName}|{profile.Name}|{profile.Race.FormKey}|{profile.VoiceType.FormKey}";
        var hash = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(basis));
        return Convert.ToHexString(hash)[..12];
    }

    private static string SafeName(string name)
    {
        var cleaned = new string(name.Select(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '_' or '-' ? ch : '_').ToArray());
        return cleaned.Trim();
    }
}
