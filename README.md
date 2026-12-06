# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/TerribleTurtle/spt-data-diff)](https://github.com/TerribleTurtle/spt-data-diff/releases/latest)
[![NuGet](https://img.shields.io/nuget/v/SptDataDiff.Cli)](https://www.nuget.org/packages/SptDataDiff.Cli)

`spt-data-diff` is a .NET 10 CLI tool and library for Single Player Tarkov (SPT / Escape from Tarkov) modders. It snapshots SPT 4.1.6+ server data (`SPT_Data`), diffs version updates, and checks how updates affect a mod's referenced 24-hex MongoIds and SPT configs.

It tracks `items`, `economy`, `configs`, `locations`, `quests`, and `traders` using English names from `en.json`. Snapshots compress `SPT_Data` into a `.json.gz` file (`schemaVersion: 1`) so directory and snapshot diffs stay identical.

## Install

Download a standalone archive (`spt-data-diff-<version>-win-x64.zip`, `linux-x64`, or `osx-arm64`) plus `checksums.txt` from [GitHub Releases](https://github.com/TerribleTurtle/spt-data-diff/releases/latest) and extract the binary. No .NET runtime install is required.

Or install the global .NET tool from [NuGet.org](https://www.nuget.org/packages/SptDataDiff.Cli) (requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)):

```bash
dotnet tool install --global SptDataDiff.Cli
```

To install from the release `.nupkg` asset instead, run `dotnet tool install --global --add-source ./path-to-nupkg-dir SptDataDiff.Cli`.

## Usage

```bash
# Save a snapshot of a read-only SPT_Data directory
spt-data-diff snapshot "./SPT_Data" "./spt_416.json.gz"

# Diff an older snapshot against a live SPT_Data directory
spt-data-diff diff "./spt_412.json.gz" "./SPT_Data"

# Filter to Key items and scan a mod folder in CI (exit 1 on changes or alerts)
spt-data-diff diff "./spt_412.json.gz" "./spt_416.json.gz" \
  --parent Key \
  --scan-dir "../keys-in-loot" \
  --exit-code

# Emit JSON using a watch profile
spt-data-diff diff "./spt_412.json.gz" "./spt_416.json.gz" \
  --watch "./mod.watch.jsonc" \
  --format json \
  --out "./diff-report.json"
```

Run `spt-data-diff --help` for the full flag list (including `--section`, `--min-price-pct`, `--min-price-rub`, and `--min-loot-pct`) and exit codes. JSON reports and watch profiles (`schemaVersion: 1`) validate against [`schemas/diff-report.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v1.schema.json) and [`schemas/watch-profile.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v1.schema.json).

### Watch profiles

Save mod scan paths, parent filters, explicit IDs, and SPT config rules in a `.jsonc` file (`--watch ./mod.watch.jsonc`):

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/watch-profile.v1.schema.json",
  "schemaVersion": 1,
  // Relative scanDirs resolve from this watch file's directory
  "scanDirs": ["./src"],
  "watchedParents": ["Key"],
  "watchedIds": ["100000000000000000000001"],
  "ignoredIds": ["1000000000000000000000ff"],
  "watchedProps": ["Weight", "MaximumNumberOfUsage"],
  "watchedConfigs": ["location.json:looseLootMultiplier", "item.json:blacklist"]
}
```

- **Scan paths and self-skip:** Relative `scanDirs` resolve from the watch file's directory, and the active watch profile file itself is skipped so IDs inside `mod.watch.jsonc` do not inflate scan counts or provenance.
- **Directory exclusions:** Omitting `excludeDirs` (or setting `null`) skips `.*`, `bin`, `obj`, `dist`, `node_modules`, `schemas`, `tools`, `tests`, and `*Tests*` (pass `--include-tests` to include test folders); providing an array replaces that default list.
- **Ignored IDs:** `ignoredIds` suppresses custom or intentionally excluded 24-hex MongoIds from `BrokenId`, `Removed`, `Modified`, `NewWatchedDescendant`, and `watchedProps` alerts.
- **Property and config scope:** `watchedProps` checks items matched by `scanDirs`, `watchedIds`, or `watchedParents` subtrees (or all modified items when no entity scope is configured), and `watchedConfigs` monitors SPT config files or `file.json:path` selectors.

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
