# FollowerForge state

## Goal

Build standalone Skyrim SE followers from a JSON profile, through a window or a scriptable command
line, with real character depth (story, conditional lines, event commentary, affinity). Stay
correct on any load order, fast, and easy for the next maintainer to continue.

## Version

- Current: 4.0.3 (`VERSION.txt`, `src/Directory.Build.props`): runtime library servicing updates
  (System.Drawing.Common and Microsoft.Data.Sqlite 11.0.1, Microsoft.NET.Test.Sdk 18.13.0).
- 4.0.3 release: tag `v4.0.3` at commit 3591d138e4b7fc8880e06862467fe5625e79afb0, released
  2026-12-18; zip sha256 a817b2ff633b2f5f05c284bf574c3c7eca5f1ef42de751f65d37943e5b3a92bc
  (100,511,382 bytes). GitHub release (Latest) published with zip, .sha256, manifest, packages and
  receipt (commit 3591d13, uncommittedChanges false, testsRun true); downloaded asset hash/size
  matched and its extracted `cli\FollowerForge.Cli.exe doctor --json` exited 0 (version 4.0.3,
  failed 0). Full `tools\Verify.ps1` passed (925/925, 0 warnings); CI and CodeQL green on 3591d13.
  The package list in the release carries System.Drawing.Common and Microsoft.Data.Sqlite 11.0.1.
