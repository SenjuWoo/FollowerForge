# FollowerForge - notes for AI agents

FollowerForge builds standalone Skyrim Special Edition followers (plugin, FaceGen head, voice,
scripts, installable zip) from a JSON profile. .NET 10: Avalonia window (`src/Ui`), command line
`fforge` (`src/Cli`), engine in `src/BuildPipeline`, `src/SkyrimRecords`, `src/FaceGen`, `src/Domain`.

## Making a follower

Use the CLI, not the window, and read facts from it instead of guessing FormKeys or paths:
`docs/skill/SKILL.md` is the workflow, `docs/CLI.md` the reference, `fforge capabilities --json`
the contract, `fforge schema profile --json` the profile shape. Every command takes `--json` and
returns one envelope; exit codes are fixed (0 ok, 2 usage, 4 missing prerequisite, 6 gate failed).

## Working on the code

```powershell
dotnet build src/FollowerForge.slnx -c Release --nologo -v q   # must stay at 0 warnings
dotnet test src/Tests -c Release
.\tools\Verify.ps1 -Quick    # while iterating
.\tools\Verify.ps1           # before a commit you keep; last line is JSON {"failures":[...]}
.\Build-FollowerForge.ps1    # clean build + tests + CLI boot check
```

- Ownership and layout: `WORKSPACE_OWNERSHIP.md`. Plan: `PLAN.md` (task table with evidence).
  Progress: `STATE.md`. Decisions: `DECISIONS.md`. Changes: `CHANGELOG.txt`. Version:
  `VERSION.txt` and `src/Directory.Build.props`.
- One source tree at the root (`src/`). The `Follower Forge 3.x` / `FollowerForge 3.x` folders are
  frozen history: never edit them, never add a new version folder. Git tags are the rollback.
- The CLI is table-driven: add a command in `src/Cli/Core/CommandTable.cs` (options, examples,
  exit codes) with its handler under `src/Cli/Commands/`, then regenerate the reference in
  `docs/CLI.md` (`fforge help --markdown`). Help, `capabilities` and `schema` must not load
  Mutagen, SQLite or NiflySharp (`FFORGE_TRACE_ASSEMBLIES=1` lists what loaded).
- New `RecordRef` fields in the profile need an entry in `ProfileReferenceTypes.Expected`
  (`src/BuildPipeline/ProfileReferenceResolver.cs`); a test fails until they have one.
- Tests run in-process and table-driven; add a case to a table rather than a test per command.
- Game data and mod-manager folders are read-only inputs. Builds write to the workspace folder.
- Comments explain non-obvious reasons. Commit messages are plain, with no attribution trailers.
- Public text (README, docs, changelog, release notes) carries no personal names, machine paths
  or home folders, and no AI, model or vendor names. `tools/Verify.ps1` scans tracked files for
  home folders, the current login and machine name, e-mail addresses and credentials.
