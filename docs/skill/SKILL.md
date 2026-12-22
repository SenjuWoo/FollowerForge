---
name: followerforge
description: Build a standalone Skyrim SE follower with the FollowerForge CLI (fforge) - from a character brief to a validated profile, an installable zip and a pack. Use when asked to make, edit, validate, rebuild or package a FollowerForge follower.
---

# FollowerForge follower workflow

Drive `fforge` (`FollowerForge.Cli.exe`) with `--json` on every call. Each call prints one
envelope `{ok, command, version, data, findings, error{code,message,hint,example}}`. Read facts
from it - FormKeys, EditorIDs, voices, places - never guess them. On `ok:false` run the call in
`error.example` or apply `error.hint`, then retry. Exit codes: 0 ok, 2 usage (fix the call),
4 missing prerequisite, 5 build failed, 6 gate failed. `fforge <command> --help --json` documents
any command.

## 1. Check the machine

`fforge doctor --json`. Fix every `fail` check with its `fix`. `optional-missing` (xVASynth tools)
only means lines stay silent.

## 2. Catalogue

`fforge index --if-stale --json` (fast when the load order is unchanged).

## 3. Gather the brief

Ask only for what the brief leaves open; look up the rest:

- Face: `fforge faces --json` lists RaceMenu CharGen exports. Put the export name in
  `Appearance.CharGenExportName`, or build with `--face NAME`.
- Voice: `fforge voices --json` (voice types xVASynth can speak) and
  `fforge voice-coverage --text Female --json` (vanilla lines per voice type).
- Place: `fforge locations --text whiterun --json` -> `Placement.LocationId`.
- Records: `fforge search --type Armor --name "steel" --json`,
  `fforge search --editor-id NordRace --json`, `fforge races --json`.

## 4. Start from a template

```
fforge character new --name "Aria" --archetype mage --out aria.json --json
```

Archetypes: warrior, archer, mage, rogue, healer, spellsword. The file is complete and builds as is.

## 5. Edit the JSON

Property names are PascalCase and case-sensitive; `fforge schema profile --json` is the shape and says what each property does (30 KB, read it once).
Name any record by EditorID instead of FormKey: `{"FormKey": "edid:SteelSword"}`, or
`edid:Name@Plugin.esp` when two plugins share it. For dialogue, read
`docs/CHARACTER-AUTHORING.md` first; for bulk line edits use
`fforge lines export --file aria.json --out lines.csv` and
`fforge lines import --file aria.json --from lines.csv`.

## 6. Validate until clean

```
fforge character validate --file aria.json --json
```

Each failure in `data.failures` has a JSON pointer (`path`), a `code` and a `fix`. Fix every
failure; read the warnings. Exit 0 means it will build.

## 7. Build

```
fforge build --profile aria.json --zip --out ff-work --json
```

`--out` is the workspace; the follower lands in `ff-work/builds/<name>`. `data.zipPath` is the
installable mod; `data.manifestPath` lists every file. Build runs the step 6 checks first:
exit 6 means nothing was built and `data.failures` says why. Exit 5 means the build itself
failed; `findings` and `error` say what.

## 8. Pack (several followers into one mod)

```
fforge pack --out MyFollowers.zip --builds ff-work/builds --json
```

Packs every follower built into that workspace. `--follower DIR` (repeatable) packs only those;
`fforge list --json` shows the folders of followers built with the default workspace.

Report to the user: the zip path, the plugin name, warnings left, and anything still to do in game.
