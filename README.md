# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)

`spt-data-diff` is a .NET 10 library and CLI tool for taking compact `.json.gz` snapshots of SPT server data (`SPT_Data`) and diffing them across SPT versions.

Status: v0.1.0 repository scaffold. Snapshot loaders, diff engines, mod impact scanning, and JSON schemas are not wired up yet.

## Planned v1 scope

- Snapshots: stream `SPT_Data` into deterministic `.json.gz` snapshots (`schemaVersion: 1`) using the same in-memory model as live directories.
- Semantic diffs: compare `items`, `economy`, `configs`, `locations`, `quests`, and `traders` with English names, noise thresholds, and cross-section `--parent` filtering.
- Mod impact checks: scan mod folders (`--scan-dir`) and watch profiles (`--watch`) to flag removed, broken, or changed IDs across updates.
- Reports: emit Markdown and JSON outputs (`schemaVersion: 1`).

## Project layout

| Path | Role |
|---|---|
| `src/SptDataDiff.Core` | Library for snapshot loading, diffing, and reporting |
| `src/SptDataDiff.Cli` | .NET tool (`spt-data-diff`) |
| `tests/SptDataDiff.Tests` | xUnit tests using synthetic 24-hex IDs |

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- `SptDataDiff.Core` and `SptDataDiff.Cli` use only the .NET 10 BCL, with no `SPTushonka.*` or third-party runtime packages.

## Build and test

```bash
dotnet build SptDataDiff.slnx -c Release
dotnet test SptDataDiff.slnx -c Release --no-build
dotnet run --project src/SptDataDiff.Cli/SptDataDiff.Cli.csproj -c Release --no-build -- --help
```

## Bring your own data

This repository does not include BSG or SPT game files, locales, or snapshots. Point the CLI at your own local `SPT_Data` directory or `.json.gz` snapshots.

## License

MIT. See [LICENSE](LICENSE).
