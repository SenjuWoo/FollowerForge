# FollowerForge — Nexus release kit

| | |
|--|--|
| **Version** | 4.0.1 |
| **Upload** | `FollowerForge-4.0.1-win-x64.zip` (5 files, self-contained) |
| **Size** | 99996020 bytes |
| **SHA-256** | `16e1982014fffab7f8475282822e23f8487467213390e09e75d078ebe6f82398` |
| **Source revision** | `117dff589ac0e0da25e8e5c6b599f1fe175100b3` |
| **GitHub** | https://github.com/SenjuWoo/FollowerForge/releases/tag/v4.0.1 (Latest) |

This is an out-of-game Windows tool. It is **not** a Skyrim mod: do not install it into `Data`,
Vortex or MO2. Only the follower package it generates is installed as a mod.

The GitHub release is published; the Nexus page update is the owner's. If the mod page still
lists 4.0.0 or an older version, paste `NEXUS-CHANGELOG-4.0.0.txt` first, then
`NEXUS-CHANGELOG-4.0.1.txt` so the changelog covers everything since the last upload.

## Page copy

- **Changelog field:** paste `docs/nexus/NEXUS-CHANGELOG-4.0.1.txt` (plain text, paste as-is).
  If the page skipped 4.0.0, put `docs/nexus/NEXUS-CHANGELOG-4.0.0.txt` above it.
- **Comment replies:** `docs/nexus/NEXUS-REPLIES-4.0.1.md` has ready replies for the 4.0.0
  comment reports (skin colour, dark hair, High Poly Head complexion, multi-select, mage combat
  style, Vortex folder, rebuild reset, SMP hair).
- **Description field:** unchanged; there is no new version number or date to add there.
- Worth a sticky post: followers built with 4.0.0 or earlier should be rebuilt to get the skin
  tone, tint-layer and hair-brightness fixes, and command-line users should run `fforge index`
  once after updating.

## Same-hash check before uploading

```powershell
(Get-FileHash 'dist\FollowerForge-4.0.1-win-x64.zip' -Algorithm SHA256).Hash
# expect 16E1982014FFFAB7F8475282822E23F8487467213390E09E75D078EBE6F82398
```

The same zip is an asset on the GitHub release; the downloaded asset was checked against this
hash and its extracted `cli\FollowerForge.Cli.exe doctor --json` exited 0 (version 4.0.1, 16
checks, 0 failed).

## Notes

- Rebuild a follower to pick up the fixes. A plugin already built keeps its old values.
- Nothing in 4.0.0 or 4.0.1 has been confirmed in game. GitHub issue #2 (displaced hair) stays
  open until someone confirms the Faster HDT-SMP repair in game.
