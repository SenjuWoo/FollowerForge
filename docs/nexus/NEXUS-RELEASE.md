# FollowerForge — Nexus release kit

| | |
|--|--|
| **Version** | 4.0.3 |
| **Upload** | `FollowerForge-4.0.3-win-x64.zip` (5 files, self-contained) |
| **Size** | 100511382 bytes |
| **SHA-256** | `a817b2ff633b2f5f05c284bf574c3c7eca5f1ef42de751f65d37943e5b3a92bc` |
| **Source revision** | `3591d138e4b7fc8880e06862467fe5625e79afb0` |
| **GitHub** | https://github.com/SenjuWoo/FollowerForge/releases/tag/v4.0.3 (Latest) |

This is an out-of-game Windows tool. It is **not** a Skyrim mod: do not install it into `Data`,
Vortex or MO2. Only the follower package it generates is installed as a mod.

The GitHub release is published; the Nexus page update is the owner's. If the mod page still
lists an older version, paste the changelogs it missed oldest first (`NEXUS-CHANGELOG-4.0.1.txt`,
`NEXUS-CHANGELOG-4.0.2.txt`, then `NEXUS-CHANGELOG-4.0.3.txt`) so the changelog covers everything
since the last upload.

## Page copy

- **Changelog field:** paste `docs/nexus/NEXUS-CHANGELOG-4.0.3.txt` (plain text, paste as-is).
  If the page skipped 4.0.2 (or 4.0.1), put those files above it, oldest first.
- **Comment replies:** `docs/nexus/NEXUS-REPLIES-4.0.2.md` answers the 193-places MO2 report
  (no vanilla interiors, 0 with vanilla only); the 4.0.1 replies stay in
  `docs/nexus/NEXUS-REPLIES-4.0.1.md`.
- **Description field:** unchanged; there is no new version number or date to add there.
- Worth a sticky post: Mod Organizer 2 users should update to 4.0.2 or later, click **Rescan** on the
  Place page (or run `fforge locations --scan`) to rebuild the place library, and run
  `fforge index` once on the command line so catalogue and picker names stop falling back to
  EditorIDs.

## Same-hash check before uploading

```powershell
(Get-FileHash 'dist\FollowerForge-4.0.3-win-x64.zip' -Algorithm SHA256).Hash
# expect A817B2FF633B2F5F05C284BF574C3C7ECA5F1EF42DE751F65D37943E5B3A92BC
```

The same zip is an asset on the GitHub release; the downloaded asset was checked against this
hash (100,511,382 bytes) and its extracted `cli\FollowerForge.Cli.exe doctor --json` exited 0
(version 4.0.3, 0 failed checks).

## Notes

- Rebuild a follower to pick up the 4.0.1 fixes. A plugin already built keeps its old values.
- The 4.0.2 fix is verified by tests and against a real Skyrim SE install with a vanilla-only MO2
  profile; the reporter's full 555-plugin profile was not available. GitHub issue #2 (displaced
  hair) stays open until someone confirms the Faster HDT-SMP repair in game.
