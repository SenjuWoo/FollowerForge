# FollowerForge decisions

## 2026-12-04 - 4.0.0

- One source tree at the repository root. Version folders end with 3.9.0; Git tags are the rollback. The 30 old version folders were removed from the tree on 2026-12-05 with the owner's agreement; the tag `history-version-folders` is the last commit that holds them.
- 4.0.0, not 3.10: the repository layout, the command line's exit codes for errors and the profile all changed.
- The window keeps its code-behind design. The shell and pages were rebuilt around it; a rewrite to another UI pattern would have risked every working page for no user-visible gain.
- The command line keeps its own small parser, now driven by one command table that also generates help, `capabilities` and the reference half of `docs/CLI.md`. A parser library would have added start-up time and a dependency for nothing the table does not do.
- `doctor` exits 0 when it only has warnings; the count is in the JSON. Exit 3 would make every script treat an old catalogue as a failure.
- Character depth lives in the profile as plain data (`Character`, `Commentary`, `Affinity`, line conditions). A follower that uses none of it gets byte-identical records to 3.9.0, pinned by a test.
- Event commentary is one script on a dedicated quest with two aliases (her and the player). It uses only base-game script functions and single self-re-registering timers, so removing the follower leaves nothing running. It is labelled experimental until someone has watched it in game.
- Affinity is her rank in a private faction: conditions can read it with a stock condition function, and no framework is needed. It only rises and is capped at 100.
- Dialogue subtype numbers are taken from plugins saved by the Creation Kit, not from Skyrim.esm, whose stored numbers are stale by six for most topics. The four-letter code is what the engine reads.
- Places: hostile places are hidden by default rather than removed; a place library carries a schema version and an older one is rescanned.
- Head repair for Faster HDT-SMP exports applies to every head part and only acts on bones it can explain from the original mesh; a head without the renamed bones is left exactly as exported.
- Hair colour: presets store 0x00RRGGBB and the existing conversion was right. The fault was the tint inside the exported head never being written.
- Quests and worldspaces are not in the catalogue, so a quest condition needs a FormKey; `edid:` lookup for quests is an open item.
- The release zip is reproducible: fixed entry order, commit time on every entry. Checksum, manifest, package list and receipt sit beside it and are uploaded with it. The package list is a plain JSON list from `dotnet list package`, not a CycloneDX file; no extra tool is installed for it.

## 2026-11-14

