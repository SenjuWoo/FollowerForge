<div align="center">

![FollowerForge: a gold shield with a follower figure on a dark background, with the tagline 'Read your Vortex or MO2 load order and build an installable Skyrim follower. No Creation Kit.'](docs/presentation/hero.png)

[![CI](https://github.com/SenjuWoo/FollowerForge/actions/workflows/ci.yml/badge.svg)](https://github.com/SenjuWoo/FollowerForge/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/SenjuWoo/FollowerForge?label=release&color=e5bc69&labelColor=101114)](https://github.com/SenjuWoo/FollowerForge/releases/latest)
[![.NET 10](https://img.shields.io/badge/.NET-10-8faee8?labelColor=101114)](src/Directory.Build.props)
[![Windows x64](https://img.shields.io/badge/Windows-x64-aaa9a4?labelColor=101114)](#requirements)
[![License: MIT](https://img.shields.io/badge/license-MIT-d5a84b?labelColor=101114)](LICENSE)

**[Download](https://github.com/SenjuWoo/FollowerForge/releases/latest)** · **[Quick start](#quick-start)** · **[Your followers](#your-followers)** · **[Command line](#command-line)** · **[How it works](#how-it-works)** · **[Status](docs/STATUS.md)** · **[Changelog](CHANGELOG.txt)**

</div>

FollowerForge is a Windows app that builds custom Skyrim SE/AE followers without the Creation
Kit. It reads the load order you already have in Vortex or Mod Organizer 2: every race, voice,
outfit, armour piece and place your mods add. You pick who she is, how she looks, sounds, fights,
dresses and where she waits. It writes an ESPFE follower plugin with her RaceMenu face, packaged
as a mod you install like any other. Before anything is packaged, the written plugin is read back
and checked: its header, masters and groups by the ship gate, its NPC values by the build.

FollowerForge itself is **not** a Skyrim mod. Do not install the application into Skyrim
`Data`, Vortex or MO2 as game content; install only the follower packages it builds.

## What you get

- **Your own load order, not a fixed list.** Races, voices, outfits, armour, combat styles and spawn places come from the plugins you have enabled, with FormIDs shown so items with the same name can be told apart.
- **A face that survives.** RaceMenu **Export Head** NIF/DDS files become the follower's FaceGen, with the tint written where the engine reads it and every head part listed by slot, FormID and EditorID.
- **Plugins that load.** An ESPFE (HEDR 1.71, light-flagged) that only names the masters it needs. The ship gate refuses undeclared masters and records or groups that overrun their declared size; the build also refuses a speed multiplier or height of 0 and a level multiplier that does not match what you asked for.
- **Packages that do not conflict.** The plugin and FaceGen go where the game reads them. Notes go under `Data\FollowerForge\<plugin>\`, so two followers never overwrite each other in Vortex or MO2.
- **Your followers in one place:** open, rebuild with the current version, pack several into one zip, or repair an old plugin whose profile is gone.
- **Character depth.** A character sheet and journal, lines that depend on the moment (place, time, weather, health, quest progress and more), remarks on events such as entering a place or levelling up, and affinity that grows with time together.
- **Places from the base game.** The scan reads Skyrim and its DLC as well as your mods, so inns, farms, cities and landmarks are there, each with a category.
- **Window and command line.** The window opens on your followers and walks one follower through nine pages, story and lines included. The command line runs the same engine for scripted and batch builds, and every command can return JSON.
- **Read-only where it matters.** Game `Data`, saves, Vortex deployment data and MO2 profiles are never written. Game `Data` and the saves folder are refused as an output folder.

![FollowerForge Home in the Obsidian Gold theme: a slim rail lists the pages with a status dot each, and the centre shows the built followers as cards with Open, Rebuild and more actions, plus New follower and the rebuild, pack and repair tools](docs/images/app-hero.png)

<sub>Home with five built followers, rendered headlessly from the 4.0.0 tree with sample data.</sub>

![Terminal: FollowerForge.Cli writes a sample profile, builds the follower Aria Forge on the Whiterun plaza into a temp folder (NPC 000800, master Skyrim.esm, SHIP_GATE_PASS HEDR 1.71 with 11 records, ESL true, base game only), verify re-reads the plugin and prints PLUGIN OK, and list shows one follower that needs no rebuild](docs/presentation/screenshot-cli-build.png)

## Quick start

Download the Windows x64 zip from the [latest GitHub release](https://github.com/SenjuWoo/FollowerForge/releases/latest). It is self-contained; no separate .NET install.

1. Extract the zip **anywhere outside Skyrim `Data`**.
2. Run `FollowerForge.exe`.
3. On **Home**, press **New follower** and pick a kit or start blank. **Next** walks the pages; the card on the right lists what is still missing.
4. Press **Build follower**.
5. Install the **generated** follower package with Vortex or MO2, enable its plugin, and deploy.

RaceMenu **Export Head** NIF/DDS files are required for a custom face. A slider-only preset without usable exported head geometry may not reproduce the face on an NPC.

Recommended face workflow: [FaceForge](https://github.com/SenjuWoo/FaceForge) → RaceMenu Export Head → FollowerForge.

### Your followers

**Home** shows everything you have already built as cards:

- **Open** puts a follower back into every page; **Open…** lists every follower you built and every
  saved draft. Change what you want, build again. **Save draft…** on Review & build saves without
  building.
- **Rebuild followers…** rebuilds them with the current version, each into the folder it is in
  now. Followers built before 3.8.0 carry a speed multiplier of 0, a height of 0 and a 16.96x level
  multiplier; the window tells you how many of yours do when it starts.
- **Make a follower pack…** puts several followers into one zip that installs as a single mod.
- **Repair a plugin…** fixes a follower plugin an older FollowerForge built when her profile is
  gone, for example one someone else shared. It writes a fixed copy and leaves the original alone.

A follower package installs its plugin and FaceGen files where the game reads them, and its notes
(build report, credits, test commands, rebuild profile) under `Data\FollowerForge\<plugin>\`, so
two followers never conflict.

### The window

- **Home**, then Identity, Look, Voice, **Story & lines**, Combat, Gear, Place and Review & build, each with a status dot
- A live **character card**: her chips, "n of m" ready, and every missing item as a link to the control that fixes it
- **Story & lines**: who she is, her lines grouped by the 28 triggers (search, filter, add, duplicate, delete), remarks on events with their timing, affinity and its named levels. Each line's conditions sit in a collapsed **When** section and read as one plain sentence in the list. Import/Export CSV or JSON, and **Copy authoring brief** for writing lines elsewhere and checking them with `fforge character validate`
- **Place**: about 4,000 places with category chips and counts; hostile places stay hidden until you ask for them
- **Review & build**: a check before building, grouped by what must be fixed, what to check and what is only information, with the fix for each
- **Expert Deck** for installed records (FormID + EditorID); Guided / Expert (`Ctrl+E`). Expert opens the catalogue; it does not hide fields
- Command palette (`Ctrl+K`); `Ctrl+0`–`Ctrl+8` jumps pages. Settings (gear icon) holds theme, mode, mod manager, paths and logs
- Five themes. Theme, experience, window size and which sections are open are stored separately from follower profiles
- Sex on Identity updates she/her or he/him. Gear lists show FormIDs so identically named items can be told apart

### Vortex and Mod Organizer 2

FollowerForge auto-detects Vortex first unless MO2 is preferred. The manager switch in Settings can change between them before or during indexing.

MO2 users can click **MO2 setup...** to pick the exact `ModOrganizer.ini` and profile, inspect resolved paths, save that selection, or return to automatic detection. Click **Paths...** for xVASynth and the built-mod output folder.

Vortex users can click **Vortex setup...** to pick their Vortex Skyrim SE folder (the one with `profiles\` and `mods\`), an optional mod staging folder and an optional Skyrim SE folder when detection cannot find them (for example a setup under `C:\games`). Leave the optional boxes empty for automatic detection; a failed discovery opens the same dialog with the saved values.

Empty path boxes keep automatic detection. Game `Data` and the Skyrim saves folder are refused as output. Saved GUI settings live under `%LOCALAPPDATA%\FollowerForge`. FollowerForge does **not** modify MO2 profile/INI files, Vortex deployment data, Skyrim `Data`, or saves.

Do not point FollowerForge at a houseCARL Vortex shim unless you intentionally override the safety gate.

Detailed MO2 notes: [`docs/MO2.md`](docs/MO2.md).

If something goes wrong, the window writes `%LOCALAPPDATA%\FollowerForge\logs\ui-*.log` and the command line writes `fforge-*.log` beside it. A plugin the index could not read is skipped and named in the status line.

## Command line

The release zip carries `cli\FollowerForge.Cli.exe`. Run it with no arguments to list every command. Every command takes `--json` and returns one JSON document; `--help` works on every command. Full reference: [docs/CLI.md](docs/CLI.md). Writing a character by hand or with an agent: [docs/CHARACTER-AUTHORING.md](docs/CHARACTER-AUTHORING.md), with a complete example in [docs/examples/character-full.json](docs/examples/character-full.json) and notes for agents in [AGENTS.md](AGENTS.md) and [docs/skill/SKILL.md](docs/skill/SKILL.md).

| Command or option | Purpose |
| --- | --- |
| `doctor` | Check the setup and print the log path |
| `capabilities` | List every command, option, exit code and record type as data |
| `schema profile` | The profile's JSON Schema |
| `env` | Print the detected environment |
| `index` | Rebuild the catalogue |
| `races` | Races she can be built as |
| `locations --category NAME` | Places, filtered by category (`--hostile` includes hostile ones) |
| `character new` / `validate` / `build` | Start, check and build a character profile |
| `lines export` / `import` | Her lines as CSV or JSON, and back |
| `sample-profile --out FILE` | Write a starter follower profile |
| `build --profile FILE` | Build from a profile, including a built follower's `rebuild-profile.json` |
| `list` | Followers you have built, and which need a rebuild |
| `rebuild [--only-needed] [--zip]` | Rebuild them in place with this version |
| `pack --out FILE.zip --builds DIR` | One installable zip from several followers |
| `repair --plugin FILE` | Fix a plugin an older version built, without its profile |
| `verify --plugin FILE` | Run the ship gate on any plugin |
| `--mo2-instance DIR` / `--mo2-profile NAME` | Exact MO2 instance and profile |
| `FFORGE_XVASYNTH` / `--xvasynth`, `FFORGE_PREFER_MO2=1`, `FFORGE_MO2_INSTANCE` | xVASynth override; try MO2 before Vortex; MO2 instance folder |

Records can be referenced by name as well as FormKey: `"edid:NordRace"`. The window's **MO2 setup...** and **Paths...** buttons (in Settings) cover the same MO2 and xVASynth settings.

## How it works

1. **Discover.** Finds Vortex or MO2, the active profile, the game folder and the enabled plugins, in load order. Nothing is written there.
2. **Index.** Reads every enabled plugin into a local SQLite catalogue (records and assets) plus a list of known places. A plugin that cannot be read is skipped and named.
3. **Choose.** The Studio window (or a profile JSON) sets identity, appearance, voice, her character sheet and lines, combat, outfit and placement. Choices refer to records by FormKey, so they survive load-order changes.
4. **Compile.** Writes a light-flagged follower plugin with Mutagen: NPC, placed reference, outfit, AI and the scripts for the features you picked. Her face comes from the RaceMenu head export, converted to FaceGen.
5. **Check.** Re-reads the written bytes. The ship gate checks the header, masters and group sizes; the build's validator checks NPC speed, height and level multiplier, the worldspace record and the FaceGen state. An error stops the build.
6. **Package.** Builds a mod folder (and optionally a zip) with the plugin at its root and the notes in `FollowerForge\<plugin>\`, plus a `rebuild-profile.json` so the follower can be reopened later.

What has been checked, and what still needs an in-game pass, is listed in [docs/STATUS.md](docs/STATUS.md).

## Requirements

- Windows 10 or 11
- Skyrim Special Edition or Anniversary Edition
- Vortex or Mod Organizer 2
- RaceMenu for custom faces

Optional integrations include xVASynth, dialogue overhauls, High Poly Head, and FSMP when the selected follower assets require them.

## Build from source

The repository is one source tree: `src/`, `tools/` and `docs/` at the root. Git tags are the rollback. Needs the .NET 10 SDK.

```powershell
.\Build-FollowerForge.ps1
.\tools\Verify.ps1
.\Publish-FollowerForge.ps1
```

- `Build-FollowerForge.ps1` builds the app and the command line.
- `tools\Verify.ps1` is the one gate: build, tests, command-line smoke test, docs in step and a privacy scan. `-Quick` runs the fast part.
- `Publish-FollowerForge.ps1` reads the version from `VERSION.txt` and writes the zip, a `.sha256` file, a manifest, a package list and a build receipt into `dist\`. The same commit produces the same zip.

## Sharing generated followers

FollowerForge does not grant redistribution rights for third-party assets. Check every asset author’s permissions before uploading a generated follower.

## Changelog

- [CHANGELOG.txt](CHANGELOG.txt): the full history
- [docs/NOTES-BY-VERSION.md](docs/NOTES-BY-VERSION.md): short notes for 3.7.0 to 4.0.0
- [docs/STATUS.md](docs/STATUS.md): what is verified and what is not

## Credits

Skyrim, Vortex, Mod Organizer 2, RaceMenu, and related names belong to their owners. This project is unofficial.

## License

[MIT](LICENSE)
