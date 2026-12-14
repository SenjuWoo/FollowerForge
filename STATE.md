# FollowerForge state

## Goal

Build standalone Skyrim SE followers from a JSON profile, through a window or a scriptable command
line, with real character depth (story, conditional lines, event commentary, affinity). Stay
correct on any load order, fast, and easy for the next maintainer to continue.

## Version

- Current: 4.0.1 (`VERSION.txt`, `src/Directory.Build.props`).
- 4.0.1 release: tag `v4.0.1` at commit 117dff589ac0e0da25e8e5c6b599f1fe175100b3, released
  2026-12-14; zip sha256 16e1982014fffab7f8475282822e23f8487467213390e09e75d078ebe6f82398
  (99,996,020 bytes). GitHub release published with zip, .sha256, manifest, packages and receipt;
  downloaded asset hash matched and its extracted `cli\FollowerForge.Cli.exe doctor --json` exited
  0 (version 4.0.1, 16 checks, 0 failed). CI and CodeQL green on 117dff5, 0 open alerts.
- Previous release: 4.0.0 (tag `v4.0.0`, commit 6f9c062, released 2026-12-04; zip sha256
  07f9205e99c3b833e48997bedd0c8680116f06e9a4763eddd9873127de9ad25d). Rollback: tag `v3.9.0`.
- The Nexus mod page has not been updated yet (owner uploads). Upload kit for 4.0.1:
  `docs/nexus/NEXUS-UPLOAD-CHECKLIST.md`, `NEXUS-RELEASE.md`, `NEXUS-CHANGELOG-4.0.1.txt`,
  `NEXUS-REPLIES-4.0.1.md`; 4.0.0 text stays in `NEXUS-CHANGELOG-4.0.0.txt` and
  `NEXUS-REPLIES-4.0.0.md`.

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

## Done in 4.0.1

Rows and evidence are in `PLAN.md`; reasons in `DECISIONS.md`; user-facing list in `CHANGELOG.txt`.

- Tint layers: RaceMenu slot ordinals map through the winning race's tint-mask indices
  (vampire race included); unmapped slots dropped with `PRESET_TINT_UNMAPPED`; QNAM alpha 0.
- Hair tint written at twice the HairColor record RGB, clamped at 1.0.
- Complexions: catalogue index version 3 stores TextureSet slots; `faceTextures` paths match a
  preset without `headTexture` to the winning TXST (exact set beats superset); FTST pinned and
  reported as `FACE_HEAD_TEXTURE_FROM_PATHS`.
- Multi-select pickers use `Multiple,Toggle`; Combat/Gear pages explain mage setup.
- Settings → Vortex setup (`VortexUserSettings`, `vortex-settings.json`, discovery overrides).
- Reopen keeps the appearance (`_head` suffix, stand-in face row across rescans, kit clears opened).
- 921 tests (was 897); full `tools\Verify.ps1` passes with 921/921 and 0 build warnings.
- Real load order checks: `index --if-stale` rebuilt the catalogue (2,993 plugins, 363,351 records);
  a built `FF_TintCheck.esp` carried TintLayers 0→24 and 3→28, QNAM A=0 RGB 171,158,150, and
  HeadTexture `000800:Shard Companion.esp` matched from `faceTextures` paths (no headTexture given).

## Next action

Owner: upload `dist\FollowerForge-4.0.1-win-x64.zip` to Nexus with the 4.0.1 changelog text.
Next session: in-game pass on a follower built with 4.0.1 from a RaceMenu head (check hair
colours, tint layers, complexion and commentary), or work the Open items below.

## Open items

- Nothing in 4.0.0 or 4.0.1 has been seen in game (list in `docs/STATUS.md`, "Not claimed").
- Old release zips under `dist/`: `prune_backups.py` report first.
- The profile check before a command-line build uses the catalogue, so an out-of-date catalogue
  can stop a build of a follower that uses a newly installed mod (and 4.0.1 CLI builds need
  `fforge index` once for the new TextureSet details); the window re-indexes itself.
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

## Inbox handled for 4.0.0

- Issue 2 (hair): answered with what 4.0.0 changes and what to post if it persists; left open
  until someone confirms in game.
- Dependabot pull request 12 (Avalonia 12.2.0): closed by Dependabot once 12.2.1 landed.
- Dependabot pull requests 16, 18, 19, 21: closed with the reason (they targeted the frozen
  3.9.0 folder; the live tree already has those versions).
- Alerts on 6f9c062: 0 Dependabot, 0 code scanning, 0 secret scanning.
- Open Dependabot PRs 22-26 (dated 2026-12-11) bump test and AssetIndex/SkyrimRecords packages;
  not merged in 4.0.1 (kept the release change set to the reported fixes).

## Inbox handled for 4.0.1

- Issue 2 (Crazy Hair): left open; the 4.0.1 hair-tint fix adds to the 4.0.0 SMP repair, still
  not confirmed in game. Reply draft in `docs/nexus/NEXUS-REPLIES-4.0.1.md`.
- Dependabot PRs 22-26: still open (not merged).
- Alerts on 117dff5: 0 Dependabot, 0 code scanning, 0 secret scanning. CI job
  `xunit suite (latest snapshot)` and CodeQL passed on 117dff5.
