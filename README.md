# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)

`spt-data-diff` is a .NET 10 library and CLI tool for taking compact `.json.gz` snapshots of SPT server data (`SPT_Data`), diffing SPT versions, and checking mod impact across updates.

## What it covers

- Snapshots: stream `SPT_Data` (`items`, `economy`, `configs`, `locations`, `quests`, `traders`, and pruned `en.json` locales) into `.json.gz` snapshots (`schemaVersion: 1`). Live directories and snapshot files hydrate the same `SptSnapshot` model, so `dir <-> dir`, `snap <-> dir`, and `snap <-> snap` produce identical diffs.
- Semantic diffs: compare all six sections with English display names, numeric equality (`1` vs `1.0`), unordered 24-hex set comparison, canonicalized trader/quest/preset item trees, compensated float sums for loose and static loot, and noise thresholds (`--min-price-pct`, `--min-price-rub`, `--min-loot-pct`).
- Subtree filtering: slice diffs across all six sections to a template node or 24-hex `MongoId` (`--parent Key`, `--parent BarterItem`) via cycle-safe 32-hop `_parent` walks.
- Mod impact checks: scan mod folders (`--scan-dir`) and JSONC watch profiles (`--watch`) before `--parent` projection so broken, removed, or modified IDs and watched configs still raise alerts when rendering a narrow slice.
- Reports and schemas: emit Markdown or versioned JSON (`schemaVersion: 1`) matching Draft 2020-12 schemas in [`schemas/diff-report.v1.schema.json`](schemas/diff-report.v1.schema.json) and [`schemas/watch-profile.v1.schema.json`](schemas/watch-profile.v1.schema.json).

## CLI usage

```bash
# Capture a .json.gz snapshot from a read-only SPT_Data directory (positional or --out)
spt-data-diff snapshot "./SPT_Data" "./spt_416.json.gz"
spt-data-diff snapshot "./SPT_Data" --out "./spt_416.json.gz"

# Compare an older snapshot against a live SPT_Data directory
spt-data-diff diff "./spt_415.json.gz" "./SPT_Data"

# Filter to Key templates and check a mod directory's referenced MongoIds in CI
spt-data-diff diff "./spt_415.json.gz" "./spt_416.json.gz" \
  --parent Key \
  --scan-dir "../keys-in-loot" \
  --exit-code

# Write a JSON report using a JSONC watch profile
spt-data-diff diff "./spt_415.json.gz" "./spt_416.json.gz" \
  --watch "./mod.watch.jsonc" \
  --format json \
  --out "./diff-report.json" \
  --exit-code
```

### `diff` options

| Option | Description |
|---|---|
| `-f, --format <markdown\|json>` | Output format (`markdown` default, `md` alias, or `json`) |
| `-o, --out <file>` | Write output to a file instead of `stdout` (refuses to overwrite inputs or write inside `SPT_Data`) |
| `-s, --section <name>` | Restrict rendered sections (`items`, `economy`, `configs`, `locations`, `quests`, `traders`; repeatable or comma-separated) |
| `-p, --parent <idOrNodeName>` | Slice rendered sections to a template subtree by `MongoId`, `_name`, or English name (repeatable) |
| `--min-price-pct <num>` | Minimum relative price change percentage for `economy` diffs |
| `--min-price-rub <num>` | Minimum absolute RUB price change for `economy` diffs |
| `--min-loot-pct <num>` | Minimum relative loot change percentage for `locations` diffs |
| `--scan-dir <dir>` | Scan `.cs`, `.json`, `.jsonc`, `.ts`, and `.js` files for 24-hex `MongoId` references, skipping directory links (repeatable) |
| `--include-tests` | Include `tests` and `*Tests*` folders during `--scan-dir` and `--watch` scans |
| `-w, --watch <file.jsonc>` | Load a `.json` or `.jsonc` watch profile (`schemaVersion: 1`) |
| `--exit-code` | Exit `1` if any rendered section diff or impact alert is present |

### Exit codes

