# FollowerForge state

## Goal

Build standalone Skyrim SE followers from a JSON profile, through a window or a scriptable command
line, with real character depth (story, conditional lines, event commentary, affinity). Stay
correct on any load order, fast, and easy for the next maintainer to continue.

## Version

- Current: 4.0.0 (`VERSION.txt`, `src/Directory.Build.props`).
- Last good release: see `gh release view --json tagName,publishedAt`; before 4.0.0 it was 3.8.0
  (tag `v3.8.0-beta`). Rollback is the previous Git tag.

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

## Done in 4.0.0

Rows and evidence are in `PLAN.md`; reasons in `DECISIONS.md`; user-facing list in `CHANGELOG.txt`.

- One source tree at the root; CI and Dependabot follow it.
- Deterministic test suite (publish rename retries; the snapshot-folder test is gone).
- Places from the base game, map markers, door arrivals and outdoor cells, with categories.
- Head repair for Faster HDT-SMP exports; hair tint written into the head.
- Character sheet, conditional and branching lines, 15 more triggers, event commentary script,
  affinity, journal book.
- Command line: command table, `--json` envelope, `doctor`, `capabilities`, `schema`,
  `character`, `lines`, `edid:` references (quests included).
- Window rebuilt: Home library, navigation rail, Story & lines page, place categories, live
  character card, settings panel.
- Reproducible release zip with checksum, manifest, package list and receipt.

## Next action

In-game pass on one follower built with 4.0.0 from a RaceMenu head exported with Faster HDT-SMP
installed, with commentary and affinity on: check the hair physics, the hair colour, that remarks
fire, and that a follow-up prompt appears. Record the result in `docs/STATUS.md`.

## Open items

- Nothing in 4.0.0 has been seen in game (list in `docs/STATUS.md`, "Not claimed").
- The 30 frozen `Follower Forge 3.x` / `FollowerForge 3.x` folders are still tracked; removing them
  from the tree waits for the owner's agreement. Old release zips: `prune_backups.py` report first.
- Build findings carry no fix text (`ValidationFinding` has no fix field); only the pre-build
  profile check does.
- Commentary: a location remark is skipped if she loads more than about 3 seconds after the
  player; the cooldown starts even when no line of the topic passed its conditions.
- Without a catalogue, head-part meshes packed in archives cannot be found, so
  `FACEGEN_SMP_SOURCE_MISSING` can name a base-game part.
- Still open from user reports: warpaint and overlays on the face, a rendered preview of the
  follower, localisation of the window. A Fallout 4 port is out of scope.
- Schema descriptions: `fforge schema profile` has no member descriptions yet.

## Inbox handled for 4.0.0

Recorded after the release: issue 2 (hair), Dependabot pull request 12 (Avalonia).