- Version 3.9.0: new user-facing tools and a package layout change.
- Reports move to `FollowerForge\<plugin>\` inside the package. It deploys under Data but is unique per follower and never read by the game. Excluding reports from packages was rejected: `rebuild-profile.json` must travel with a follower for Open and Rebuild to work on a shared one.
- `RSVexclude.ini` stays at the package root: it is meant for a mod to read, and its expected location cannot be verified here. Packs merge it line by line instead of refusing.
- Rebuild publishes into the parent of the folder each follower was found in, so an installed mod folder is replaced, not duplicated.
- Repair never edits the original plugin. In-place editing of a Vortex staging file would break its hardlink, and the original is the user's only copy.
- Repair changes disposition, sound level and NAM5 only when an NPC carries the whole fresh-record set (speed 0, height 0, disposition 0, NAM5 0xFF00), so an author's deliberate values survive.
- The level multiplier is repaired only above 10 and only when exactly one two-decimal value explains the stored number.
- Choosers reuse the command palette rather than adding dialogs: one list to learn, already keyboard-driven.
- xunit v3 with `xunit.v3.mtp-off`: keeps `dotnet test`, CI and the build scripts on the VSTest route that the .NET 10 SDK still supports without opting in to Microsoft.Testing.Platform.
- Released as GitHub Latest, following the owner's promotion of 3.8.0 without an in-game pass.

## 2026-11-13

- Version 3.8.0, not 3.7.12: Open follower is a new user-facing feature, and the record fixes change every plugin the app writes.
- Engine-read NPC fields are set explicitly rather than left to the record library's defaults. Evidence is the game's own data: 5,105 of 5,118 Skyrim.esm NPCs carry speed 100, height above zero, NAM5 255.
- The worldspace override is copied from the plugin that DEFINES the worldspace, the same rule already used for cells, so the master list stays minimal. The offset table is dropped because it indexes the source file.
- A worldspace that cannot be read is a warning, not an error, matching the existing rule for cells. In practice the missing-master check fails that build first.
- The evolution script remembers starting values in script variables instead of re-reading them. This is correct whether or not `SetActorValue` moves the base value, which could not be confirmed in game here.
- The Enemy-to-Ally quest is Run Once only in that mode; the plain random-spawn quest is unchanged.
- A plugin that cannot be read is skipped and reported. If probing finds no culprit the original error is rethrown rather than hidden.
- Open follower never ticks the redistribution declaration for the user and drops choices that are no longer installed, naming them.
- Released as a GitHub pre-release, following the 3.7.11 beta decision: no in-game run exists.

## 2026-10-06 - 3.7.4: short texture lists, and the Whiterun drop

- nifly `SetTextureSlot` does not grow the texture vector. A list shorter than slot 6 drops the write. 3.7.4 resizes to nine slots (the SE head count), then writes slot 6. New slots are empty. An existing slot 7 specular is not rewritten.
- When the tint path cannot be identified, the shaped head is still saved. The player text says the mesh was copied. Ctrl+F4 still does not include a RaceMenu sculpt.
- CharGen discovery scans the folder, then `Exported`, then `Presets`. The first stem wins. Root beats a subfolder of the same name.
- The no-location placement is WhiterunWorld coordinates. The old point (28878, -4122, -2618) was about 4100 units past GildergreenXMarkerREF 02158F (24775.6, -4061.4, -2968). The new point (24606, -4167, -2986) is about 200 units from that tree toward the inner gate door 01B1F3. City NPC refs with small coordinates are interior or cell-local and are not a substitute.
- Sandbox packages stay 01B217, 09361E, 0956B8, and 01B210. Their EditorIDs matched. They were not edited.
- GitHub #2 was not a bad `formIdentifier` translation. A checked preset resolved a real Hair head part whose mesh is skinned to the head. The issue screenshot is a blown-up mesh. No parser change.

## 2026-09-21 - 3.7.3: face tint is slot 6

- BSShaderTextureSet slot 6 is the face tint (NifSkope's 7th texture line). Slot 7 is the specular map. A real RaceMenu export on this machine (AAA_GirlHeads) and a CK-style head (MaleHeadArgonian) both store the tint on slot 6 and `*_s.dds` on slot 7. The jslot faceTextures index 7 is FemaleHead_S.dds, which matches.
- A path that contains `\chargen\` or `\facetint\`, or whose file name is the tint DDS beside the mesh, is the tint reference. Rewrite that slot. Do not guess slot 7.
- When no such path exists, claim slot 6 only if it is empty or already a tint path, and only on a shape that is a head (name contains "head", or the diffuse file name does). Otherwise refuse and say how to Ctrl+F4.
- One skipped head produces one warning. The build summary must not call that outcome the default face.

## 2026-08-26 - 3.7.0: creature transformation, and the outfit branch

- A creature race is excluded from the IDENTITY picker because it carries no head data, so no
  face can ever be built for it. That is a constraint on the race she IS. It does not apply to
  the race she TURNS INTO: the face belongs to her base race and FF_Transform only calls
  SetRace() once combat starts. Vanilla werewolf, already offered by this feature, is itself
  classified Creature - the exclusion was internally inconsistent.
- The transform race picker gets its OWN source, `_transformRaces`, rather than reusing the
  identity source. Four call sites had drifted apart because there was no single source to
  point at. Creatures lead it; beast forms are the point of transforming.
- The identity page's "show creature races" checkbox does NOT gate the transform picker. They
  answer different questions and must not share a switch.
- Creature rows carry FormID + EditorID. Five installed mods each ship a "BabyDragonRace"; in
  a 944-row list a bare display name identifies nothing.
- A validator must follow the same branch as the compiler it validates. FollowerCompiler picks
  chosen-OTFT XOR generated-outfit; FollowerValidator ran the generated-outfit check
  unconditionally and hard-failed a combination the compiler has always supported. When two
  pieces of code encode the same decision, one of them will be wrong eventually - the check
  now mirrors the branch explicitly and a test pins both sides.
- One situation gets one finding. LEGACY_OUTFIT_WITH_EQUIPMENT ("the engine MAY choose the
  OTFT pieces") was hedging about something certain, and fired alongside the new definite
  warning. Deleted rather than kept for compatibility.
- Warn only about what can be measured. The deferred "RaceMenu overlay warning" became a
  bodyMorphs warning because two real presets on disk carry bodyMorphs and neither carries an
  overlay block - so the overlay key name cannot be confirmed, and a guessed schema is exactly
  what the workspace rules forbid. Overlays are named inside the warning as a known
  limitation, with no claim of detection.
- Untouched sliders do not count as a body shape. RaceMenu writes the whole slider set
  regardless of use (119 present, 86 shaped in the reference preset), so counting entries
  rather than values would warn on every single build and be ignored within a week.

## 2026-08-19 - 3.6.0 release-readiness: deck apply, readiness colors, palette

- Stay on snapshot 3.6.0. It was never a public release; 3.5.0 remains the rollback.
- Expert Deck Apply must replace only OfferedKeys (the session catalogue), never the search
  slice and never an entire shared HashSet. That is what keeps the seven armor decks and the
  four belongings slices from deleting each other.
- Readiness Error means something is broken (setup or a must-fix build). Unfinished work is
  Needs attention. Unused optional work is Optional. A red badge on an unnamed draft is a lie.
- Command palette filters on KeyUp (Avalonia Text is stale on KeyDown). Enter/arrows must not
  refilter. Escape is Handled only when an overlay is actually open.
- Race rows must carry the plugin EditorID. Friendly names like "Nord" are not NordRace.

## 2026-08-19 - 3.6.0 UI polish pass 4: verify visually, fix variant + overlay

- Never ship UI changes unrendered again: three passes of "polish" read fine in XAML but the
  user saw no difference. tools/UiScreenshots (Avalonia.Headless + UseSkia,
  UseHeadlessDrawing=false, CaptureRenderedFrame) renders the real WizardWindow to PNG per
  theme; the pass-4 fixes were found AND verified from those frames. Harness stays out of
  the solution and the shipped package.
- RequestedThemeVariant must follow the palette: App.axaml hardcoded Dark, so Fluent
  internals (button/glyph colors) stayed white-on-cream in the Light theme — buttons were
  literally invisible. ThemeResources.Apply now sets the Light/Dark variant with the theme,
  plus token-driven default Button/ComboBox styles as belt-and-braces.
- Overlay dim alpha 80% -> 95%: bright status text ghosted through the deck/palette dim and
  read as overlapping labels. A modal dim must be effectively opaque over saturated content.
- Fixed-height ListBoxes were both the "compressed scroll menus" and the empty black pits;
  MaxHeight everywhere now (empty collapses, populated grows). Studio cards dropped their
  fixed 280x172 sizing. Sidebar statuses use the same tinted-pill chip system as rows.

## 2026-08-18 - 3.6.0 UI polish pass 3: status colors must differ per theme

- User feedback on pass 2 ("no differences, error still yellow no matter the theme") exposed
  a semantic miss: chips followed theme tokens, but every theme's Warning/Danger hex was
  nearly identical amber/red, so switching themes visibly repainted nothing. A theme system
  whose status colors never change reads as broken to users even when the plumbing is right.
- Warning/Danger hues are now distinct per theme (gold/peach/straw/lime-amber/dark-amber;
  red/rose/coral/vermilion/brick); a test pins per-theme distinctness so nobody re-merges them.
- Badge chips moved to the Raycast/Linear badge idiom: translucent tinted fill (new
  SuccessSoft/InfoSoft/WarningSoft/DangerSoft tokens, ~15-18% alpha) + colored text, pill
  radius. Solid status blocks read as "stuck yellow boxes" the moment a theme looks off.
- Phase6Tests MoveDirectory flake: intermittent full-suite-only failure at FollowerBuilder's
  publish move; passes isolated and on retry; UI-only diff cannot cause it. If it recurs,
  harden the builder's delete+move with a short retry instead of blaming new work.

## 2026-08-18 - 3.6.0 UI polish pass

- Badge/chip theming uses Avalonia class styles + `Classes.chip-warn="{Binding ChipWarn}"`-style
  bindings on DynamicResource brushes instead of code-held IBrush fields. Static brushes cannot
  follow a runtime theme switch; the old `Chips` holder was deleted and `IPickerRow` now exposes
  ChipGood/ChipOk/ChipWarn/ChipBad/ChipDim as plain properties on every row class (default
  interface members did not resolve through the template binding path).
- Setup windows (MO2 + first-run paths) moved from hardcoded dark/gold hex to theme tokens;
  ThemeCoverageTests keep a zero-hex scan over src/Ui/*.axaml so the leak cannot return.
- Density/type values follow Raycast/Linear-style token guidance from web research: 8pt spacing
  grid, 40-46px rows, 12px card radius, rationed accent with hover/pressed states.
- The user asked for Firecrawl for the UI research; it is not installed on this machine (no MCP
  tool visible), so a general web search was used instead. Install a Firecrawl MCP server if repeated
  design-site scraping is wanted.

## 2026-08-18 - 3.6.0 crash fix

- Fix inside the existing 3.6.0 WIP snapshot instead of cutting 3.6.1: 3.6.0 was never pushed
  or released anywhere, so its local archive is replaceable; 3.5.0 remains the untouched
  rollback. Version strings stay 3.6.0.
- Fix the crash at the source (`RefreshDeck` selection sync), not by catching the exception:
  Avalonia only allows `DataGrid.SelectedItems` mutation in Extended mode; single-choice decks
  now apply selection through `SelectedItem` via `DeckGridSelection.SyncSelected`.
- Cover the fix with real-control tests (a bare `DataGrid` works in the plain xunit host; no
  headless package needed). One test pins that Single-mode `SelectedItems.Clear()` throws, so
  the regression guard cannot silently rot.
- Shell note: one agent's process tree strips `ProgramFiles`/`ProgramFiles(x86)`/
  `ProgramData`/`CommonProgramFiles`, which makes NuGet fail with `Value cannot be null.
  (Parameter 'path1')`. Inject them with `env` per invocation; also run
  `dotnet build-server shutdown` once so reused MSBuild nodes from a stripped-environment
  run stop flaking the restore graph.

## 2026-08-18 - 3.6.0

- Preserve 3.5.0 unchanged and perform the UI modernization only in 3.6.0.
- Use one adaptive product architecture: Studio is the home, Focus Cards are the normal
  editing surface, and Expert Deck handles dense catalogues and FormID-level work.
- Do not create separate beginner and expert applications. Both surfaces operate on the same
  in-memory follower profile and validation/build pipeline.
- Replace nested tabs and cramped inline list boxes with seven classified categories and
  dedicated record-picker workspaces.
- Keep a contextual “Browse full catalogue” action everywhere it is useful. Also remember a
  global Guided/Expert preference; Expert changes defaults, not available capability.
- Themes are token-driven and cosmetic. They must not alter navigation, validation, profile
  serialization, or build results.
- Preserve the existing public contracts: follower profile JSON, app/MO2 settings, CLI,
  indexing, plugin generation, assets, output locations, and write guards.
- Keep every legacy named input/action as the canonical editable control. Studio readiness and
  dossier fields are summaries; Expert Deck applies back to those controls instead of creating
  a second follower-data model.
- Store schema-1 UI preferences atomically in a separate LocalAppData file. A preference failure
  can affect presentation only and must never mutate the follower draft.
- Classify actual validation results into Must fix, Check before building, and Information while
  preserving the full existing build log and output-directory behavior.
- Treat the hidden packaged desktop boot as tool validation, not Skyrim runtime confirmation.
- Stop after the validated local archive; remote push/release requires separate publication authority.
- Do not launch SSEEdit or Creation Kit GUI.

## 2026-08-16 - 3.5.0

- Werewolf revert is a script bug, not a UI one. 3.4.0 is left untouched.
- Do not cast WerewolfChangeFX on followers. houseCARL + vanilla
  WerewolfTransformVisual.psc show it Wait(10) then SetRace(Werewolf) on any
  non-player target. That is why revert "worked" then they became wolves again.
- SetRace(WerewolfBeastRace) / SetRace() is the documented Actor API and is enough.
- After DelaySeconds, abort if GetCombatState()==0 so a short fight cannot
  transform them after the battle.
- OnUpdate + OnLoad are backups, not the primary path.

## 2026-08-16 - 3.4.0

- Keep 3.3.0 untouched. Three independent UX requests in one minor release.
- xVASynth: explicit path > FFORGE_XVASYNTH > saved settings > Steam library scan > default.
  The previous default-only path is why a Steam install off C: was invisible.
- Output: default stays LocalAppData\FollowerForge\workspace\builds\Name.
  A user-chosen folder publishes to Folder\Name so Vortex/MO2 can enable it as a mod.
  Staging always stays under LocalAppData. WriteGuard.Allow is only for that explicit dest.
  Game Data and My Games\Skyrim Special Edition remain rejected.
- Pronouns use named slots (subject/object/possessive). A her→him replace would break
  "her look" vs "kill her" and would also hit "published".
- Gear FormIDs use the catalogue key already stored (XXXXXX:Plugin.esp). That is the
  base ID plus plugin, which is what tells Makeshift Eyeglasses variants apart.
- Do not launch SSEEdit or Creation Kit GUI.

## 2026-07-28 - 2.1.3

- Preserve 2.1.2 unchanged and use a patch release for the custom-skill visibility repair.
- Treat the supplied screenshot as direct evidence of a UI layout failure, not a stat-data failure.
- Increase the skill value column from 82 to 150 pixels. This leaves room for the numeric text after
  Avalonia lays out both spinner buttons while retaining the three-category skill layout.
- Apply the same width as the control's `MinWidth` so parent-grid measurement cannot collapse it.
- Enforce a 140-pixel minimum through a focused regression test.
- Do not alter presets, allowed ranges, AutoCalcStats defaults, or DNAM serialization in this patch.
- Do not launch SSEEdit or Creation Kit GUI.

## 2026-07-28 - 2.1.2

- Preserve 2.1.1 unchanged because the user confirmed it works in Skyrim.
- Use patch version 2.1.2 for the optional skill/stat editor.
- Keep AutoCalcStats enabled by default. The class and level remain the easy recommended workflow.
- Custom mode is explicit and writes every DNAM skill key plus Health, Magicka, and Stamina.
- Write exact skill values with all DNAM skill offsets set to zero so no hidden adjustment changes what the editor shows.
- Keep the selected class even in custom mode for compatibility and classification; custom DNAM values control the serialized starting stats.
- Limit the friendly skill editor to Skyrim's normal 0-100 skill range while preserving the full unsigned 16-bit storage range for Health, Magicka, and Stamina.
- Treat presets as editable starting points, not locked classes.
- Keep pre-2.1.2 profiles automatic through the default-initialized Stats property.

## 2026-07-28

- Use patch version 2.1.1 because this completes and repairs the unreleased 2.1 equipment/appearance implementation without replacing its user workflow.
- Preserve `FollowerForge 2.1.0` unchanged for rollback.
- Keep equipment-first UI semantics. Skyrim still requires an OTFT on `NPC.DefaultOutfit` to decide initial worn armor, so the compiler creates a private OTFT from the user's selected ARMO records; it is an engine implementation detail, not a legacy outfit choice.
- Keep every equipped ARMO in NPC inventory so gear remains real, tradable equipment. Weapons remain inventory and are not placed in OTFT.
- Treat a RaceMenu export as NIF/DDS plus matching jslot record data. A missing/unreadable matching jslot is a build-stopping error.
- Prefer `formIdentifier` when resolving jslot head parts; it preserves dependencies omitted from RaceMenu's mods array, including light/overlay plugins.
- Convert RaceMenu tint ARGB alpha to Skyrim TINV as `alpha / 255`, preserving partial makeup and complexion strength.
- Resolve FaceGen textures against the catalogue first, then the deployed Data tree; reject traversal outside Data.
- Preserve installed matching face/body textures by default. Never retarget head-only skin support maps unless a complete matched head-and-body skin set is available.
- Repair only disposable FollowerForge SQLite cache files: close handles, move the DB/WAL/SHM aside with a `.broken-<timestamp>` suffix, then rebuild once. Never loop or hide non-cache failures.
- Treat FollowerForge NG and NPCMANAGER as read-only references. NPCMANAGER's portrait is a Fallout 4 OpenTK/NiflySharp renderer with a full material/skin pipeline; a Skyrim portrait preview is deferred rather than importing incompatible code.
- Do not launch SSEEdit or Creation Kit GUI.

## 2026-12-25 - 4.1.1

- Mutagen 0.55.0 replaces Dependabot #28. `DialogTopic.Category` and `SubtypeName` are gone: Mutagen writes both from `Subtype` (its own table). `DialogueCompiler.Shape` keeps the code for each trigger, and the tests hold Mutagen's table to it.
- NOTC and COTN change category from Combat to Detection. Counted in Skyrim.esm: 26 NOTC and 14 COTN topics, all category 5. The `dialogue` baseline hash changed by that one byte (offset 2417, 3 -> 5); the other three baselines are unchanged.

## 2026-12-18 - 4.0.3

- Merge the Dependabot servicing bumps System.Drawing.Common 11.0.1 (grouped PR #25, which covers AssetIndex and SkyrimRecords; #24 and #26 closed as its duplicates), Microsoft.Data.Sqlite 11.0.1 (#23) and Microsoft.NET.Test.Sdk 18.13.0 (#22, tests only). The two runtime libraries ship inside the self-contained executables, so the release zip changes and gets a patch release.
- Version 4.0.3: patch release, library versions only; no schema, profile or behaviour change.

## 2026-12-14 - 4.0.2

- Read MO2 plugins from their real mod folder or game Data (the `LoadOrder.Import` factory opens the resolved path) instead of the hardlink view. Mutagen resolves a plugin's `TranslatedString` values from `.strings` files and string archives beside the plugin file; the MO2 view holds only plugins, so every cell name, map-marker name and record display name read back null. Vanilla-only MO2 scan: 0 places before, 1,080 (644 interior, 436 map markers) after; the same resolver is passed to `CellSourceResolver`, `RecordResolver` and `VoiceCoverageScanner`.
- `LoadOrderBuilder.BuildEntryList` prepends any base-game master present on disk but missing from `loadorder.txt` (the game always loads them), reindexing entries. Guards against profiles/tools that omit implicit masters.
- `Mo2PathResolver.ResolvePlugins` resolves many plugins in one pass (lowest to highest priority, then Data) and `Mo2DataView.Ensure` uses it, avoiding one mod-folder scan per plugin.
- `LocationScanner` logs a warning when no base-game masters were read, or when cells exist but no cell or map-marker names could be read (missing string tables).
- Version 4.0.2: patch release fixing a data-resolution bug in the MO2 read path; no schema or profile changes.

## 2026-12-14 - 4.0.1

- RaceMenu tint slots are positions in a race's tint-mask list (`t.Index`); NPC `TintLayers` need each mask's own index (Nord female skin tone is 24). Store the slot ordinal in the profile (what RaceMenu writes) and map it at build time through the race the follower actually carries (vampire race included); drop a slot the race has no mask for, with `PRESET_TINT_UNMAPPED`. Profiles from 4.0.0 carry slot numbers, so no migration is needed.
- QNAM (`TextureLighting`) keeps its RGB from the preset's skin tint (slot 0) and is written with alpha 0, as vanilla NPC records store it.
- Hair tint in a head NIF is twice the HairColor record's RGB: measured on loose vanilla heads (`00013255` holds `0.2039,0.2196,0.2196` = 52,56,56 for a record of 26,28,28; `00013261` holds `0.5176,0.4157,0.3529` = 132,106,90 for 66,53,45). Write `min(1, 2*byte/255)`; never raw bytes.
- When a preset has no `actor.headTexture` (RaceMenu 0.5 can omit it), match the preset's `faceTextures` paths to the winning TextureSet in the catalogue instead of leaving the race default. Exact non-null slot sets beat supersets; ties go to the lowest FormKey; the match is reported as `FACE_HEAD_TEXTURE_FROM_PATHS` (Info). Catalogue index version 3 stores each TXST's 8 texture paths (slot 8 is the decal block, not a path) so old catalogues rebuild in the window; CLI users run `fforge index`.
- Multi-select lists use Avalonia `SelectionMode="Multiple,Toggle"` so a plain click toggles a row; the deck grid stays `Extended` and its hint keeps saying Ctrl+click.
- Vortex locations live in a separate `%LOCALAPPDATA%\FollowerForge\vortex-settings.json` (schema 1) so the app-settings schema does not change. A chosen Vortex folder wins over `%APPDATA%\Vortex`; a chosen staging folder wins over the deployment manifest; a chosen game folder wins over Steam detection; CLI `--game-path` still wins over everything. Settings are read only when no `--game-path` is given, so tests and explicit CLI calls stay deterministic. No CLI flags were added for Vortex setup.
- Reopening compares face exports with the RaceMenu `_head` suffix tolerated; an export no longer in the scanned list becomes a stand-in row backed by the stored paths (kept across rescans); Start from a kit clears the opened follower so Carry cannot re-seed the kit.
- Version 4.0.1, not a minor: user-facing behaviour changes are fixes to 4.0.0 regressions, and the profile schema only gains the optional `FaceTextures` list.
