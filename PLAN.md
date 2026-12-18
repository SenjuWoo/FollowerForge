# FollowerForge 4.0.3 plan

Goal: take the open Dependabot updates (PRs 22-26), prove them with the gate and release 4.0.3,
since two of them are runtime libraries inside the release zip. Earlier plans:
`docs/history/PLAN-4.0.2.md`, `docs/history/PLAN-4.0.1.md`, `docs/history/PLAN-4.0.0.md`,
`docs/history/PLAN-through-3.9.md`.

Status values: `pending`, `in-progress`, `complete` (Verify passed; Evidence records the command,
commit and exit code), `blocked`.

| ID | Task | Status | Depends on | Verify | Evidence |
|----|------|--------|-----------|--------|----------|
| D1 | Dependabot: merge #25 (System.Drawing.Common 11.0.1, AssetIndex + SkyrimRecords), #23 (Microsoft.Data.Sqlite 11.0.1), #22 (Microsoft.NET.Test.Sdk 18.13.0); close #24 and #26 as duplicates of #25 | complete | - | cmd:`gh pr list --state all` | #25, #23, #22 merged (119c124, e2ea9c4, cd86b6f) after `xunit suite (latest snapshot)` passed on each head; #24, #26 closed with the reason |
| D2 | Version 4.0.3, changelog, Nexus kit, STATE/STATUS/PLAN; gate, push, CI, release v4.0.3 | in-progress | D1 | cmd:`gh release view v4.0.3` | pending |

## Decisions

- See `DECISIONS.md` 2026-12-18 (4.0.3). Rollback: tag `v4.0.2` (commit 53dec5d).

## Risks

- Library servicing releases only; no code path changes. The in-game tiers stay as 4.0.2 left
  them (`docs/STATUS.md`, "Not claimed").
