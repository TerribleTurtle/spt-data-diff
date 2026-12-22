# spt-data-diff Reference

Detailed reference for alert tiers, watch profiles, mod scanning rules, symbolic enum resolution, CLI options, CI annotations, and JSON schemas. See [README.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/README.md) for installation and quickstart steps.

## Alert glossary and urgency tiers

`## Mod Impact` sorts alerts by urgency (`Removed -> BrokenId -> Reparented -> Modified -> NewWatchedDescendant`) and groups them into three tiers:

| Alert Kind | SARIF Rule / CI Level | `--fail-on` Tier | Urgency Tier | What It Means | What To Do |
|---|---|---|---|---|---|
| `Removed` | `SDD001` (`error`) | `action` | Action Required | An item, item sub-slot, clothing template, quest, quest condition, quest variable, story chapter, trader, recipe, preset, or watched config path existed in `<before>` and was deleted in `<after>`. | Replace or remove references at the listed `file:line`. |
| `BrokenId` | `SDD002` (`error`) | `action` | Action Required | A referenced 24-hex ID, `watchedParents` query, or `watchedConfigs` selector does not exist in `<before>` or `<after>`. Common non-vanilla JSON and C#/TS self-IDs are suppressed automatically. | Fix the typo if it meant a vanilla SPT ID, or add other custom mod IDs to `ignoredIds` in `mod.watch.jsonc`. |
| `Reparented` | `SDD003` (`error`) | `action` | Action Required | A watched item or clothing template changed `_parent`, exited a `watchedParents` subtree, or gained an intermediate parent node inside a watched subtree. | Re-check `IsOfBaseclass` or parent-tree filters and slot or outfit compatibility rules. |
| `Modified` | `SDD004` (`warning`) | `review` | Review Changes | Data changed on a referenced entity, `watchedProps` field, or `watchedConfigs` selector (shown with `before -> after` deltas). | Review the changed stats, clothing properties, prices, quest conditions, loot, or config values to verify your mod logic still holds. |
| `NewWatchedDescendant` | `SDD005` (`note`) | `any` | Informational | New SPT items were added under one of your `watchedParents` categories. | Check whether your mod needs per-item overrides, blacklist rules, or pricing for the new items. |

## Watch profiles (`mod.watch.jsonc`) and `init --detect`

Run `spt-data-diff init` in your mod folder to write a starter `mod.watch.jsonc` (`schemaVersion: 2`, byte-identical to [`examples/mod.watch.jsonc`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/examples/mod.watch.jsonc); existing `schemaVersion: 1` profiles remain supported).

```powershell
cd C:\Dev\MyMod
spt-data-diff init
# Pre-populate scanDirs, watchedParents, watchedConfigs, commented watchedIds, and commented ignoredIds candidates:
spt-data-diff init --detect --from "C:\SPT_500" --force
```

Annotated `schemaVersion: 2` example:

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/watch-profile.v2.schema.json",
  "schemaVersion": 2,
  "scanDirs": ["src"],
  "watchedParents": ["Key", "ArmorPlate"],
  "watchedIds": [
    "100000000000000000000001" // Dorm room 206 key
  ],
  "ignoredIds": [
    // "1000000000000000000000ff" // not in --from snapshot (src/Mod.cs:14); uncomment only if custom mod ID
  ],
  "watchedProps": ["Weight", "MaximumNumberOfUsage"],
  "watchedConfigs": ["location.json:looseLootMultiplier", "globals.json:RagFair.minUserLevel", "bots/core.json:SAVAGE_KILL_DIST"]
}
```

### How `init --detect [--from <source>]` works

- Performs a single directory scan and prints a `Detected:` summary line to `stdout`.
- Narrows `scanDirs` to `1`-`4` active subdirectories when the mod root holds only tooling manifests without references (such as `package.json` or `tsconfig.json`), while keeping `["."]` on mixed-root or wider layouts. Cross-drive `--out` targets emit rooted `scanDirs` paths.
- Populates `watchedParents` from scanned `BaseClasses.*` references (mapped to canonical `Node._name` values, excluding root `Item`).
- Populates `watchedConfigs` from scanned `ConfigTypes.*` and gated C# `<Stem>Config` DI types.
- Adding `--from <spt-dir|snap.json.gz>` (requires `--detect`) resolves `Traders.*`, `HideoutAreas.*`, unambiguous `QuestTpl.*`, and category-gated `ItemTpl.*` into `watchedIds` with `// <DisplayName>` comments. It also checks remaining 24-hex literals against all 16 entity catalog domains (plus config fallback) and lists unrecognized non-self-IDs as commented `// "<id>"` candidates under `ignoredIds` (`0` active until uncommented).

