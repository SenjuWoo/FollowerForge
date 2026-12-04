# FollowerForge workspace ownership

- Authoritative project root: this Git working tree.
- Owner: the repository maintainer.
- Git remote: `https://github.com/SenjuWoo/FollowerForge`, default branch `main`.
- Source: one tree. `src/` (the solution), `tools/`, `docs/`. The version is in `VERSION.txt` and
  `src/Directory.Build.props`.
- Rollback: Git tags (`v3.9.0` is the last release before the single tree). `dist/` is ignored
  build output.
- The project used to keep one folder per version (`FollowerForge 3.x.y`). They were removed on
  2026-12-05; the tag `history-version-folders` is the last commit that holds them. Do not add
  version folders.
- Read-only: the game's `Data` folder, mod-manager staging, saves, installed tools.
- State: `STATE.md`. Plan: `PLAN.md`. Decisions: `DECISIONS.md`. Agent entry point: `AGENTS.md`.
