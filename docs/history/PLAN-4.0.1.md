# FollowerForge 4.0.1 plan

Goal: fix what 4.0.0 regressed or left unexplained in user reports — skin/tint colours, hair
brightness, complexions dropped from presets without a headTexture, pickers that needed Ctrl,
a mage who fights with fists, a Vortex folder auto-detection cannot find, and reopened followers
losing their look — then release 4.0.1. Earlier plans: `docs/history/PLAN-4.0.0.md`,
`docs/history/PLAN-through-3.9.md`.

Status values: `pending`, `in-progress`, `complete` (Verify passed; Evidence records the command,
commit and exit code), `blocked`.

| ID | Task | Status | Depends on | Verify | Evidence |
|----|------|--------|-----------|--------|----------|
| F1 | Skin and tint layers: map RaceMenu tint-slot numbers to the winning race's tint-mask indices; write QNAM alpha 0 with the skin tone's RGB | complete | - | cmd:`dotnet test src/Tests -c Release --filter FollowerOptionsTests` | cmd:`tools/Verify.ps1` (full) exit=0, 921/921; real load order build `FF_TintCheck.esp`: TintLayers slot 0 -> index 24, slot 3 -> index 28, QNAM A=0 R=171 G=158 B=150; unit + written bytes only |
| F2 | Hair tint written at twice the HairColor record's RGB, clamped at 1.0 | complete | - | cmd:`dotnet test src/Tests -c Release --filter SmpHeadRepairTests` | cmd:`tools/Verify.ps1` (full) exit=0; theory covers doubling and clamp; not seen in game |
| F3 | Complexion fallback by `faceTextures` paths: catalogue stores TextureSet slots (index version 3), exact set beats superset, FTST pinned; `fforge index` rebuilds old catalogues | complete | - | cmd:`dotnet test src/Tests -c Release --filter AppearanceTextureTests` | cmd:`tools/Verify.ps1` (full) exit=0; real load order `index --if-stale` rebuilt 2,993 plugins / 363,351 records; build matched `000800:Shard Companion.esp` and wrote HeadTexture=000800:Shard Companion.esp; not seen in game |
| F4 | Multi-select lists toggle on a plain click; mage guidance on the Combat and Gear pages | complete | - | cmd:`dotnet test src/Tests -c Release --filter DeselectionTests` | cmd:`tools/Verify.ps1` (full) exit=0; XAML guard test; not clicked by a person |
| F5 | Vortex setup dialog, `vortex-settings.json` and discovery overrides (Vortex folder, staging, game folder) | complete | - | cmd:`dotnet test src/Tests -c Release --filter VortexSetupTests` | cmd:`tools/Verify.ps1` (full) exit=0; dialog not clicked by a person |
| F6 | Reopen keeps the appearance: `_head` suffix recognised, stand-in face row for an unscanned export, Start from a kit clears the opened follower | complete | - | cmd:`dotnet test src/Tests -c Release --filter FollowerReopenTests` | cmd:`tools/Verify.ps1` (full) exit=0 |
| F7 | Version 4.0.1, changelog, Nexus text, STATE/STATUS/PLAN; push, CI, release v4.0.1 | complete | F1-F6 | cmd:`gh release view v4.0.1` | commit 117dff589ac0e0da25e8e5c6b599f1fe175100b3 pushed; CI `xunit suite (latest snapshot)` and CodeQL completed success; 0 open Dependabot/code-scanning/secret-scanning alerts; `Publish-FollowerForge.ps1` exit=0, `FollowerForge-4.0.1-win-x64.zip` 99996020 bytes sha256 16e1982014fffab7f8475282822e23f8487467213390e09e75d078ebe6f82398 (receipt commit=117dff5, uncommittedChanges=false, testsRun=true); `gh release create v4.0.1` exit=0 with 5 assets; tag resolves to 117dff5; downloaded zip hash/size match; extracted `cli\FollowerForge.Cli.exe doctor --json` exit=0, version 4.0.1, 16 checks, 0 failed |

## Decisions

- See `DECISIONS.md` 2026-12-14. Rollback: tag `v4.0.0` (commit 6f9c062).
