# spt-data-diff

[![CI](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-data-diff/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/TerribleTurtle/spt-data-diff)](https://github.com/TerribleTurtle/spt-data-diff/releases/latest)
[![NuGet](https://img.shields.io/nuget/v/SptDataDiff.Cli)](https://www.nuget.org/packages/SptDataDiff.Cli)

`spt-data-diff` helps Single Player Tarkov (SPT / Escape from Tarkov) modders port and maintain mods across **any older -> newer SPT 3.11+ version pair** (`3.11 -> 4.0`, `4.0 -> 4.1`, `4.1 -> 5.0+`, or multi-major jumps like `3.11 -> 5.0+`). Point it at your old and new SPT data plus your mod folder to immediately see which referenced 24-hex MongoIds or SPT config keys broke, moved, or changed.

> **Scope: Game Data Checker (What It Checks vs. What It Cannot Check)**
> - **CAN check (server game data):** Literal 24-hex MongoIds across items, item sub-slots (`Slots`, `Grids`, `Chambers`, `StackSlots`, `Cartridges`), clothing/customization templates, parent categories, quests, quest conditions, story chapters, traders, maps, handbook categories, hideout areas/recipes/customisations, weapon presets, suits, and slot/clothing prototypes; snapshot-backed symbolic `Traders.*` (`UPPER_SNAKE_CASE`), `HideoutAreas.*` (TypeScript `UPPER_SNAKE_CASE` and C# PascalCase such as `HideoutAreas.WaterCloset`), fail-closed `QuestTpl.*` (unique normalized quest title across `<before>` and `<after>`), category-gated `ItemTpl.*` (unique `Item` match inside its mapped template category `Node` subtree, with `Money` singular/plural and unique `ShortName`/`_name` fallbacks), and profile-free SPT configs (`ConfigTypes.*` and C# `<Stem>Config` DI types in `.cs` projects importing `SPTarkov.Server.Core.Models.Spt.Config` via file `using`, `global using`, or `.csproj`/`Directory.Build.props` `<Using>`) with `file:line` provenance; removed or reparented items and clothing templates; concrete `before -> after` changes on watched clothing templates and across `items`, `economy`, `configs`, `locations`, `quests`, `traders`, `hideout`, `globals`, and `bots`; and watched SPT config keys.
> - **CANNOT check (code & runtime hooks):** C# or TypeScript API signature changes, BepInEx or Harmony IL client patches, category-wide `BaseClasses.*` constants without a watch profile or ambiguous/unmatched `ItemTpl.*` and `QuestTpl.*` constants that do not map to a single snapshot MongoId (detected and hinted toward canonical `watchedParents` category names or `watchedIds`; `BaseClasses.*` pre-populates `watchedParents` via `init --detect`, and resolved `Traders.*`, `HideoutAreas.*`, `QuestTpl.*`, and `ItemTpl.*` seed `watchedIds` via `init --detect --from`), or compiled `.dll` binaries (always scan your mod's **source or config folder**, not a compiled `BepInEx\plugins` output folder).

## What You Need Before Running

1. **Old SPT server data** and **new SPT server data**: each side can be a live SPT folder (`C:\SPT`, `SPT_Data`, 3.11 `SPT_Data\Server`, 5.0 `SPT_Runtime\SPT_Data`, `Aki_Data\Server`, or `database\`) **or** a lightweight `< 10 MB` `.json.gz` snapshot saved before you deleted an old SPT install. (No BSG or SPT game files are shipped with this tool.)
2. **Your mod's source or config directory** (scans `.cs`, `.ts`, `.mts`, `.cts`, `.js`, `.mjs`, `.cjs`, `.json`, `.jsonc`, `.toml`, `.ini`, `.cfg`, `.yml`, `.yaml`, and `.xml`; skips `*.d.ts`, `*.d.mts`, and `*.d.cts` TypeScript declaration stubs).

## Install

Download a standalone archive (`spt-data-diff-<version>-win-x64.zip`, `linux-x64`, or `osx-arm64`) from [GitHub Releases](https://github.com/TerribleTurtle/spt-data-diff/releases/latest) and extract `spt-data-diff.exe` onto your `PATH`. No .NET runtime install is required.

Or install the global .NET tool from [NuGet.org](https://www.nuget.org/packages/SptDataDiff.Cli) (requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)):

```powershell
dotnet tool install --global SptDataDiff.Cli
# Upgrade an existing install:
dotnet tool update --global SptDataDiff.Cli
```

To install offline from a release `.nupkg` asset instead, run `dotnet tool install --global --add-source .\path-to-nupkg-dir SptDataDiff.Cli`.

## Quickstart (Windows PowerShell)

*(Commands below use Windows PowerShell paths; Linux and macOS paths work identically.)*

### 1. Check your mod in one command (zero config)

`cd` into your mod's source repository and compare your old SPT install (or `.json.gz` snapshot) against the new SPT install:

```powershell
cd C:\Dev\MyMod
spt-data-diff check "C:\SPT_311" "C:\SPT_500"
```

Or pass your mod folder explicitly and save the full Markdown report to disk while printing a concise summary in your terminal:

```powershell
spt-data-diff check "C:\Snapshots\spt_416.json.gz" "C:\SPT_500" "C:\Dev\MyMod" -o ".\porting-report.md"
```

`check` automatically discovers `mod.watch.jsonc` inside `[mod-dir]` if present (otherwise scanning `[mod-dir]` directly and auto-checking scanned `Traders.*`, `HideoutAreas.*`, unambiguous `QuestTpl.*` and category-gated `ItemTpl.*`, `ConfigTypes.*`, and C# `<Stem>Config` DI references against the snapshots), focuses the report on `## Mod Impact`, and safely excludes saved report files so re-runs never self-poison.

### 2. Save a `< 10 MB` baseline snapshot before deleting an old SPT install

Save compressed `.json.gz` baselines to a folder **outside** your mod git repo so you can diff against old SPT versions anytime without keeping multi-GB installs around:

```powershell
spt-data-diff snapshot "C:\SPT_500" "C:\Snapshots\spt_500.json.gz"
```

*(Upgrading from `0.1.x`–`0.3.0`? Re-run `snapshot` once to regenerate `schemaVersion: 2` `.json.gz` baselines; older `v2` snapshots without `customization.json` data and `v1` `mod.watch.jsonc` files continue to load unchanged.)*

### 3. Optional: Create `mod.watch.jsonc` for custom IDs, item categories & SPT configs

If your mod defines custom 24-hex IDs outside standard `NewId`/`CustomId`/`_id` initializers, modifies whole item categories (like keys or armor plates without hardcoding every hex ID), or reads SPT `configs/*.json` files, initialize a starter [`mod.watch.jsonc`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/examples/mod.watch.jsonc) in your mod root:

```powershell
cd C:\Dev\MyMod
spt-data-diff init
# Or scan your mod to pre-populate scanDirs, watchedParents, watchedConfigs, commented watchedIds, and commented ignoredIds candidates:
spt-data-diff init --detect --from "C:\SPT_500" --force
spt-data-diff check "C:\SPT_500" "C:\SPT_500" --exit-code
```

Running `check` with identical before/after inputs verifies every 24-hex ID in your mod today (`--exit-code` returns `0` when clean or `1` when alerts exist). Non-vanilla mod-declared self-IDs in JSON (preset or assort `_id`s and custom item/quest keys) and C#/TS self-ID initializers (`NewId`, `newId`, `CustomId`, `customId`, `_id`) are suppressed from `BrokenId` automatically, while `init --detect --from` pre-lists any remaining unrecognized 24-hex literals as commented `// "<id>"` candidates under `ignoredIds` with `file:line` provenance—uncomment only custom mod IDs (never ignore a mistyped BSG or SPT template ID).

## Sample Output & Alert Glossary

When `-o` writes a report file, `spt-data-diff` prints a quick triage summary to your terminal:

```text
Wrote Markdown report (schemaVersion: 2) to 'C:\Dev\MyMod\porting-report.md'.
Status: Mod impact alerts detected (2 action required, 1 review, 0 informational).
Mod Impact: 6 file(s) scanned, 14/15 ID(s) verified, 3 alert(s).
  Action Required: 2 (Removed: 1, BrokenId: 0, Reparented: 1)
  Review Changes:  1 (Modified)
  Informational:   0 (NewWatchedDescendant)
Next: Open 'C:\Dev\MyMod\porting-report.md' for file:line provenance, before -> after deltas, and fix hints.
```

Inside the Markdown report, `## Mod Impact` groups alerts by urgency with `file:line` provenance, resolved English names, `before -> after` values, and fix hints:

```markdown
#### Action Required (2)

- **[Removed]** `100000000000000000000001` - Dorm room 206 key (Item) [src/LootConfig.cs:14]
  - Removed in after snapshot (Item: Dorm room 206 key).
  - **Fix hint:** Remove or replace this ID in your mod; it no longer exists in the target SPT version.
- **[Reparented]** `100000000000000000000002` - Custom armor plate (Item) [src/Plates.cs:28]
  - Item parent changed: Armor (100000000000000000000010) -> ArmorPlate (100000000000000000000011).
  - **Fix hint:** Verify any parent-category checks, subtree filters, or slot/container rules in your mod still match the new parent.

#### Review Changes (1)

- **[Modified]** `100000000000000000000003` - Factory exit key (Item) [src/Keys.cs:9]
  - items: MaxUses: 20 -> 40
  - economy: flea price: 45000 -> 65000 RUB (+20000 RUB, +44.44%)
  - **Fix hint:** Review the before -> after changes above to confirm your mod's assumptions or overrides are still valid.
```

| Alert Kind | Rule / CI Tier | Urgency Tier | What It Means | What To Do |
|---|---|---|---|---|
| `Removed` | `SDD001` (`error` / `--fail-on action`) | **Action Required** | An item, item sub-slot, clothing template, quest, quest condition, story chapter, trader, recipe, preset, or watched config path existed in `<before>` and was deleted in `<after>`. | Replace or remove references at the listed `file:line`. |
| `BrokenId` | `SDD002` (`error` / `--fail-on action`) | **Action Required** | A referenced 24-hex ID (or watched config path) does not exist in `<before>` or `<after>`. Non-vanilla JSON self-IDs (`_id`, `id`, `newId`, `customId`, and custom item/quest keys) and C#/TS self-ID initializers (`NewId`, `newId`, `CustomId`, `customId`, `_id`) are auto-suppressed. | Fix the typo if it meant a vanilla SPT/EFT ID, or add other custom C#/TS hex IDs to `ignoredIds` in `mod.watch.jsonc` (pre-listed as commented candidates by `init --detect --from`). |
| `Reparented` | `SDD003` (`error` / `--fail-on action`) | **Action Required** | A watched item or clothing template changed `_parent`, or a watched item exited a `watchedParents` category or gained an intermediate parent node. | Re-check `IsOfBaseclass` / parent-tree filters and slot or outfit compatibility rules. |
| `Modified` | `SDD004` (`warning` / `--fail-on review`) | **Review Changes** | Data changed on a referenced entity, `watchedProps` field, or `watchedConfigs` selector (shown with `before -> after` deltas). | Review the changed stats, clothing properties, prices, quest conditions, loot, or config values to verify your mod's balance and logic still hold. |
| `NewWatchedDescendant` | `SDD005` (`note` / `--fail-on any`) | **Informational** | New SPT items were added under one of your `watchedParents` categories. | Check whether your mod needs per-item overrides, blacklist rules, or pricing for the new items. |

## Watch Profiles (`mod.watch.jsonc`)

`spt-data-diff init` generates a commented [`mod.watch.jsonc`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/examples/mod.watch.jsonc) (`schemaVersion: 2`; `schemaVersion: 1` profiles remain supported). Pass `--detect` to pre-populate `scanDirs` in a single scan (narrowing to `1`–`4` active subdirectories when the mod root contains only tooling manifests without references, while keeping `["."]` on mixed-root or wide layouts), `watchedParents` (from `BaseClasses.*`, excluding root `Item`), and `watchedConfigs` (from `ConfigTypes.*` and gated C# `<Stem>Config` DI types) while printing a `Detected:` terminal summary; add `--from <spt-dir|snap.json.gz>` alongside `--detect` to also seed scanned `Traders.*`, `HideoutAreas.*`, unambiguous `QuestTpl.*`, and category-gated `ItemTpl.*` into `watchedIds` with `// <DisplayName>` comments and emit unrecognized non-self-ID 24-hex literals as commented `// "<id>" // ...` candidate lines under `ignoredIds` (`0` active):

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

- **Scanned files & self-skip:** Relative `scanDirs` resolve from the watch file's folder (cross-drive `init --out` emits rooted paths automatically), strip comments across `.cs`, `.ts`, `.mts`, `.cts`, `.js`, `.mjs`, `.cjs`, `.json`, `.jsonc`, `.toml`, `.ini`, `.cfg`, `.yml`, `.yaml`, and `.xml`, blank plain C# and JS/TS string literals ahead of symbolic enum matching (preserving `{...}` and `${...}` interpolation holes and line numbers), skip `*.d.ts`, `*.d.mts`, and `*.d.cts` TypeScript declaration stubs universally (keeping real `.ts`/`.mts`/`.cts` and `.json` files in `types/`), and ignore `.sarif` files, the active watch file, `--out` and `--sarif` targets, and generated `spt-data-diff` JSON/SARIF artifacts. Pointing at an empty or `.dll`-only folder, or listing the same MongoId in both `watchedIds` and `ignoredIds`, emits a warning to `stderr` and the report.
- **Mod-declared self-IDs & commented `ignoredIds`:** Non-vanilla JSON identity fields (`_id`, `id`, `Id`, `ID`, `newId`, `NewId`, `customId`, `CustomId`), custom JSON template keys (`_props`, `_type`, `itemTplToClone`, `newItem`, `QuestName`, `conditions`), and C#/TS self-ID initializers (`NewId`, `newId`, `CustomId`, `customId`, `_id` assigned via `=` or `:` with a 24-hex string or `new MongoId("...")`) are auto-suppressed from `BrokenId`, while vanilla overrides, explicit `watchedIds`, `==`/`===` comparisons, and reference fields (`_tpl`, `sell_category`, `target`, `Template`, `ItemTpl`, `ParentId`, `QuestId`, `Target`, `Id`) stay strict. Running `init --detect --from` checks all remaining scanned 24-hex literals against the snapshot's 15 entity catalog domains and lists unrecognized IDs as commented `// "<id>"` lines inside `ignoredIds` (`0` active until uncommented).
- **Symbolic resolution & enum hints:** Comment-stripped `Traders.*` (`UPPER_SNAKE_CASE`, including `LIGHTHOUSEKEEPER` and `BTR`), `HideoutAreas.*` (TypeScript `UPPER_SNAKE_CASE` and C# PascalCase, skipping sentinel `NOTSET` and inactive `CHRISTMAS_TREE` areas), fail-closed `QuestTpl.*` (resolved strictly when normalized quest titles across `<before>` and `<after>` match a single `MongoId`), and category-gated `ItemTpl.*` (split longest-prefix-first into `TemplateHierarchy` category `Node` subtrees restricted to `Item` templates, with `Money`-only singular/plural and unique `ShortName`/`_name` fallbacks, failing closed on `0` or `>= 2` matches) resolve directly against `<before>` and `<after>` snapshots with `file:line` provenance while honoring `ignoredIds`. When `mod.watch.jsonc` is absent, scanned `ConfigTypes.*` and C# `<Stem>Config` DI types (gated by file `using`, project `global using`, or `.csproj`/`Directory.Build.props` `<Using Include="SPTarkov.Server.Core.Models.Spt.Config" />` within scan roots) are also auto-evaluated against `configs/*.json`; once `mod.watch.jsonc` is present, `watchedConfigs` is the sole config source of truth. Remaining unresolved or ambiguous symbols (`ItemTpl.*`, `QuestTpl.*`, `BaseClasses.*` mapped to canonical `Node._name` parent hints, and unwatched configs) surface guidance in Markdown `## Mod Impact`, `-o` summaries, and on `stderr` when `0` referenced MongoIds are found.
- **Default excluded folders:** Omitting `excludeDirs` (or `null`) skips `.*`, `bin`, `obj`, `dist`, `build`, `out`, `artifacts`, `node_modules`, `schemas`, `tools`, `tests`, and `*Tests*` (pass `--include-tests` to scan test folders; setting an `excludeDirs` array replaces the folder defaults while `*.d.ts`, `*.d.mts`, and `*.d.cts` stubs remain skipped).
- **Categories, properties & SPT configs:** `watchedParents` accepts template `_name` category names (such as `"Key"`, `"AmmoBox"`, or `"Headwear"`, preferring category `Node` templates over same-named `Item` templates) or 24-hex parent node IDs; `watchedProps` monitors item fields across scoped items; and `watchedConfigs` monitors `configs/*.json`, `globals.json[:<path>]`, and `bots/core.json[:<path>]` (auto-normalizing `SPT_Runtime/`, `SPT_Data/`, `Aki_Data/`, `Server/`, `configs/`, and `database/` prefixes across SPT 3.11–5.0+).

## Power-User `diff`, CI Gating & JSON Schemas

Use `spt-data-diff diff <before> <after>` when you want the full 9-section SPT server changelog (`items`, `economy`, `configs`, `locations`, `quests`, `traders`, `hideout`, `globals`, `bots`) or fine-grained section and subtree slices:

```powershell
# Full 9-section SPT changelog + Mod Impact, gating CI strictly on mod alerts:
spt-data-diff diff "C:\Snapshots\spt_311.json.gz" "C:\Snapshots\spt_500.json.gz" --watch ".\mod.watch.jsonc" --exit-on-alerts -o ".\full-diff.md"

# Slice to Mod Impact + Items & Quests under the Key template tree:
spt-data-diff diff "C:\Snapshots\spt_416.json.gz" "C:\SPT_500" --watch ".\mod.watch.jsonc" -s impact,items,quests --parent Key

# Lossless machine-readable JSON v2 report (impact-only or full 9-section):
spt-data-diff check "C:\Snapshots\spt_416.json.gz" "C:\Snapshots\spt_500.json.gz" . -f json -o ".\impact.json" --exit-code

# GitHub Actions PR annotations on stdout + SARIF 2.1.0 sidecar in a single pass, failing CI only on Action Required alerts:
spt-data-diff check "C:\Snapshots\spt_416.json.gz" "C:\Snapshots\spt_500.json.gz" . -f github --sarif ".\results.sarif" --fail-on action
```

Example GitHub Actions steps (using `if: '!cancelled()'` so `results.sarif` still uploads when `--fail-on` exits `1`):

```yaml
- name: Check mod against SPT snapshots
  run: spt-data-diff check ./ci/spt_416.json.gz ./ci/spt_500.json.gz . -f github --sarif ./results.sarif --fail-on action

- name: Upload SARIF to GitHub Code Scanning
  if: '!cancelled()'
  uses: github/codeql-action/upload-sarif@v3
  with:
    sarif_file: ./results.sarif
```

- **Subtree slicing (`--parent`):** Passing `-p|--parent <idOrNodeName>` (repeatable) slices all nine game diff sections to matching template subtrees (including `hideout` settings via config slicing, projected stage bonuses and improvements, and owned craft recipes, scav case tiers, and hideout customisations) while keeping `## Mod Impact` evaluated against the full unsliced snapshots.
- **CI & IDE annotations (`--format sarif|github`, `--sarif`, `--fail-on`):** `--format sarif` and single-pass `--sarif <file>` (keeping `stdout` pure when `-o` is omitted) emit SARIF 2.1.0 (`SDD001`..`SDD005`, `1` result per alert with `%SRCROOT%`-relative primary `locations[0]`, `relatedLocations`, watch-profile line `1` fallback, and `partialFingerprints`); `--format github` emits escaped `::error`, `::warning`, and `::notice` commands across up to `3` call sites per alert (`--full` annotates all sites). On `diff`, `sarif`, `github`, `--sarif`, and `--fail-on` require `--watch` or `--scan-dir`.
- **Noise compaction vs. `--full`:** Default Markdown caps `Mod Impact` alerts at 25 per alert kind (preserving full tier counts), caps per-alert details at 8 lines (ordering non-`locations` changes ahead of per-map `locations` lines), rolls up identical `>= 100`-item property transitions, and caps `Verified References` and high-cardinality lists at 25 entries (retaining top movers). Pass `--full` to expand every Markdown alert, detail line, provenance list, table, and GitHub annotation site list; `--format json` is always 100% lossless.
- **Exit codes & `--fail-on`:** `0` = clean (or gating flag omitted), `1` = gated alerts (`--fail-on <action|review|any>`, or `any` on bare `check --exit-code` / `--exit-on-alerts` and `diff --exit-on-alerts`) or any rendered diff/alert (`diff --exit-code`), `2` = invalid CLI arguments or missing/malformed input. Run `spt-data-diff --help` or `spt-data-diff <command> --help` for all flags.
- **JSON Schemas:** JSON reports (`schemaVersion: 2`) validate against [`schemas/diff-report.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v2.schema.json), and watch profiles (`schemaVersion` `1` or `2`) validate against [`schemas/watch-profile.v2.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v2.schema.json) (legacy `v1` schemas remain at [`schemas/diff-report.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/diff-report.v1.schema.json) and [`schemas/watch-profile.v1.schema.json`](https://github.com/TerribleTurtle/spt-data-diff/blob/main/schemas/watch-profile.v1.schema.json)).

## Build from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) with zero third-party runtime packages.

```powershell
dotnet build .\SptDataDiff.slnx -c Release
dotnet test .\SptDataDiff.slnx -c Release --no-build
dotnet pack .\src\SptDataDiff.Cli\SptDataDiff.Cli.csproj -c Release --no-build -o .\artifacts
dotnet tool install --global --add-source .\artifacts SptDataDiff.Cli
```

See [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/CONTRIBUTING.md) for development workflow and live SPT smoke tests, and [CHANGELOG.md](https://github.com/TerribleTurtle/spt-data-diff/blob/main/CHANGELOG.md) for release notes.

## Data Policy

This repository ships zero BSG or SPT game files, locale dumps, snapshots, or hardcoded BSG MongoIds. Point the CLI at your local SPT folders or `.json.gz` snapshots.

## License

MIT. See [LICENSE](https://github.com/TerribleTurtle/spt-data-diff/blob/main/LICENSE).