| Command | `0` | `1` | `2` |
|---|---|---|---|
| `snapshot` | Snapshot written | Not used | Invalid CLI arguments or IO/parse error |
| `diff` (default) | Report written (with or without diffs) | Not used | Invalid CLI arguments or IO/parse error |
| `diff --exit-code` | Clean (verified IDs allowed when 0 diffs and 0 alerts) | Rendered diff or alert (`BrokenId`, `Removed`, `Modified`, `NewWatchedDescendant`) | Invalid CLI arguments or IO/parse error |

### Watch profile (`--watch`)

Watch profiles accept `.json` or `.jsonc` (comments and trailing commas allowed) and strictly enforce [`schemas/watch-profile.v1.schema.json`](schemas/watch-profile.v1.schema.json) (unknown properties, `null` on non-nullable arrays, and blank items exit `2`). `watchedConfigs` accepts whole files or dot/index sub-paths such as `item.json:blacklist` or `custom.json:entries[0].value`:

```jsonc
{
  "$schema": "./schemas/watch-profile.v1.schema.json",
  "schemaVersion": 1,
  "scanDirs": ["./src"],
  "watchedParents": ["Key"],
  "watchedProps": ["MaximumNumberOfUsage", "Weight"],
  "watchedConfigs": ["item.json:blacklist", "location.json"]
}
```

## Library usage (`SptDataDiff.Core`)

```csharp
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Core.Serialization;

var before = InputSourceResolver.Resolve("./snapshots/spt_415.json.gz");
var after = InputSourceResolver.Resolve("./SPT_Data");
SnapshotCodec.Save(after, "./snapshots/spt_416.json.gz");

var report = SptDiffEngine.Diff(before, after, new DiffOptions
{
    ParentFilters = ["Key"],
    ScanDirs = ["../keys-in-loot"],
    MinPricePct = 5.0,
});

string markdown = MarkdownDiffRenderer.Render(report);
string json = JsonDiffRenderer.Render(report, indented: true);
```

## Project layout

| Path | Role |
|---|---|
| `src/SptDataDiff.Core/Models` | `MongoId` and `SptSnapshot` (`schemaVersion: 1`) records |
| `src/SptDataDiff.Core/Loading` | `SptDataLoader`, section readers, ordinal `LocaleReader`, and `InputSourceResolver` |
| `src/SptDataDiff.Core/Resolution` | `TemplateHierarchy` and `SptNameResolver` |
| `src/SptDataDiff.Core/Serialization` | `.json.gz` `SnapshotCodec` |
| `src/SptDataDiff.Core/Diffing` | `SptDiffEngine`, `TemplateSubtreeFilter`, `JsonElementDiffer`, and six section diff engines |
| `src/SptDataDiff.Core/Impact` | `ModDirectoryScanner`, `WatchProfileLoader`, and pre-slice `ImpactAnalyzer` |
| `src/SptDataDiff.Core/Rendering` | `MarkdownDiffRenderer` and `JsonDiffRenderer` |
| `src/SptDataDiff.Cli` | .NET tool (`spt-data-diff`) |
| `schemas` | Draft 2020-12 JSON schemas for `DiffReport` and `WatchProfile` |
| `tests/SptDataDiff.Tests` | xUnit tests and synthetic `TestSptDataBuilder` (`10000000000000000000xxxx` IDs) |

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- `SptDataDiff.Core` and `SptDataDiff.Cli` use only the .NET 10 BCL, with no `SPTushonka.*` or third-party runtime packages.

## Build, test, and local tool install

```bash
dotnet build SptDataDiff.slnx -c Release
dotnet test SptDataDiff.slnx -c Release --no-build
dotnet pack src/SptDataDiff.Cli/SptDataDiff.Cli.csproj -c Release --no-build -o ./artifacts
dotnet tool install --global --add-source ./artifacts SptDataDiff.Cli
```

`LiveSptSmokeTests` runs read-only parity checks when `SPT_DATA_DIR` (and optional `SPT_MOD_SCAN_DIR`) is set in the environment or a local gitignored `.env` file, and skips cleanly on CI when no local SPT install is present.

## Bring your own data

This repository does not include BSG or SPT game files, locales, snapshots, or hardcoded BSG MongoIds. Point the library or CLI at your local read-only `SPT_Data` directory or `.json.gz` snapshots.

## License

MIT. See [LICENSE](LICENSE).
