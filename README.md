# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)

`spt-data-diff` is a .NET 10 CLI tool and library for snapshotting SPT server data (`SPT_Data`), diffing SPT versions, and checking how updates affect a mod's referenced IDs and configs.

It tracks items, economy, configs, locations, quests, and traders using English names from `en.json`. Snapshots compress `SPT_Data` into a `.json.gz` file so directory and snapshot diffs stay identical.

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

## Build and install

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) with no third-party runtime packages.

```bash
dotnet build SptDataDiff.slnx -c Release
dotnet test SptDataDiff.slnx -c Release --no-build
dotnet pack src/SptDataDiff.Cli/SptDataDiff.Cli.csproj -c Release --no-build -o ./artifacts
dotnet tool install --global --add-source ./artifacts SptDataDiff.Cli
```

## Data policy

This repo ships no BSG or SPT game files, locales, snapshots, or hardcoded BSG MongoIds. Point the CLI at your local `SPT_Data` folder or `.json.gz` snapshots.

## License

MIT. See [LICENSE](LICENSE).