### Profile field rules

- `scanDirs`: relative paths resolve from the watch profile's directory.
- `excludeDirs`: omitting this property (or setting `null`) skips `.*`, `bin`, `obj`, `dist`, `build`, `out`, `artifacts`, `node_modules`, `schemas`, `tools`, `tests`, and `*Tests*`. Providing an array replaces those folder defaults; pass `--include-tests` to scan test folders. TypeScript declaration stubs (`*.d.ts`, `*.d.mts`, `*.d.cts`) remain skipped even with custom `excludeDirs`.
- `watchedParents`: accepts template `_name` category names (such as `"Key"`, `"AmmoBox"`, `"Headwear"`) or 24-hex parent IDs. Name lookups prefer category `Node` templates over same-named `Item` templates.
- `watchedProps`: monitors item spine or `_props` fields on scoped items (preserving scope when `watchedParents` fail to resolve or all scoped IDs are ignored).
- `watchedConfigs`: monitors `configs/*.json`, runtime `sptLogger*.json`, `globals.json[:<path>]`, and `bots/core.json[:<path>]`. Leading `[SPT_Runtime/][SPT_Data/|Aki_Data/][Server/]` prefixes before `configs/` and `database/` normalize automatically across SPT 3.11-5.0.

## Mod scanner, comment stripping, and self-ID suppression

- Supported extensions: `.cs`, `.ts`, `.mts`, `.cts`, `.js`, `.mjs`, `.cjs`, `.json`, `.jsonc`, `.toml`, `.ini`, `.cfg`, `.yml`, `.yaml`, and `.xml`.
- Comment stripping and string blanking: comments are stripped per file extension before matching IDs or symbols. Plain string literals in C# and JS/TS are blanked before symbolic enum matching while preserving `{...}` and `${...}` interpolation holes and exact 1-based line numbers.
- Skipped files and self-poisoning protection: skips directory symlinks/junctions, `*.d.ts`/`*.d.mts`/`*.d.cts` stubs (retaining real `.ts`/`.mts`/`.cts` and `.json` files in `types/`), `.sarif` files, the active watch profile, `--out` and `--sarif` targets, and generated `spt-data-diff` `DiffReport`/`WatchProfile`/`SptSnapshot`/SARIF JSON artifacts.
- Automatic `ModDeclaredIds` suppression: non-vanilla (`!inBefore && !inAfter`) IDs are suppressed from `BrokenId` when declared in JSON identity fields (`_id`, `id`, `Id`, `ID`, `newId`, `NewId`, `customId`, `CustomId`), custom JSON template keys (`_props`, `_type`, `itemTplToClone`, `newItem`, `QuestName`, `conditions`), or C#/TS initializers (`NewId`, `newId`, `CustomId`, `customId`, `_id` assigned via `=` or `:` with a 24-hex string or `new MongoId("...")`). Vanilla overrides, explicit `watchedIds`, `==`/`===` comparisons, ternary expressions, and reference fields (`_tpl`, `sell_category`, `target`, `Template`, `ItemTpl`, `ParentId`, `QuestId`, `Target`, `Id`) stay strict.
- Warnings: pointing at an empty or `.dll`-only directory emits `ScanWarning`, and listing the same MongoId in both `watchedIds` and `ignoredIds` emits `WatchProfileWarning` (`ignoredIds` takes precedence). Both appear in `stderr`, `-o` terminal summaries, Markdown, SARIF notifications, and GitHub annotations.

## Symbolic enum and config resolution

All symbolic resolution runs against your `<before>` and `<after>` snapshots with zero hardcoded BSG MongoIds and honors `ignoredIds`:

