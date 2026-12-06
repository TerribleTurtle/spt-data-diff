# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/TerribleTurtle/spt-data-diff)](https://github.com/TerribleTurtle/spt-data-diff/releases/latest)

`spt-data-diff` is a .NET 10 CLI tool and library for snapshotting SPT server data (`SPT_Data`), diffing SPT versions, and checking how updates affect a mod's referenced IDs and configs.

It tracks items, economy, configs, locations, quests, and traders using English names from `en.json`. Snapshots compress `SPT_Data` into a `.json.gz` file so directory and snapshot diffs stay identical.

## Install

Download a standalone archive for `win-x64`, `linux-x64`, or `osx-arm64` from [GitHub Releases](https://github.com/TerribleTurtle/spt-data-diff/releases/latest) and extract the binary. No .NET runtime install is required.

Or install the global .NET tool from NuGet.org (requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)):

```bash
dotnet tool install --global SptDataDiff.Cli
```

To install from a release `.nupkg` file instead, run `dotnet tool install --global --add-source ./path-to-nupkg-dir SptDataDiff.Cli`.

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

Run `spt-data-diff --help` for the full flag list and exit codes. JSON output and watch profiles validate against [`schemas/diff-report.v1.schema.json`](schemas/diff-report.v1.schema.json) and [`schemas/watch-profile.v1.schema.json`](schemas/watch-profile.v1.schema.json).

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

See [CONTRIBUTING.md](CONTRIBUTING.md) for development workflow and live SPT smoke tests, and [CHANGELOG.md](CHANGELOG.md) for release notes.

## Data policy

This repo ships no BSG or SPT game files, locales, snapshots, or hardcoded BSG MongoIds. Point the CLI at your local `SPT_Data` folder or `.json.gz` snapshots.

## License

MIT. See [LICENSE](LICENSE).
