# FollowerForge — Nexus release kit

| | |
|--|--|
| **Version** | 4.0.2 |
| **Upload** | `FollowerForge-4.0.2-win-x64.zip` (5 files, self-contained) |
| **Size** | 100508775 bytes |
| **SHA-256** | `e91bff5b4253c896ea49ce58dbd7e16c803c1aca1a97f0721fadf88285804276` |
| **Source revision** | `53dec5df8542338af4d10596d352b2d891dd249d` |
| **GitHub** | https://github.com/SenjuWoo/FollowerForge/releases/tag/v4.0.2 (Latest) |

This is an out-of-game Windows tool. It is **not** a Skyrim mod: do not install it into `Data`,
Vortex or MO2. Only the follower package it generates is installed as a mod.

The GitHub release is published; the Nexus page update is the owner's. If the mod page still
lists 4.0.0 or an older version, paste `NEXUS-CHANGELOG-4.0.1.txt` first, then
`NEXUS-CHANGELOG-4.0.2.txt` so the changelog covers everything since the last upload.

## Page copy

- **Changelog field:** paste `docs/nexus/NEXUS-CHANGELOG-4.0.2.txt` (plain text, paste as-is).
  If the page skipped 4.0.1, put `docs/nexus/NEXUS-CHANGELOG-4.0.1.txt` above it.
- **Comment replies:** `docs/nexus/NEXUS-REPLIES-4.0.2.md` answers the 193-places MO2 report
  (no vanilla interiors, 0 with vanilla only); the 4.0.1 replies stay in
  `docs/nexus/NEXUS-REPLIES-4.0.1.md`.
- **Description field:** unchanged; there is no new version number or date to add there.
- Worth a sticky post: Mod Organizer 2 users should update to 4.0.2, click **Rescan** on the
  Place page (or run `fforge locations --scan`) to rebuild the place library, and run
  `fforge index` once on the command line so catalogue and picker names stop falling back to
  EditorIDs.

## Same-hash check before uploading

```powershell
(Get-FileHash 'dist\FollowerForge-4.0.2-win-x64.zip' -Algorithm SHA256).Hash
# expect E91BFF5B4253C896EA49CE58DBD7E16C803C1ACA1A97F0721FADF88285804276
```

The same zip is an asset on the GitHub release; the downloaded asset was checked against this
hash (100,508,775 bytes) and its extracted `cli\FollowerForge.Cli.exe doctor --json` exited 0
(version 4.0.2, 0 failed checks).

## Notes

- Rebuild a follower to pick up the 4.0.1 fixes. A plugin already built keeps its old values.
- The 4.0.2 fix is verified by tests and against a real Skyrim SE install with a vanilla-only MO2
  profile; the reporter's full 555-plugin profile was not available. GitHub issue #2 (displaced
  hair) stays open until someone confirms the Faster HDT-SMP repair in game.
