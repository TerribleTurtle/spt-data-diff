# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)

`spt-data-diff` is a .NET 10 library and CLI tool for taking compact `.json.gz` snapshots of SPT server data (`SPT_Data`) and diffing them across SPT versions.

Status: v0.1.0 in progress. `SptDataDiff.Core` implements `SptSnapshot` (`schemaVersion: 1`), streaming `SPT_Data` loaders, `.json.gz` snapshot serialization, template hierarchy walks, and English name resolution. Semantic diff engines, mod impact scanning, JSON schemas, and CLI subcommands (`snapshot`, `diff`) are not wired up yet.

## Implemented vs planned v1 scope

- Snapshots (`SptDataDiff.Core`, implemented): stream `SPT_Data` (`items`, `economy`, `configs`, `locations`, `quests`, `traders`, and pruned `en.json` locales) into deterministic `.json.gz` snapshots (`schemaVersion: 1`) sharing the exact in-memory model as live directories.
- Name & hierarchy resolution (`SptDataDiff.Core`, implemented): cycle-safe 32-hop `_parent` subtree resolution (`TemplateHierarchy`) and locale-backed display name resolution with duplicate map slug disambiguation (`SptNameResolver`).
- Semantic diffs (planned): compare all six sections with English names, noise thresholds, and cross-section `--parent` filtering.
- Mod impact checks (planned): scan mod folders (`--scan-dir`) and watch profiles (`--watch`) to flag removed, broken, or changed IDs across updates.
- Reports & CLI (planned): wire `spt-data-diff snapshot` and `spt-data-diff diff` with Markdown and versioned JSON output (`schemaVersion: 1`).

## Library usage (`SptDataDiff.Core`)

```csharp
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Resolution;
using SptDataDiff.Core.Serialization;

// Load from either a live SPT_Data directory or an existing .json.gz snapshot
var snapshot = InputSourceResolver.Resolve(@"D:\SPT\SPT_Runtime\SPT_Data");
SnapshotCodec.Save(snapshot, @"C:\Temp\spt_416.json.gz");

var hierarchy = TemplateHierarchy.FromSnapshot(snapshot);
var keyIds = hierarchy.ResolveSubtree("Key");

var names = new SptNameResolver(snapshot);
var shorelineName = names.GetLocationName("shoreline");
```

## Project layout

| Path | Role |
|---|---|
| `src/SptDataDiff.Core/Models` | `MongoId` and canonical `SptSnapshot` (`schemaVersion: 1`) records |
| `src/SptDataDiff.Core/Loading` | `SptDataLoader`, section readers, ordinal `LocaleReader`, and `InputSourceResolver` |
| `src/SptDataDiff.Core/Resolution` | `TemplateHierarchy` and `SptNameResolver` |
| `src/SptDataDiff.Core/Serialization` | `.json.gz` `SnapshotCodec` |
| `src/SptDataDiff.Cli` | .NET tool (`spt-data-diff`) |
| `tests/SptDataDiff.Tests` | xUnit tests and synthetic `TestSptDataBuilder` (`10000000000000000000xxxx` IDs) |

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

This repository does not include BSG or SPT game files, locales, or snapshots. Point the library or CLI at your own local `SPT_Data` directory or `.json.gz` snapshots.

## License

MIT. See [LICENSE](LICENSE).
