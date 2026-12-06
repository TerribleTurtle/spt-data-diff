# Changelog

All notable changes to `spt-data-diff` are documented in this file.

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