- `Traders.*`: resolves `UPPER_SNAKE_CASE` members against trader locale nicknames and `Base.Nickname` (including `LIGHTHOUSEKEEPER`, `BTR`, `STORYLINE`, `KERMAN`, `VOEVODA`, `RADIO_STATION`, and `SCIENTIST`).
- `HideoutAreas.*`: resolves TypeScript `UPPER_SNAKE_CASE` and C# PascalCase names (such as `HideoutAreas.WaterCloset`) via integer area type `0..27`, skipping sentinel `NOTSET` (`-1`) and inactive `CHRISTMAS_TREE` (`21`).
- `QuestTpl.*`: fail-closed per-snapshot matching across normalized `<before>` and `<after>` quest titles; resolves when a symbol maps to one unique MongoId per snapshot, and emits a `Modified` (`SymbolicReference`) alert when the same symbol quietly rebinds from one unique MongoId in `<before>` to a different unique MongoId in `<after>`.
- `ItemTpl.*`: splits longest-prefix-first into per-snapshot `TemplateHierarchy` category `Node` subtrees restricted to `Type == "Item"` (with `Money`-only singular/plural and unique `ShortName`/`_name` fallbacks), failing closed on `0` or `>= 2` hits within a snapshot and emitting a `Modified` (`SymbolicReference`) alert on same-tier cross-snapshot ID rebinds.
- `ConfigTypes.*` and C# `<Stem>Config` DI types: when `mod.watch.jsonc` is absent, scanned `ConfigTypes.*` members and 28 SPT C# `<Stem>Config` types in `.cs` projects importing `SPTarkov.Server.Core.Models.Spt.Config` (via file `using`, `global using`, or `.csproj`/`Directory.Build.props` `<Using>`) are auto-evaluated against `configs/*.json`. Once `mod.watch.jsonc` is present, `watchedConfigs` is the sole config source of truth.
- `BaseClasses.*`: remains hint-only without a watch profile (mapping to canonical `Node._name` suggestions in `SymbolicReferenceHint`) and pre-populates `watchedParents` under `init --detect`.

## CLI commands and options

```text
spt-data-diff check <before> <after> [mod-dir] [options]
spt-data-diff diff <before> <after> [options]
spt-data-diff snapshot <spt-data-dir> <out.json.gz>
spt-data-diff snapshot <spt-data-dir> -o|--out <out.json.gz>
spt-data-diff init [mod-dir] [--out <file>] [--force] [--detect [--from <source>]]
spt-data-diff --help [check|diff|snapshot|init] | --version
```

### Shared `check` and `diff` options

| Option | Purpose |
|---|---|
| `-f, --format <markdown\|md\|json\|sarif\|github>` | Output format (default `markdown`; `sarif` and `github` on `diff` require `--watch` or `--scan-dir`). |
| `-o, --out <file>` | Write report to file and print a concise summary to `stdout`. |
| `--sarif <file>` | Write SARIF 2.1.0 sidecar in the same pass while keeping primary `stdout` clean when `-o` is omitted (`diff` requires `--watch` or `--scan-dir`). |
| `-w, --watch <file.jsonc>` | Explicit watch profile (`schemaVersion` `1` or `2`; on `check`, cannot be combined with positional `[mod-dir]`). |
| `-s, --section <names>` | Comma-separated sections: `impact,items,economy,configs,locations,quests,traders,hideout,globals,bots`. |
| `--impact-only` | Render `Mod Impact` only (default on `check` unless game sections are passed; on `diff`, requires `--watch` or `--scan-dir`). |
| `-p, --parent <idOrNodeName>` | Repeatable. Slices all 9 game diff sections to matching template subtrees while evaluating `Mod Impact` on the full unsliced snapshots. |
| `--min-price-pct <num>` | Minimum relative price change percentage for economy alerts and diffs. |
| `--min-price-rub <num>` | Minimum absolute RUB price change for economy alerts and diffs. |
| `--min-loot-pct <num>` | Minimum relative loot change percentage for location alerts and diffs. |
| `--scan-dir <dir>` | `diff` only (repeatable). Scan a mod folder for referenced 24-hex IDs (`check` takes `[mod-dir]` positionally). |
| `--include-tests` | Include `tests` and `*Tests*` directories during mod scans. |
| `--full` | Expand capped Markdown lists/rollups and emit all call sites in GitHub annotations. |
| `--exit-code` | Exit `1` on alerts (`check`) or any rendered diff/alert (`diff`). |
| `--exit-on-alerts` | Exit `1` strictly on `Mod Impact` alerts (default threshold `any`; on `diff`, requires `--watch` or `--scan-dir`). |
| `--fail-on <action\|review\|any>` | Exit `1` when `Mod Impact` alerts meet or exceed the tier (`action` = `Removed`/`BrokenId`/`Reparented`, `review` adds `Modified`, `any` adds `NewWatchedDescendant`). |