- Previous release: 4.0.2 (tag `v4.0.2` at commit 53dec5df8542338af4d10596d352b2d891dd249d, released
  2026-12-14; zip sha256 e91bff5b4253c896ea49ce58dbd7e16c803c1aca1a97f0721fadf88285804276
  (100,508,775 bytes). GitHub release published with zip, .sha256, manifest, packages and receipt;
  downloaded asset hash/size matched and its extracted `cli\FollowerForge.Cli.exe doctor --json`
  exited 0 (version 4.0.2, failed 0). CI and CodeQL green on 53dec5d, 0 open alerts.
- 4.0.1 (tag `v4.0.1`, commit 117dff589ac0e0da25e8e5c6b599f1fe175100b3,
  released 2026-12-14; zip sha256 16e1982014fffab7f8475282822e23f8487467213390e09e75d078ebe6f82398,
  99,996,020 bytes). 4.0.0 (tag `v4.0.0`, commit 6f9c062, released 2026-12-04). Rollback: tag
  `v4.0.2`.
- The Nexus mod page has not been updated yet (owner uploads). Upload kit for 4.0.3:
  `docs/nexus/NEXUS-UPLOAD-CHECKLIST.md`, `NEXUS-RELEASE.md`, `NEXUS-CHANGELOG-4.0.3.txt` (with
  `NEXUS-CHANGELOG-4.0.2.txt` above it if 4.0.2 was never uploaded), `NEXUS-REPLIES-4.0.2.md`;
  older text stays in its own files.

## Build, check, run

```powershell
.\tools\Verify.ps1 -Quick        # while iterating
.\tools\Verify.ps1               # the gate; last line is JSON with a failures list
.\Build-FollowerForge.ps1        # clean build + tests + command-line boot check
.\Publish-FollowerForge.ps1      # release zip + checksum, manifest, package list, receipt in dist\
dotnet run --project src\Ui -c Release
dotnet run --project tools\UiScreenshots -c Release -- tools\UiScreenshots\shots 12   # window review
```

Logs: `%LOCALAPPDATA%\FollowerForge\logs` (`ui-*.log`, `fforge-*.log`).
Health of an install or a dev machine: `fforge doctor --json`.

## Done in 4.0.2

Rows and evidence are in `PLAN.md`; reasons in `DECISIONS.md`; user-facing list in `CHANGELOG.txt`.

- Root cause of the MO2 "193 places, no vanilla interiors, 0 with vanilla only" report: the
  hardlink plugin view held no `.strings` files or string archives, so Mutagen returned null for
  every localized cell and map-marker name; only mod placements survived via catalogue/EditorID
  names. Fixed by opening plugins from their real mod folder or game Data (`LoadOrder.Import`
  factory + path resolvers in `CellSourceResolver`, `RecordResolver`, `VoiceCoverageScanner`).
- Vanilla-only MO2 profile on the real Skyrim SE install: 0 places before -> 1,080 places
  (644 interior, 436 map markers, The Bannered Mare present) after. Same path restores catalogue
  and picker display names on MO2.
- Base-game masters present on disk but missing from `loadorder.txt` are now prepended, as the
  game loads them. `Mo2PathResolver.ResolvePlugins` resolves all plugins in one pass.
- `LocationScanner` warns when no base-game masters were read or when no cell/marker names could
  be read.
- 925 tests (was 921); full `tools\Verify.ps1` passes with 925/925 and 0 build warnings.

## Since 4.0.2

- 2026-12-18: `AGENTS.md` gained a Lessons rule (read the open lessons first; hand what you learn
  about another owner's work to that owner). Docs only; the release zip does not change.
- 2026-12-18: `uabs-companion.json` added (schema 1, id `follower-forge`; the entry is the starter
  bundle's registry row for this id, unchanged), so lessons for `follower-forge` resolve to this
  checkout instead of the installed runtime. `lesson-inbox/` is local and gitignored. Not shipped;
  the release zip does not change.

## Next action

Owner: upload `dist\FollowerForge-4.0.3-win-x64.zip` to Nexus with the 4.0.2 and 4.0.3 changelog text
and reply to the 193-places comment with `docs/nexus/NEXUS-REPLIES-4.0.2.md`.
Next session: in-game pass on a follower built with 4.0.1/4.0.2 from a RaceMenu head, or work the
Open items below.

## Open items

- Nothing in 4.0.0-4.0.2 has been seen in game (list in `docs/STATUS.md`, "Not claimed").
- MO2 fix verified on a real Skyrim SE install with a synthetic vanilla-only MO2 profile, not the
  reporter's 555-plugin profile; a mod whose plugin and `Strings` files live in different mod
  folders would still miss those strings.
- Old release zips under `dist/`: `prune_backups.py` report first.
- The profile check before a command-line build uses the catalogue, so an out-of-date catalogue
  can stop a build of a follower that uses a newly installed mod; the window re-indexes itself.
- `batch` reads profiles before the check, so it does not report misspelt property names.
- Adding character features to an existing follower moves her dialogue FormIDs (character records
  are allocated first), so say-once lines can repeat once after such a rebuild.
- `LICENSE` names an older account handle as the copyright holder; changing it is the owner's call.
- Build findings carry no fix text (`ValidationFinding` has no fix field); only the pre-build
  profile check does.
- Commentary: a location remark is skipped if she loads more than about 3 seconds after the
  player; the cooldown starts even when no line of the topic passed its conditions.
- Without a catalogue, head-part meshes packed in archives cannot be found, so
  `FACEGEN_SMP_SOURCE_MISSING` can name a base-game part.
- Still open from user reports: overlay textures on the face (tint layers and war paint now map;
  RaceMenu overlays still do not transfer), a rendered preview of the follower, localisation of
  the window. A Fallout 4 port is out of scope.
- Schema descriptions: `fforge schema profile` has no member descriptions yet.
- Vortex setup: the dialog and re-index path were tested headlessly, not clicked by a person.

## Inbox handled for 4.0.2

- Nexus comment: 193 places out of 555 plugins on MO2, no vanilla interiors, 0 with vanilla only.
  Reproduced as an MO2 string-resolution bug (view without string tables); fixed; reply draft in
  `docs/nexus/NEXUS-REPLIES-4.0.2.md`.
- Issue 2 (Crazy Hair): left open; still awaiting in-game confirmation.
- Dependabot PRs 22-26: handled for 4.0.3 (2026-12-18): #25, #23, #22 merged; #24 and #26 closed
  as duplicates of the grouped #25.
