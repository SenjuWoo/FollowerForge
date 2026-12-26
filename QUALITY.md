# Quality assessment

How good the current version really is, scored from evidence. "Done" means the
tasks are finished; this file says whether the result is good. Re-assess after
every release or any change that touches what is scored here.

Version: 4.1.1
Commit: 042f57d023c8
Date: 2026-12-25
Assessor: owner session; scores from the full gate, the plugin bytes compared with 4.1.0 and with Skyrim.esm, and the recorded 4.0.x and 4.1.0 checks
Verdict: usable-with-gaps
Bar: a hand-made standalone follower from a Nexus author (Creation Kit plus RaceMenu head export)

| Dimension | Score | Evidence |
|---|---|---|
| Plugin correctness | 4 | cmd: tools/Verify.ps1 931/931, 0 warnings; compared: a dialogue plugin differs from 4.1.0 in one byte, the category, which now equals Skyrim.esm's; run (4.1.0): template follower built on a load order of 3,007 plugins, ship gate PASS, only Skyrim.esm as master |
| In-game result (face, tint, placement, commentary) | 3 | file: docs/STATUS.md lists what is unproven; nobody has recruited a follower built since 4.0.0 |
| Agent and script surface | 4 | run: doctor, capabilities (under 8 KB), index, character new, validate, build --zip, search, faces, two wrong calls (exit 2 with the right call in the error); cmd: schema describes the profile, pinned by a test |
| Mod-manager support | 3 | run: Vortex on a real install; MO2 only on a vanilla profile (recorded at 4.0.2) |
| Window | 3 | run (4.0.1): rendered and driven headlessly, not clicked by a person; not re-checked for 4.1.x (Avalonia 12.2.2) |
| Packaging | 4 | run (4.0.3): downloaded asset hash equal, doctor exit 0 from the extracted zip; 4.1.1 is not packaged yet |

Scores: 1 broken, 2 works in part, 3 works with clear gaps, 4 good with small
gaps, 5 matches the bar. A 4 or 5 needs evidence from running, seeing or
comparing the result, not from reading the code. The verdict can be no better
than the lowest score allows.

## Weakest points
- The in-game look of a follower built by 4.x is unproven.
- MO2 has never been checked on a large modded profile.

## Not checked
- The 4.1.1 release zip, the window after this change, anything in game.

## Next to raise the score
- One follower from a RaceMenu head, recruited in game (PLAN).
