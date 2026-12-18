# FollowerForge 4.0.2 plan

Goal: fix the Mod Organizer 2 report that the Places list held only 193 mod-placed spots, no
vanilla interiors or map markers, and 0 places with only Skyrim.esm and the DLCs enabled — then
release 4.0.2. Earlier plans: `docs/history/PLAN-4.0.1.md`, `docs/history/PLAN-4.0.0.md`,
`docs/history/PLAN-through-3.9.md`.

Status values: `pending`, `in-progress`, `complete` (Verify passed; Evidence records the command,
commit and exit code), `blocked`.

| ID | Task | Status | Depends on | Verify | Evidence |
|----|------|--------|-----------|--------|----------|
| M1 | MO2 plugin reads resolve localized strings: open plugins from their real mod folder or game Data (`LoadOrder.Import` factory; `CellSourceResolver`, `RecordResolver`, `VoiceCoverageScanner` take a path resolver) instead of the hardlink view that holds no `.strings` files or string archives | complete | - | cmd:`dotnet test src/Tests -c Release --filter Mo2LocationTests` | cmd:`tools/Verify.ps1` (full) exit=0, 925/925; vanilla-only MO2 profile on real Skyrim SE indexes 1,080 places (644 interior, 436 map markers) including The Bannered Mare; before fix: 0 places, 0 named markers |
| M2 | Base-game masters present on disk but missing from `loadorder.txt` are prepended (reindexed), as the game always loads them | complete | - | cmd:`dotnet test src/Tests -c Release --filter Mo2LocationTests` | cmd:`tools/Verify.ps1` (full) exit=0; empty-loadorder MO2 profile indexes base-game places |
| M3 | Diagnostics: warn when the scan read no base-game masters, or cells exist but no cell/marker names could be read; one-pass `Mo2PathResolver.ResolvePlugins` used by `Mo2DataView.Ensure` and the load-order import | complete | M1 | cmd:`dotnet test src/Tests -c Release --filter Mo2LocationTests` | cmd:`tools/Verify.ps1` (full) exit=0, 925/925 |
| M4 | Version 4.0.2, changelog, Nexus kit, STATE/STATUS/PLAN; push, CI, release v4.0.2 | complete | M1-M3 | cmd:`gh release view v4.0.2` | commit 53dec5df8542338af4d10596d352b2d891dd249d pushed; CI and CodeQL completed success on 53dec5d; 0 open Dependabot/code-scanning/secret-scanning alerts; `Publish-FollowerForge.ps1` exit=0, `FollowerForge-4.0.2-win-x64.zip` 100508775 bytes sha256 e91bff5b4253c896ea49ce58dbd7e16c803c1aca1a97f0721fadf88285804276 (receipt commit=53dec5d, uncommittedChanges=false, testsRun=true); `gh release create v4.0.2` exit=0 with 5 assets; tag resolves to 53dec5d; downloaded zip hash/size match; extracted `cli\FollowerForge.Cli.exe doctor --json` exit=0, version 4.0.2, failed 0 |

## Decisions

- See `DECISIONS.md` 2026-12-14 (4.0.2). Rollback: tag `v4.0.1` (commit 117dff5).

## Assumptions

- Mutagen resolves a plugin's `TranslatedString` values from `.strings` files and string archives
  in the plugin file's own folder; confirmed by probe (MO2 view: 0 named map markers; same view
  with `Skyrim - Interface.bsa` present: 362 named markers; real Data path: 436 named markers).
- The reporter's 193 places are the mod-placement spots whose names came from the catalogue or
  EditorID fallback, while base-game interiors and map markers were lost to null strings; the
  exact 555-plugin profile was not available to replay.

## Risks

- A mod that ships its plugin in one folder and its `Strings` files or string archive in a
  different (lower-priority) mod folder would still miss those strings; the vanilla game and
  standard mod layouts keep them together.
