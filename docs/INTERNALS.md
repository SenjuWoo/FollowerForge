# FollowerForge internals

Facts about the files FollowerForge reads and the rules its builds follow. The code is the reference;
this page is for finding your way in.

## Vortex

- `Data\vortex.deployment.json` maps every deployed file to its staging mod folder (`relPath`, `source`).
  It can be close to 100 MB, so it is streamed, never loaded whole. Leftover `*.tmp` copies are ignored.
- With `hardlink_activator`, a deployed file and its staging file are the same file. Both are read-only here:
  writing to either would change the user's install.
- The active profile is stored in a LevelDB that is unsafe to read while Vortex runs. Instead, the profile
  whose `plugins.txt` matches `%LOCALAPPDATA%\Skyrim Special Edition\plugins.txt` is the active one.
- `plugins.txt` marks enabled plugins with `*`; `loadorder.txt` is the full order without marks and can leave
  out the base-game masters.

## RaceMenu

- A preset (`.jslot`) names head parts, colours, morphs and its masters (`mods`). It does not hold the finished
  head: that is the exported mesh and tint (`<name>.nif`, `<name>.dds`), which a follower needs.
- Mesh and preset names differ in practice (`_head`, `_Replacer`, `Sculpt`, spaces), so they are matched loosely.
- An exported head is `BSFadeNode` with `BSDynamicTriShape` geometry, version 20.2.0.7.

## Builds

- Every write goes through `WriteGuard`, which refuses paths in the game, staging and mod-manager folders.
- A build runs in `workspace\.staging\<id>`, is validated, then moved to `workspace\builds\<name>`.
- The same profile on the same load order gives the same bytes: FormIDs come from a fixed record order.
- FaceGen edits only the tint path (shader slot 6) and what it can explain; unknown blocks are kept, and the
  file is reopened and checked. When that is not safe the build writes a Creation Kit hand-off report.
- Voice files of the big voice packs live only inside BSA archives, so loose-file checks are not enough.
