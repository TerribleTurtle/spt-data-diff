# spt-data-diff

Pure `.NET 10` library and CLI tool (`spt-data-diff`) for creating compact `.json.gz` snapshots of SPT server data (`SPT_Data`) and generating semantic, mod-aware diffs across SPT versions.

> **Status:** Initial repository scaffold (`v0.1.0`). Snapshot loaders, semantic diff engines, mod impact analysis, and schemas are in active development.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Zero runtime NuGet dependencies (`SptDataDiff.Core` and `SptDataDiff.Cli` use the `.NET 10` BCL exclusively).

## Build & Test

```bash
dotnet build SptDataDiff.slnx -c Release
dotnet test SptDataDiff.slnx -c Release --no-build
```

## Bring Your Own Data

This repository never distributes or commits BSG/SPT game data, locales, or snapshots. Supply your own local `SPT_Data` directory or `.json.gz` snapshots at runtime.

## License

MIT — see [LICENSE](LICENSE).
