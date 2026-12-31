![SPT Data Diff](https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/assets/icon.svg)

# SPT Data Diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/TerribleTurtle/spt-data-diff)](https://github.com/TerribleTurtle/spt-data-diff/releases/latest)
[![NuGet](https://img.shields.io/nuget/v/SptDataDiff.Cli)](https://www.nuget.org/packages/SptDataDiff.Cli)

`spt-data-diff` is an offline CLI for Single Player Tarkov (SPT 3.11-5.0) mod authors. Point it at two SPT installs (or saved `.json.gz` snapshots) and your mod's source or config folder to list removed, broken, reparented, or modified 24-hex MongoIds and SPT config keys with `file:line` locations, English display names, and `before -> after` values.

## Sample output

Running `check` with `-o` writes the full Markdown report and prints a triage summary in your terminal:

```text
Wrote Markdown report (schemaVersion: 2) to 'C:\Dev\MyMod\porting-report.md'.
Status: Mod impact alerts detected (2 action required, 1 review, 0 informational).
Mod Impact: 6 file(s) scanned, 14/15 ID(s) verified, 3 alert(s).
  Action Required: 2 (Removed: 1, BrokenId: 0, Reparented: 1)
  Review Changes:  1 (Modified)
  Informational:   0 (NewWatchedDescendant)
Next: Open 'C:\Dev\MyMod\porting-report.md' for file:line provenance, before -> after deltas, and fix hints.
```

Inside the report, `## Mod Impact` groups findings by urgency:

```markdown
#### Action Required (2)

- **[Removed]** `100000000000000000000001` - Dorm room 206 key (Item) [src/LootConfig.cs:14]
  - Removed in after snapshot (Item: Dorm room 206 key).
  - **Fix hint:** Remove or replace this ID in your mod; it no longer exists in the target SPT version.
- **[Reparented]** `100000000000000000000002` - Custom armor plate (Item) [src/Plates.cs:28]
  - Item parent changed: Armor (100000000000000000000010) -> ArmorPlate (100000000000000000000011).
  - **Fix hint:** Verify any parent-category checks, subtree filters, or slot/container rules in your mod still match the new parent.

#### Review Changes (1)

- **[Modified]** `100000000000000000000003` - Factory exit key (Item) [src/Keys.cs:9]
  - items: MaxUses: 20 -> 40
  - economy: flea price: 45000 -> 65000 RUB (+20000 RUB, +44.44%)
  - **Fix hint:** Review the before -> after changes above to confirm your mod's assumptions or overrides are still valid.
```

## Quickstart

Examples use Windows PowerShell; Linux and macOS paths work the same way. Each SPT input accepts a live install folder (`C:\SPT`, `SPT_Data`, `SPT_Data\Server`, `SPT_Runtime\SPT_Data`, `Aki_Data\Server`, or `database\`) or a `.json.gz` snapshot.

### 1. Check your mod across an SPT update

From your mod's source or config root:

```powershell
cd C:\Dev\MyMod
spt-data-diff check "C:\SPT_417" "C:\SPT_500" -o ".\porting-report.md"
```

`check` defaults `[mod-dir]` to `.`, auto-loads `mod.watch.jsonc` when present, and skips its own `-o` and `--sarif` output files on re-runs.

### 2. Validate IDs right now without an old SPT folder

```powershell
spt-data-diff check "C:\SPT_500" "C:\SPT_500" --exit-code
```

Passing the same SPT folder twice checks every referenced 24-hex ID against your current database (`--exit-code` exits `1` when alerts exist).

### 3. Save a compact snapshot before deleting an old SPT install

```powershell
spt-data-diff snapshot "C:\SPT_500" "C:\Snapshots\spt_500.json.gz"
```

Snapshots stay under 10 MB and live outside your mod git repository so you can diff old SPT versions later.

## Install

Download `spt-data-diff-<version>-win-x64.zip` (a `linux-x64` archive is also published) from [GitHub Releases](https://github.com/TerribleTurtle/spt-data-diff/releases/latest) or [SP Mod Forge](https://sp-mod.com/mod/3568/spt-data-diff) and extract `spt-data-diff.exe` to a folder on your `PATH`. No .NET runtime required.

If you have the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), install the global tool from [NuGet.org](https://www.nuget.org/packages/SptDataDiff.Cli) instead:

```powershell
dotnet tool install --global SptDataDiff.Cli
# Update later:
dotnet tool update --global SptDataDiff.Cli
```

Offline `.nupkg` install: `dotnet tool install --global --add-source .\path-to-nupkg-dir SptDataDiff.Cli`.

## What it checks and what it skips

| Area | Checked | Not checked |
|---|---|---|
| Mod files | `.cs`, `.ts`, `.mts`, `.cts`, `.js`, `.mjs`, `.cjs`, `.json`, `.jsonc`, `.toml`, `.ini`, `.cfg`, `.yml`, `.yaml`, `.xml` (comment-stripped; skips `*.d.ts`, `*.d.mts`, `*.d.cts`, and `.sarif`) | Compiled `.dll` binaries (scan source/config folders, not `BepInEx\plugins`), C#/TypeScript API signatures, BepInEx/Harmony IL patches |
| Server data & IDs | 24-hex MongoIds across items, item sub-slots, clothing/customization templates, quests, quest conditions, quest variables, story chapters, traders, maps, handbook categories, hideout areas/recipes/customisations, weapon presets, suits, and prototypes; plus 9 `diff` sections (`items`, `economy`, `configs` including runtime `sptLogger*.json`, `locations`, `quests`, `traders`, `hideout`, `globals`, `bots`) | Procedural bot blobs skipped in `BotReader` (`appearance`, `firstName`, `lastName`, `weaponBuilds`, `equipmentBuilds`, `modWeights`, `difficulty`, `difficultyVariants`) and non-`Common` bot skills; non-English locales and arbitrary description/UI locale keys (`LocaleReader` retains English entity display names only) |
| Symbolic enums & custom IDs | `Traders.*`, `HideoutAreas.*`, unambiguous `QuestTpl.*`, category-gated `ItemTpl.*`, `ConfigTypes.*`, and C# `<Stem>Config` DI types; auto-suppresses common non-vanilla JSON self-IDs and C#/TS `NewId`/`CustomId`/`_id` initializers | `BaseClasses.*` without a watch profile (surfaced as hints or pre-populated into `watchedParents` by `init --detect`); ambiguous/unmatched `QuestTpl.*`/`ItemTpl.*`; arbitrary custom C#/TS hex constants outside self-ID initializers (add to `ignoredIds` or review commented `init --detect --from` candidates) |

## Going further

Full command flags, alert rules, and CI workflows live in [docs/REFERENCE.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/docs/REFERENCE.md):

- Watch profiles (`mod.watch.jsonc`): generate a starter profile with `spt-data-diff init` (matches [`examples/mod.watch.jsonc`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/examples/mod.watch.jsonc)) or pre-populate `scanDirs`, `watchedParents`, `watchedConfigs`, commented `watchedIds`, and commented `ignoredIds` candidates with `spt-data-diff init --detect --from "C:\SPT_500"`.
- Full 9-section changelog (`diff`): run `spt-data-diff diff <before> <after>` with `-s/--section`, `-p/--parent <idOrNodeName>` subtree slicing, and `--full` to expand capped Markdown tables and bulk property rollups.
- CI annotations and exit gating: emit GitHub Actions annotations (`-f github`), SARIF 2.1.0 (`-f sarif` or single-pass `--sarif <file>`), and alert-tier exit codes (`--fail-on action|review|any`, `--exit-code`, `--exit-on-alerts`).
- JSON v2 schemas: [`schemas/diff-report.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v2.schema.json) and [`schemas/watch-profile.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v2.schema.json).

Run `spt-data-diff --help` or `spt-data-diff <command> --help` for built-in CLI help.

## Companion tools

- [**`spt-id-lens`**](https://github.com/TerribleTurtle/spt-id-lens): Offline VS Code extension for inline ID names, hover stats, raw JSON, and category browsing using your local `SPT_Data` or `spt-data-diff` `.json.gz` v2 snapshots.
- [**`spt-preset-exporter`**](https://github.com/TerribleTurtle/spt-preset-exporter) ([Web App](https://spt-presets.terribleturtles.dev)): Browser-local tool that turns SPT profile weapon builds into `ItemPresets`, trader assort, quest reward, and WTT JSON you can validate with `spt-data-diff`.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (pure .NET 10 BCL, zero third-party runtime packages):

```powershell
dotnet build .\SptDataDiff.slnx -c Release
dotnet test .\SptDataDiff.slnx -c Release --no-build
dotnet pack .\src\SptDataDiff.Cli\SptDataDiff.Cli.csproj -c Release --no-build -o .\artifacts
dotnet tool install --global --add-source .\artifacts SptDataDiff.Cli
```

See [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/CONTRIBUTING.md) for dev workflow and live SPT smoke tests, and [CHANGELOG.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/CHANGELOG.md) for release notes.

## How this is built

AI writes the code; I handle the design, testing, and maintenance.

## Data policy & license

This repository ships zero BSG or SPT game files, locale dumps, snapshots, or hardcoded BSG MongoIds. Point the CLI at your local SPT folders or `.json.gz` snapshots.

Unofficial community tool. Not affiliated with, endorsed by, or sponsored by Battlestate Games or the SPT project; Escape from Tarkov is a trademark of Battlestate Games Limited.

MIT License. See [LICENSE](https://github.com/TerribleTurtle/spt-data-diff/blob/main/LICENSE).
