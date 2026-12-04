# FollowerForge workspace ownership

- Authoritative project root: this Git working tree.
- Owner: the repository maintainer.
- Git remote: `https://github.com/SenjuWoo/FollowerForge`, default branch `main`.
- Source: one tree. `src/` (the solution), `tools/`, `docs/`. The version is in `VERSION.txt` and
  `src/Directory.Build.props`.
- Rollback: Git tags (`v3.9.0` is the last release before the single tree). `dist/` is ignored
  build output.
- The `Follower Forge 3.x.y` / `FollowerForge 3.x.y` folders are frozen copies of old releases from
  the time the project kept one folder per version. Nothing builds from them. Do not edit them and
  do not add new ones.
- Read-only: the game's `Data` folder, mod-manager staging, saves, installed tools.
- State: `STATE.md`. Plan: `PLAN.md`. Decisions: `DECISIONS.md`. Agent entry point: `AGENTS.md`.
