# Changelog

All notable changes to `spt-data-diff` are documented in this file.

## [0.3.0] - 2026-12-06

Starter watch-profile generation and a 3-step modder Quickstart (`schemaVersion: 1`).

### Added

- `init` command (`spt-data-diff init [mod-dir] [--out <file>] [--force]`) to create a commented starter `mod.watch.jsonc` profile with JSON-encoded `/`-relative `scanDirs` and default directory exclusions preserved.
- Golden starter watch profile at `examples/mod.watch.jsonc` verified verbatim against `spt-data-diff init .` output and `schemas/watch-profile.v1.schema.json`.

### Changed

- Indexed item and nested slot, grid, and stack-slot `_proto` MongoIds as `ItemPrototype` entities in `ImpactAnalyzer` so custom item mods do not trigger false `BrokenId` alerts on vanilla EFT slot prototypes.
- Rewrote `README.md` usage docs into a 3-step Quickstart covering external `SPT_Data` snapshots, `spt-data-diff init` + day-one self-diff MongoId checks, and SPT update impact triage / CI gating.

## [0.2.1] - 2026-12-06

Documentation, NuGet package metadata, and JSON Schema `$id` fixes while preserving `schemaVersion: 1` compatibility.

### Changed

- Converted relative links in `README.md` (`schemas/*.json`, `CONTRIBUTING.md`, `CHANGELOG.md`, `LICENSE`) to full GitHub URLs so they resolve on NuGet.org and inside standalone release archives, added the NuGet version badge, and clarified SPT 4.1.6+ and `schemaVersion: 1` support.
- Expanded `SptDataDiff.Cli` `<Description>` and `<PackageTags>` for Single Player Tarkov / Escape from Tarkov / `SPT_Data` / `dotnet-tool` NuGet search discovery, and added `<PackageReleaseNotes>` in `Directory.Build.props`.
- Updated `$id` in `schemas/diff-report.v1.schema.json` and `schemas/watch-profile.v1.schema.json` to dereferenceable `raw.githubusercontent.com` URLs matching the README `$schema` example.

## [0.2.0] - 2026-12-06

Watch-profile hardening and automated NuGet.org OIDC Trusted Publishing while preserving `schemaVersion: 1` compatibility across snapshots, diff reports, and existing watch profiles.

### Added

- Optional `ignoredIds` array in `schemas/watch-profile.v1.schema.json` and `WatchProfile` to suppress custom or intentionally excluded 24-hex MongoIds from `BrokenId`, `Removed`, `Modified`, `NewWatchedDescendant`, and `watchedProps` alerts.
- NuGet.org OIDC Trusted Publishing (`NuGet/login` via `NUGET_USER`, with `NUGET_API_KEY` fallback) and NuGet-only manual retry support in `.github/workflows/release.yml`.
- Embedded PDB symbols (`DebugType=embedded`), NuGet package tags, and watch-profile documentation in `README.md` and `CONTRIBUTING.md`.

### Changed

- Excluded the active `--watch` profile file from `ModDirectoryScanner` via canonical path resolution so IDs listed inside the profile do not inflate scan counts or provenance.
- Validated `--scan-dir` and `watch.scanDirs` directories fail-fast before diffing and improved `WatchProfileLoader` error diagnostics with source paths, allowed property lists, and whitespace hints.
- Preserved `watchedProps` entity scope when all referenced IDs are filtered out by `ignoredIds`, preventing unintended global property alerts.

## [0.1.0] - 2026-12-05

Initial release of `spt-data-diff` (`schemaVersion: 1`) targeting SPT 4.1.6+ server data on pure .NET 10 BCL with zero third-party runtime packages.

### Added

- `snapshot` command to stream a read-only `SPT_Data` directory into a compressed `.json.gz` snapshot with pruned English locale labels from `en.json`.
- `diff` command with parity across `dir<->dir`, `snap<->dir`, and `snap<->snap` comparisons.
- Six semantic diff sections: `items`, `economy`, `configs`, `locations`, `quests`, and `traders`, with deterministic float aggregation and 1-to-1 multiset pairing for offers, quest rewards, and Cultist Circle direct rewards.
- Template subtree slicing (`--parent`), section filtering (`--section`), economy and loot thresholds (`--min-price-pct`, `--min-price-rub`, `--min-loot-pct`), and CI exit-code gating (`--exit-code`).
- Mod impact scanning via `--scan-dir` (detects 24-hex MongoIds while skipping symlink and junction loops) and `--watch` JSON/JSONC profiles.
- Markdown and JSON renderers (`--format markdown|json`, `--out`) validated against `schemas/diff-report.v1.schema.json` and `schemas/watch-profile.v1.schema.json`.
- Read-only safety guards rejecting `--out` paths that overwrite input files or write inside input `SPT_Data` directories.
- Cross-platform self-contained single-file release archives (`win-x64`, `linux-x64`, `osx-arm64`) and the `SptDataDiff.Cli` global .NET tool package (`.nupkg`).
