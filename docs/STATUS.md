# What is verified, and what is not

This page holds the detailed status that used to live in the README. It describes the 4.1.1 source
tree: the repository root (`src/`, `tools/`, `docs/`) is the one source tree, and
Git tags are the rollback. The evidence for
each line is in `CHANGELOG.txt` and the Git tags.

## Release status

- **4.1.1** follows 4.1.0 (released 2026-12-22): Mutagen 0.55.0; entering-combat and leaving-combat topics are
  written with the Detection category, as in Skyrim.esm.
- **4.1.0** follows 4.0.3 (released 2026-12-18): command-line work only; the plugins it writes do not change.
- **4.0.3** follows 4.0.2 (released 2026-12-14) and updates the runtime libraries
  System.Drawing.Common and Microsoft.Data.Sqlite to 11.0.1; no behaviour change.
- **4.0.2** follows 4.0.1 (released 2026-12-14) and fixes the Mod Organizer 2 places report:
  plugins are read from their real mod folder or game Data, so localized strings resolve again.
  **4.0.1** followed 4.0.0 (released 2026-12-04), which followed 3.9.0 (released 2026-11-26).
  The releases page says which version is the latest.
- The repository is one source tree. There is no snapshot folder to pick; build from the root, or
  check out a tag to go back.

## Verified in this tree

- The repository root is the single source tree; `tools/Verify.ps1` is the one gate (build, tests, command-line smoke test, docs in step, privacy scan)
- 931 Release tests pass on the 4.1.1 tree, with 0 build warnings; CI runs the same suite on every push
- MO2 read path: with a vanilla-only MO2 profile (Skyrim.esm and the DLCs) the location library indexes 1,080 places (644 interior, 436 map markers, including The Bannered Mare) instead of 0; `LoadOrderBuilder`, `CellSourceResolver`, `RecordResolver` and `VoiceCoverageScanner` open plugins from their resolved real path; a profile whose `loadorder.txt` omits the base masters still gets them; `Mo2PathResolver.ResolvePlugins` picks the highest-priority mod then Data
- Tint layers: on a real load order a follower with a preset appearance got TintLayers index 24 for RaceMenu slot 0 and index 28 for slot 3 (read back from the written plugin), and QNAM (TextureLighting) carried the skin tone's RGB with alpha 0
- Hair tint: the written head mesh stores the preset's HairColor RGB doubled (clamped at 1.0), matching the 2x value measured on loose vanilla heads
- Complexion fallback: the catalogue now stores every TextureSet's texture paths; a build with no `headTexture` but matching `faceTextures` paths wrote the matched TextureSet (000800:Shard Companion.esp on the test load order) into the NPC's HeadTexture and reported `FACE_HEAD_TEXTURE_FROM_PATHS`; an exact slot set is preferred over a superset
- A catalogue written before index version 3 is treated as stale and rebuilt by the window; `fforge index --if-stale` rebuilt the test load order to 2,993 plugins and 363,351 records
- Every multi-select list in the window uses `Multiple,Toggle` (XAML guard test); the deck grid keeps its Ctrl+click hint
- Vortex setup: selection validation, the `vortex-settings.json` round trip, and discovery with chosen Vortex folder, staging folder and game folder are covered by tests
- Reopening: the `_head` suffix counts as the same face export, an opened profile without an export name keeps its explicit paths, and an unscanned export keeps a stand-in face row backed by the stored paths
- A real load order scans to 4,018 places, including base-game inns and farms, and a follower built at a farm passes placement validation
- A profile without the new character features builds byte-identical records to 3.9.0
- The full example profile (`docs/examples/character-full.json`) validates and builds through the command line
- The commentary script compiles against the base game's script sources only
- A profile reopened in the window and saved keeps every value (a headless round trip over all pages and lines)
- Publishing the same commit twice gives the same zip hash
- Two followers share no file path; only the plugin sits at a package's root
- A follower built by 3.7.11 was found, marked as needing a rebuild, rebuilt in place and repaired from its plugin alone, against a real load order; the repaired plugin passes the ship gate and its original was left untouched
- Two followers were packed into one zip with no shared path
- A built NPC carries speed multiplier 100, height 1.0 and the level multiplier that was asked for, read back from the written bytes. The build fails if it does not
- An outdoor follower's plugin carries her worldspace's own record, read from the plugin that defines it, not an empty one
- A damaged plugin is skipped and named; the rest of the load order is still indexed
- A built follower's `rebuild-profile.json` loads back into the window. A headless run on a real load order rebuilt the same profile from it
- A named Whiterun cell with no coordinates places her on the plaza; coordinates a profile sets are used as given
- Every build lists the head parts it writes, by slot, FormID and EditorID
- A head part restricted to another race is named, and an unrestricted hair on a preset from another race is named with its mesh file. Variants of her own race, from the same plugin, do not warn
- A preset with two parts for one slot, or with no Hair part, is flagged
- A head part whose plugin is missing, or which that plugin no longer holds, is named instead of being skipped
- The face tint is written to shader slot 6 and nowhere else; a CharGen path in another slot is never rewritten
- The ship gate rejects a FormID naming an undeclared master, a record that runs past its group, bytes after the last group, and a group that does not end exactly at its declared size
- A FaceGen result says complete, partial, needs manual repair or failed. A copied mesh with an unrewritten tint path is partial, not success, and every surface reads the same state
- A short head texture list is grown to nine slots and the tint is written on slot 6. An existing specular map on slot 7 is left alone
- Head meshes that live only under CharGen `Exported` or `Presets` are listed

## Not claimed

- In-game confirmation of the 4.0.2 MO2 fix beyond the headless vanilla-only MO2 profile run on a real Skyrim SE install; the reporter's 555-plugin profile and MO2 instance were not available, and no one has clicked Rescan in the window on an MO2 install
- In-game confirmation of any 4.0.1 change: the tint-index mapping, the QNAM alpha, the doubled hair tint, the path-matched complexion, the toggle pickers and the Vortex setup dialog were verified by tests and against written plugin files only
- That a person has clicked through the Vortex setup dialog or the changed pickers; the windows were built and tested headlessly
- That the tint index mapping agrees with every custom race: it reads the race's own TintMasks list, and a race with no readable TintMasks keeps the preset's slot numbers with a logged warning
- In-game confirmation of the placement, the tint, the face list, or the head-part audit. Rebuild to pick up the placement fix; an already-built plugin keeps its old coordinates
- That every "she runs on the spot" or "she is gone after a door" report had this cause. A follower parked at the world origin is consistent with them
- That GitHub issue #2's reporter used a custom-race preset. The mechanism is proven on a preset that does; the audit is what makes the next report decidable
- That FollowerForge moves or repairs a head part. It writes the preset's parts as given and says when they cannot fit
- That a speed multiplier of 0 explains every "she runs on the spot" report. It is what the plugins held, and it is fixed; the reports were not reproduced in game
- The Enemy to Ally, evolution and transformation scripts in a real session
- Nobody has recruited a follower built by this tree in game
- The Faster HDT-SMP head repair, the hair tint, when commentary events fire, follow-up prompts and the journal layout in game
- That a person has clicked through the new window; it was rendered and driven headlessly
- The window's choosers, file pickers and new buttons were rendered headlessly but not clicked by hand
- A FaceGen conversion that finishes on its own. Nothing here was checked in game, and the build machine has no head export to convert
- A creature transform surviving a real fight. `SetRace()` is engine behaviour this build cannot exercise
- That a RaceMenu body shape or overlay transfers into the plugin. They do not. The build warns when shaped `bodyMorphs` are present
- A Fallout 4 port
