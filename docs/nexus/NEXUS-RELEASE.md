# FollowerForge — Nexus release kit

| | |
|--|--|
| **Version** | 4.1.1 |
| **Upload** | `FollowerForge-4.1.1-win-x64.zip` (7 entries, self-contained) |
| **Size** | 100782451 bytes |
| **SHA-256** | `9790b92a93a337c4c7d54269889d30dc9ab06aa81229a9574d82a77be0edca7d` |
| **Source revision** | `c81880d9a40fbe0b3a3e53a23801ba7158b37f37` |
| **GitHub** | https://github.com/SenjuWoo/FollowerForge/releases/tag/v4.1.1 (Latest) |

This is an out-of-game Windows tool. It is **not** a Skyrim mod: do not install it into `Data`,
Vortex or MO2. Only the follower package it generates is installed as a mod.

The GitHub release is published; the Nexus page update is the owner's. If the mod page still
lists an older version, paste the changelogs it missed oldest first (`NEXUS-CHANGELOG-4.0.1.txt`,
`NEXUS-CHANGELOG-4.0.2.txt`, `NEXUS-CHANGELOG-4.0.3.txt`, then `NEXUS-CHANGELOG-4.1.0.txt`) so the changelog covers everything
since the last upload.

## Page copy

- **Changelog field:** paste `docs/nexus/NEXUS-CHANGELOG-4.1.1.txt` (plain text, paste as-is).
  If the page skipped 4.1.0, 4.0.3, 4.0.2 or 4.0.1, put those files above it, oldest first.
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
(Get-FileHash 'dist\FollowerForge-4.1.1-win-x64.zip' -Algorithm SHA256).Hash
# expect 9790B92A93A337C4C7D54269889D30DC9AB06AA81229A9574D82A77BE0EDCA7D
```

The same zip is an asset on the GitHub release; the downloaded asset was checked against this
hash (100,782,451 bytes) and its extracted `cli\FollowerForge.Cli.exe doctor --json` exited 0
(version 4.1.1, 0 failed checks).

## Notes

- Rebuild a follower to pick up the 4.0.1 fixes. A plugin already built keeps its old values.
- The 4.0.2 fix is verified by tests and against a real Skyrim SE install with a vanilla-only MO2
  profile; the reporter's full 555-plugin profile was not available. GitHub issue #2 (displaced
  hair) stays open until someone confirms the Faster HDT-SMP repair in game.
