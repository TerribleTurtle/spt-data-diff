# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)

Pure `.NET 10` library and CLI tool (`spt-data-diff`) for creating compact `.json.gz` snapshots of SPT server data (`SPT_Data`) and generating semantic, mod-aware diffs across SPT versions.

> **Status:** Initial repository scaffold (`v0.1.0`). Snapshot loaders, semantic diff engines, mod impact analysis, and JSON schemas are in active development.

## Planned Scope (v1)

- **Compact snapshots:** Stream `SPT_Data` into deterministic `.json.gz` snapshots (`schemaVersion: 1`) hydrated into the same model as live directories.
- **Semantic diffs:** Compare `items`, `economy`, `configs`, `locations`, `quests`, and `traders` with English display names, noise thresholds, and cross-section `--parent` slicing.
- **Mod impact checks:** Scan mod directories (`--scan-dir`) and watch profiles (`--watch`) to catch removed, broken, or modified IDs across updates.
- **Outputs:** Human-readable Markdown and schema-versioned JSON (`schemaVersion: 1`).

## Repository Layout

| Path | Role |
|---|---|
| `src/SptDataDiff.Core` | Pure `.NET 10` BCL library (zero runtime NuGet dependencies) |
| `src/SptDataDiff.Cli` | `.NET` tool (`spt-data-diff`) wrapping `SptDataDiff.Core` |
| `tests/SptDataDiff.Tests` | xUnit test suite using synthetic 24-hex test IDs |

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Zero third-party or `SPTushonka.*` runtime dependencies in `SptDataDiff.Core` and `SptDataDiff.Cli`.

## Build, Test & Run

```bash
dotnet build SptDataDiff.slnx -c Release
dotnet test SptDataDiff.slnx -c Release --no-build
dotnet run --project src/SptDataDiff.Cli/SptDataDiff.Cli.csproj -c Release --no-build -- --help
```

## Bring Your Own Data

This repository never distributes or commits BSG/SPT game data, locales, or snapshots. Supply your own local `SPT_Data` directory or `.json.gz` snapshots at runtime.

## License

MIT — see [LICENSE](LICENSE).