### Subtree slicing (`--parent`) and Markdown caps (`--full`)

- Passing `-p|--parent` slices all 9 game diff sections (`items`, `economy`, `configs`, `locations`, `quests`, `traders`, `hideout`, `globals`, `bots`), including `hideout` settings, projected stage bonuses/improvements, owned craft recipes, scav case tiers, and hideout customisations. `Mod Impact` stays unsliced.
- By default, Markdown caps `Mod Impact` at `25` alerts per kind (keeping full tier counts), `8` detail lines per alert (non-`locations` deltas first), and `3` provenance entries. It also rolls up identical property changes across `100` or more items and caps `Verified References` and high-cardinality tables at `25` entries (keeping top movers).
- Pass `--full` to expand every Markdown table, rollup, alert list, and GitHub annotation site list. `--format json` is always lossless.

### Full `diff` examples

```powershell
# Full 9-section SPT changelog + Mod Impact, failing CI only on mod alerts:
spt-data-diff diff "C:\Snapshots\spt_417.json.gz" "C:\Snapshots\spt_500.json.gz" --watch ".\mod.watch.jsonc" --exit-on-alerts -o ".\full-diff.md"

# Slice to Mod Impact + Items & Quests under the Key template tree:
spt-data-diff diff "C:\Snapshots\spt_417.json.gz" "C:\SPT_500" --watch ".\mod.watch.jsonc" -s impact,items,quests --parent Key

# Lossless machine-readable JSON v2 report:
spt-data-diff check "C:\Snapshots\spt_417.json.gz" "C:\Snapshots\spt_500.json.gz" . -f json -o ".\impact.json" --exit-code
```

## CI integration, exit codes, and JSON schemas

### GitHub Actions + SARIF 2.1.0

`--format github` emits escaped `::error`, `::warning`, and `::notice` workflow commands across up to `3` call sites per alert (`--full` emits all sites). `--format sarif` and single-pass `--sarif <file>` emit SARIF 2.1.0 (`SDD001`..`SDD005`, `1` result per alert with `%SRCROOT%`-relative primary `locations[0]`, `relatedLocations`, watch-profile line `1` fallback, and deterministic SHA-256 `partialFingerprints`).

Use `if: '!cancelled()'` on the SARIF upload step so GitHub Code Scanning still receives `results.sarif` when `--fail-on` exits `1`:

```yaml
- name: Check mod against SPT snapshots
  run: spt-data-diff check ./ci/spt_417.json.gz ./ci/spt_500.json.gz . -f github --sarif ./results.sarif --fail-on action

- name: Upload SARIF to GitHub Code Scanning
  if: '!cancelled()'
  uses: github/codeql-action/upload-sarif@v3
  with:
    sarif_file: ./results.sarif
```

### Exit codes

- `0`: completed cleanly (or no gating flag was passed).
- `1`: gated `Mod Impact` alerts matched (`--fail-on`, `check --exit-code`, `--exit-on-alerts`) or rendered diffs/alerts existed (`diff --exit-code`).
- `2`: invalid CLI arguments or missing/malformed input or output path.

### Snapshot upgrades and JSON schemas

Upgrading from `0.1.x`-`0.3.0` requires regenerating `v1` `.json.gz` baselines once via `spt-data-diff snapshot` (`schemaVersion: 2`). Older `v2` snapshots without `customization.json` data and `v1` `mod.watch.jsonc` profiles continue to load unchanged.

- Diff report schema (v2): [`schemas/diff-report.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v2.schema.json)
- Watch profile schema (v2): [`schemas/watch-profile.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v2.schema.json)
- Legacy v1 schemas: [`schemas/diff-report.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v1.schema.json) and [`schemas/watch-profile.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v1.schema.json)
