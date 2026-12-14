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
| F7 | Version 4.0.1, changelog, Nexus text, STATE/STATUS/PLAN; push, CI, release v4.0.1 | in-progress | F1-F6 | cmd:`gh release view v4.0.1` | pending |

## Decisions

- See `DECISIONS.md` 2026-12-14. Rollback: tag `v4.0.0` (commit 6f9c062).
