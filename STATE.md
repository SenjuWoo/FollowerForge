# FollowerForge state

- **Released:** 4.1.1, tag `v4.1.1` (c81880d9), GitHub Latest, 2026-12-25; zip SHA-256
  `9790b92a93a337c4c7d54269889d30dc9ab06aa81229a9574d82a77be0edca7d`, 100,782,451 bytes. Rollback: `v4.1.0`.
- **4.1.1:** Mutagen 0.55.0, Avalonia 12.2.2, combat topics in the Detection category.
- **Nexus:** not updated for 4.x by any record here; the owner uploads (`docs/nexus/NEXUS-RELEASE.md`).
- **Not proven in game:** nothing since 4.0.0 (`docs/STATUS.md`, "Not claimed").

## Build, check, run

```powershell
.\tools\Verify.ps1 -Quick        # while iterating
.\tools\Verify.ps1               # the gate; last line is JSON with a failures list
.\Publish-FollowerForge.ps1      # release zip, checksum, manifest, package list, receipt in dist\
dotnet run --project src\Ui -c Release
dotnet run --project tools\UiScreenshots -c Release -- tools\UiScreenshots\shots 12   # window review
```

Logs: `%LOCALAPPDATA%\FollowerForge\logs`. Health: `fforge doctor --json`.

## Release

Version in `VERSION.txt` and `src/Directory.Build.props`, `CHANGELOG.txt`, `docs/STATUS.md`; full
`Verify.ps1`; push `main`, wait for CI and CodeQL on that commit, check alerts; `Publish-FollowerForge.ps1`;
`gh release create v<version>` with the five `dist\FollowerForge-<version>-*` files; download the zip, compare
its hash and run `cli\FollowerForge.Cli.exe doctor --json` from it; then update `docs/nexus/NEXUS-RELEASE.md`.

## Known limits

- Commentary: a location remark is skipped if she loads more than about 3 seconds after the player, and the
  cooldown starts even when no line passed its conditions.
- Without a catalogue, head-part meshes in archives cannot be found, so `FACEGEN_SMP_SOURCE_MISSING` can name a
  base-game part.
- The MO2 names fix of 4.0.2 was proven on a vanilla-only MO2 profile, not on the reporter's 555 plugins.
- The Vortex setup dialog and the window's pickers were tested headlessly, not clicked by a person.

## Next

`PLAN.md`.
