# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/TerribleTurtle/spt-data-diff)](https://github.com/TerribleTurtle/spt-data-diff/releases/latest)
[![NuGet](https://img.shields.io/nuget/v/SptDataDiff.Cli)](https://www.nuget.org/packages/SptDataDiff.Cli)

`spt-data-diff` is a .NET 10 CLI tool and library for Single Player Tarkov (SPT / Escape from Tarkov) modders. It snapshots SPT 3.11+ server data (auto-resolving SPT install roots, `SPT_Data`, 3.11 `SPT_Data/Server`, 5.0 `SPT_Runtime/SPT_Data`, and `database/` across SPT 3.11 through 5.0+), diffs version updates, and checks how updates affect a mod's referenced 24-hex MongoIds and SPT configs.

It tracks `items`, `economy`, `configs`, `locations`, `quests`, `traders`, `hideout`, `globals`, and curated `bots` using English names from `en.json`. Snapshots compress `SPT_Data` into a `< 10 MB` `.json.gz` file (`schemaVersion: 2`) so directory and snapshot diffs stay identical.

## Install

Download a standalone archive (`spt-data-diff-<version>-win-x64.zip`, `linux-x64`, or `osx-arm64`) plus `checksums.txt` from [GitHub Releases](https://github.com/TerribleTurtle/spt-data-diff/releases/latest) and extract the binary. No .NET runtime install is required.

Or install the global .NET tool from [NuGet.org](https://www.nuget.org/packages/SptDataDiff.Cli) (requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)):

```bash
dotnet tool install --global SptDataDiff.Cli
```

To install from the release `.nupkg` asset instead, run `dotnet tool install --global --add-source ./path-to-nupkg-dir SptDataDiff.Cli`.

## Quickstart

### 1. Snapshot `SPT_Data` outside your mod repo

Install `spt-data-diff`, then save a `.json.gz` baseline from your read-only SPT install or `SPT_Data` directory to a folder outside your mod repo (do not commit snapshots to git). If upgrading from `0.1.x`–`0.3.0`, re-run `snapshot` once to upgrade `schemaVersion: 1` baselines to `schemaVersion: 2` (existing `schemaVersion: 1` `mod.watch.jsonc` files continue to work unchanged):

```bash
spt-data-diff snapshot "/path/to/SPT/SPT_Data" "/path/to/snapshots/spt_416.json.gz"
```

### 2. Initialize a watch profile and run a day-one self-diff

From your mod root, generate [`mod.watch.jsonc`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/examples/mod.watch.jsonc) and diff the baseline snapshot against itself with `--exit-code` to check every referenced 24-hex MongoId today:

```bash
spt-data-diff init
spt-data-diff diff "/path/to/snapshots/spt_416.json.gz" "/path/to/snapshots/spt_416.json.gz" \
  --watch "./mod.watch.jsonc" \
  --exit-code
```

With identical inputs, all nine data sections are empty: `--exit-code` returns `0` when every scanned ID resolves, or `1` if a `BrokenId` is found. Check the reported `file:line` before touching `ignoredIds`. Only ignore IDs that your mod defines itself, never a mistyped BSG or SPT template ID.

### 3. Diff the next SPT update and read Mod Impact

Compare your baseline snapshot against the new SPT release (`SPT_Data` directory or `.json.gz` snapshot) with `--watch` and read the `## Mod Impact` section (`BrokenId`, `Removed`, `Modified`, `NewWatchedDescendant`, `Reparented`):

```bash
spt-data-diff diff "/path/to/snapshots/spt_416.json.gz" "/path/to/SPT_New/SPT_Data" \
  --watch "./mod.watch.jsonc"
```

Major-version Markdown reports surface `## Mod Impact` first with urgency tiers (`Action Required`, `Review Changes`, `Informational`), tailored fix hints, and `0`-file/`.dll` scan warnings, resolve 24-hex IDs to display names across set diffs, quests, traders, hideout, globals, and bots, roll up identical `>= 100`-item `_props` and mirrored item spine edits (such as `RarityPvE` or `MaximumNumberOfUsage`) plus parent hierarchy migrations, and cap `Verified References` and high-cardinality `Economy`, `Locations`, `Traders`, `Quests`, and `Bots` lists at 25 entries (retaining top movers); pass `--full` to expand every section in Markdown (`--format json` is always 100% lossless).

Across SPT updates, `--exit-code` returns `1` on any rendered section change, not only mod alerts. In CI, check `impact.alerts` via `--format json` (or narrow sections with `--section` and `--parent`):

```bash
spt-data-diff diff "/path/to/snapshots/spt_416.json.gz" "/path/to/snapshots/spt_500.json.gz" \
  --watch "./mod.watch.jsonc" \
  --format json \
  --out "./diff-report.json"
```

Run `spt-data-diff --help` (or `spt-data-diff init --help`) for the full flag list (including `--section`, `--parent`, `--full`, `--scan-dir`, `--min-price-pct`, `--min-price-rub`, and `--min-loot-pct`) and exit codes. JSON reports (`schemaVersion: 2`) validate against [`schemas/diff-report.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v2.schema.json), and watch profiles (`schemaVersion` `1` or `2`) validate against [`schemas/watch-profile.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v2.schema.json) (legacy `v1` schema files remain available at [`schemas/diff-report.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v1.schema.json) and [`schemas/watch-profile.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v1.schema.json)).

### Watch profiles

`spt-data-diff init` writes a commented [`mod.watch.jsonc`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/examples/mod.watch.jsonc) (`schemaVersion: 2`; `schemaVersion: 1` profiles remain supported) with `"scanDirs": ["."]`. Add parent filters, explicit or ignored IDs, item properties, or SPT config selectors for what your mod touches:

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/watch-profile.v2.schema.json",
  "schemaVersion": 2,
  // Relative scanDirs resolve from this watch file's directory
  "scanDirs": ["./src"],
  "watchedParents": ["Key", "Headwear"],
  "watchedIds": ["100000000000000000000001"],
  "ignoredIds": ["1000000000000000000000ff"],
  "watchedProps": ["Weight", "MaximumNumberOfUsage"],
  "watchedConfigs": ["location.json:looseLootMultiplier", "globals.json:RagFair.minUserLevel", "bots/core.json:SAVAGE_KILL_DIST"]
}
```

- **Scan paths, file types, and self-skip:** Relative `scanDirs` resolve from the watch file's directory, scan `.cs`, `.ts`, `.js`, `.json`, `.jsonc`, `.cfg`, `.yml`, `.yaml`, and `.xml` files with extension-aware comment stripping, and automatically skip the active watch profile plus generated `DiffReport`, `WatchProfile`, and `SptSnapshot` JSON artifacts so saved reports never poison later runs.
- **Directory exclusions:** Omitting `excludeDirs` (or setting `null`) skips `.*`, `bin`, `obj`, `dist`, `build`, `out`, `artifacts`, `node_modules`, `schemas`, `tools`, `tests`, and `*Tests*` (pass `--include-tests` to include test folders); providing an array replaces that default list.
- **Entity catalog & reparenting alerts:** Verified 24-hex references cover `Item`, `Node`, `ItemPrototype`, `Quest`, `Trader`, `Location`, `HandbookCategory`, `Suit`, `HideoutArea`, `HideoutRecipe`, `HideoutCustomisation`, and `ItemPreset`. `Reparented` alerts fire when a watched item's `_parent` changes, an item exits a `watchedParents` subtree (such as `Info -> QuestItem`), or an intermediate node is inserted inside a `watchedParents` subtree (such as `Headwear -> Helmet`).
- **Ignored IDs:** `ignoredIds` suppresses custom or intentionally excluded 24-hex MongoIds from `BrokenId`, `Removed`, `Modified`, `NewWatchedDescendant`, `Reparented`, and `watchedProps` alerts.
- **Property, config, and alert details:** `watchedProps` checks items matched by `scanDirs`, `watchedIds`, or `watchedParents` subtrees (or all modified items when no entity scope is configured), and `watchedConfigs` monitors `configs/*.json`, `globals.json[:<path>]`, and `bots/core.json[:<path>]` (auto-stripping optional `SPT_Runtime/`, `SPT_Data/`, `Aki_Data/`, `Server/`, `configs/`, and `database/` prefixes across SPT 3.11–5.0+ layouts). Alerts sort by urgency (`Removed -> BrokenId -> Reparented -> Modified -> NewWatchedDescendant`), group into `Action Required`, `Review Changes`, and `Informational` with tailored fix hints, and include concrete `before -> after` deltas.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) with no third-party runtime packages.

```bash
dotnet build SptDataDiff.slnx -c Release
dotnet test SptDataDiff.slnx -c Release --no-build
dotnet pack src/SptDataDiff.Cli/SptDataDiff.Cli.csproj -c Release --no-build -o ./artifacts
dotnet tool install --global --add-source ./artifacts SptDataDiff.Cli
```

See [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/CONTRIBUTING.md) for development workflow and live SPT smoke tests, and [CHANGELOG.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/CHANGELOG.md) for release notes.

## Data policy

This repo ships no BSG or SPT game files, locales, snapshots, or hardcoded BSG MongoIds. Point the CLI at your local `SPT_Data` folder or `.json.gz` snapshots.

## License

MIT. See [LICENSE](https://github.com/TerribleTurtle/spt-data-diff/blob/main/LICENSE).
