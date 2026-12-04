# FollowerForge 4.0.0 plan

Goal: one source tree, the open user reports fixed, a decluttered window, a machine-readable CLI an
AI agent can drive, and followers with real character depth (story, conditional lines, event
commentary, affinity). Earlier plans: `docs/history/PLAN-through-3.9.md`.

Status values: `pending`, `in-progress`, `complete` (Verify passed; Evidence records the command,
commit and exit code), `blocked`.

| ID | Task | Status | Depends on | Verify | Evidence |
|----|------|--------|-----------|--------|----------|
| R1 | Single source tree at the repository root; CI and Dependabot follow it | complete | - | cmd:`dotnet build src/FollowerForge.slnx -c Release` | cmd @ abe392c exit=0, 0 warnings |
| R2 | Test suite is deterministic (2 tests failed in 1 of 3 baseline runs; 1 test read a frozen snapshot folder) | complete | R1 | cmd:`dotnet test src/Tests -c Release` x5 | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859; suite green 20/20 in the package run (publish rename now retries) |
| E1 | Spawn locations: base-game places, map markers, door arrival points, outdoor grid cells, place categories (farm, inn, city ...) | complete | R1 | cmd:`fforge locations --scan --json` on the real load order | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859; `fforge locations --scan` = 4018 places (was 178), farms and inns listed |
| E2 | Exported heads: undo Faster HDT-SMP's runtime bone renames so SMP hair and SMP heads work on the follower | complete | R1 | cmd:`dotnet test src/Tests --filter FaceGen` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859; unit level only, not seen in game |
| E3 | Hair colour: write the preset's hair colour so the head and record agree; report hair texture paths that do not resolve | complete | R1 | cmd:`dotnet test src/Tests --filter Hair` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859; unit level only, not seen in game |
| E4 | Dependencies current (Avalonia 12.2.x, Serilog, xunit); closes Dependabot PR 12 | complete | R1 | cmd:`dotnet list src/FollowerForge.slnx package --outdated` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859 |
| C1 | Character depth in the profile: story, traits, conditional lines (place, time, weather, state, affinity, quest), dialogue trees, more trigger subtypes | complete | R1 | cmd:`dotnet test src/Tests --filter Dialogue` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859 |
| C2 | Event commentary and affinity script (location change, fast travel, sleep, level, combat won, low health), compiled `.pex` shipped as a resource | complete | C1 | cmd:`dotnet test src/Tests --filter Commentary` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859; event timing not seen in game |
| C3 | Backstory book in her inventory | complete | C1 | cmd:`dotnet test src/Tests --filter Book` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859; page layout not seen in game |
| A1 | CLI: `--json` on every command, stable exit codes, `--help`, errors that show a working call, `doctor`, `schema`, `verify` | complete | C1 | cmd:`fforge doctor --json` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859 |
| A2 | AI authoring: `character new/validate/apply`, catalogue queries in JSON, `AGENTS.md` + a lean skill | complete | A1 | cmd:`fforge character validate --file sample.json --json` | cmd:`tools/Verify.ps1` @ 911ab60 exit=0, 859/859 |
| U1 | Window rework: library home, slim navigation, live character card, story and lines editor, settings out of the sidebar | complete | C1, E1 | file:`tools/UiScreenshots/shots/*.png` reviewed | cmd:`tools/Verify.ps1` @ 0a0e580 exit=0, 864/864; `UiScreenshots --roundtrip docs/examples/character-full.json` exit=0, no loss after open and after walking 9 pages and 51 lines; 25 shots, 3 review rounds; not clicked through by a person |
| P1 | Reproducible publish: checksums, manifest, build receipt | complete | A1, U1 | cmd:`Publish-FollowerForge.ps1` twice, same hash | cmd:`Publish-FollowerForge.ps1 -SkipTests` x2 @ cdab15e (+ the script change committed in eb4fbae) exit=0, sha256 923f98c6... both runs |
| P2 | Docs, changelog, STATE, release v4.0.0, issue and PR replies | complete | all | cmd:`gh release view v4.0.0` | cmd:`tools/Verify.ps1` @ 6f9c062 exit=0, 897/897; CI and all checks green on 6f9c062; 0 open alerts; release v4.0.0 published; downloaded zip sha256 07f9205e... equals the local build (built twice, same hash); extracted zip: `doctor --json` exit=0, window stayed up 12 s |

## Decisions

- Snapshot folders end with 3.9.0. Git tags are the rollback. The 30 old folders were removed on
  2026-12-05 (owner agreed); tag `history-version-folders` holds the last commit with them.
- "Level 100+" (Nexus, 2026-11-15) matches the pre-3.8.0 double-scaled multiplier (16.96 x player
  level). `FollowerCompiler.cs` writes the multiplier once since 3.8.0; a rebuild or `repair` fixes it.
- "Runs on the spot" was speed multiplier 0 (fixed 3.8.0). One report traced it to a pair of boots;
  not reproducible without the item.

## Findings (baseline 2026-12-04, commit 4700efb)

- Tests: 674/674, 672/674, 674/674 over three runs. Intermittent:
  `Phase4Tests.SharedHubFollower_MastersTheHub`,
  `FollowerToolsTests.Pack_RefusesTwoFollowersWithTheSamePlugin_AndWritesNothing`.
- `FieldMigrationLedgerTests` reads a frozen snapshot folder by relative path.
- CLI: `--help` prints "Unknown command" and exits 2; no JSON output on any command but `env --json FILE`;
  log lines share stdout with results.
- `LocationScanner.IsBaseGame` skips Skyrim.esm and the DLC, and `SpawnLocation.Placeable` rejects
  outdoor grid cells: 178 places on a reporter's load order, one of them vanilla.
- Working tree 7.05 GB, of which 6.77 GB was bin/obj/dist inside frozen snapshot folders.
- Outdated: Avalonia 12.1.6 -> 12.2.1, Serilog 4.4.0 -> 4.4.2, Serilog.Sinks.File 7 -> 8,
  Serilog.Sinks.Console 6.1.1 -> 6.1.2, xunit runner/mtp-off patch updates. No vulnerable packages.
