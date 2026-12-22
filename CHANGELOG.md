# Changelog

All notable changes to `spt-data-diff` are documented in this file.

## [0.7.1] - 2026-12-22

Per-snapshot `QuestTpl.*` and `ItemTpl.*` silent MongoId rebinding detection across SPT updates, plus official SPT 5.0.0 baseline, documentation, CLI help, and package metadata updates (`schemaVersion: 2`).

### Fixed

- Resolved `QuestTpl.*` and category-gated `ItemTpl.*` references per snapshot (`<before>` and `<after>` independently) in `SymbolicSnapshotResolver` instead of merging both snapshots into one lookup bucket, so constants that keep compiling while silently pointing to a different MongoId across SPT versions (such as SPT 5.0 rotated `QuestTpl.*` quests and rebound `ItemTpl.*` items) emit explicit `Modified` (`SymbolicReference`) alerts with `before -> after` ID details and `file:line` provenance across Markdown, JSON, SARIF, and GitHub Actions annotations instead of failing closed as unresolved (while preserving fail-closed intra-snapshot ambiguity guards and cross-tier `EnName`/`ShortName` protection).

### Changed

- Refreshed `tools/upstream-baseline.json` to official SPT `5.0.0` (`SP-Tushonka/build` `5.0.0` and `SPTushonka.Server.Core` `5.0.0`), cleaned up stale preview wording in `.github/scripts/sync-upstream-issue.ps1`, and updated `README.md`, `docs/REFERENCE.md`, `CONTRIBUTING.md`, CLI `--help`, `.csproj` descriptions, and `.github/ISSUE_TEMPLATE/bug_report.yml` for official SPT `3.11-5.0` support.

## [0.7.0] - 2026-12-21

Explicit quest reward metadata and item-detail deltas in Markdown and mod-impact reports, `QuestVariable` catalog indexing and expanded symbolic `Traders.*` alias resolution, runtime `sptLogger*.json` server config loading, automated upstream watch tooling, and internal Core partial-file modularization (`schemaVersion: 2`).

### Added

- Indexed quest condition variables (`QuestVariable`) in `ImpactAnalyzer`, `MarkdownDiffRenderer`, and `SarifDiffRenderer` so referenced quest variable IDs verify cleanly instead of triggering `BrokenId`, and expanded symbolic `Traders.*` alias resolution in `SymbolicSnapshotResolver`.
- Loaded runtime `sptLogger*.json` server configuration files alongside `configs/*.json` in `ConfigReader`.
- Added scheduled upstream drift-watch workflows and local tooling (`tools/check-upstream.ps1`, `.github/workflows/upstream-watch.yml`, `.github/scripts/sync-upstream-issue.ps1`), including automatic local snapshot archiving on `-WriteBaseline`.
- Added an unofficial community tool disclaimer to `README.md`.

### Fixed

- Rendered explicit quest reward field deltas (`gameMode`, `availableInGameEditions`, `loyaltyLevel`, `findInRaid`, `isEncoded`, `isHidden`, `unknown`, `message`, `illustrationConfig`, and nested item/attachment details) in `MarkdownDiffRenderer` and `ImpactAnalyzer` via a shared `QuestRewardDeltaDescriber`, replacing identical before-and-after reward lines when only secondary fields change and aligning `ImpactAnalyzer` item-reward `value` formatting with Markdown.

### Changed

- Split large `SptDataDiff.Core` classes (`ImpactAnalyzer`, `ModDirectoryScanner`, `MarkdownDiffRenderer`, and `LocationReader`) into focused partial files and helper modules with no public API or schema changes.

## [0.6.0] - 2026-12-08

SARIF 2.1.0 and GitHub Actions CI annotations (`--format sarif|github`, single-pass `--sarif <file>`), `--fail-on <action|review|any>` alert-tier gating, fail-closed `QuestTpl.*` and category-gated `ItemTpl.*` symbolic resolution, C#/TS self-ID `BrokenId` suppression, `.mts`/`.cts`/`.mjs`/`.cjs`/`.toml`/`.ini` and C# global-using scanner polish, single-scan `init --detect --from` with commented `ignoredIds` candidates, and `HideoutDiffEngine` `--parent` leak fixes (`schemaVersion: 2`).

### Added

- Expanded `ModDirectoryScanner` coverage to `.mts`, `.cts`, `.mjs`, `.cjs` (skipping `*.d.mts` and `*.d.cts` TypeScript declaration stubs alongside `*.d.ts`), `.toml` (`#` comments outside basic/literal single-line and multi-line strings), and `.ini` (`#` and `;` comments), excluded `.sarif` files and `spt-data-diff` SARIF 2.1.0 JSON artifacts in `IsSptDataDiffArtifactRoot`, and exposed `Ordinal`-sorted canonical `ModScanResult.ScannedFiles`.
- Blanked plain JS, TS, and C# string literals ahead of `SymbolicEnumCandidateRegex` while preserving `{...}` and `${...}` nested interpolation holes and exact 1-based line numbers.
- Added project-scoped C# `global using SPTarkov.Server.Core.Models.Spt.Config;` and `.csproj` / `Directory.Build.props` `<Using Include="SPTarkov.Server.Core.Models.Spt.Config" />` detection strictly within `.csproj` and scan-root boundaries (honoring `Alias` and `Remove` attributes with DTD-prohibited XML parsing).
- Extended automatic `BrokenId` self-ID suppression (`ModDeclaredIds`) to C# and TS/JS non-comparison initializers (`NewId`, `newId`, `CustomId`, `customId`, and `_id` assigned via `=` or `:` with a 24-hex string or `new MongoId("...")`), keeping vanilla overrides, explicit `watchedIds`, `==`/`===` comparisons, ternary expressions, and reference fields (`Template`, `ItemTpl`, `ParentId`, `QuestId`, `Target`, `Id`) strict.
- Surfaced `[JsonIgnore]` `ImpactReport.WatchProfileWarning` across Markdown `## Mod Impact` / `## Summary`, `-o` terminal summaries, and `stderr` when `watchedIds` and `ignoredIds` list overlapping MongoIds, without altering `schemas/*.schema.json`.
- Added fail-closed snapshot-backed `QuestTpl.*` and category-gated `ItemTpl.*` symbolic resolution in `SymbolicSnapshotResolver` with zero hardcoded BSG MongoIds: resolves `QuestTpl.<MEMBER>` across `<before>` and `<after>` quest titles (`NameLocaleKey`, `<id> name`, `<id> Name`, `RawQuestName`) strictly on `1` unique `MongoId`, splits `ItemTpl.<PREFIX>_<REST>` longest-prefix-first into `TemplateHierarchy` category `Node` subtrees (`Type == "Item"`, supporting `ItemTpl` category aliases such as `BARTER -> BarterItem`, `Money`-only singular/plural fallback, and unique `ShortName`/`_name` fallback when `<id> Name` yields `0` hits), fails closed into `SymbolicReferenceHint` on `0` or `>= 2` matches, and honors `ignoredIds`.
- Added pure-BCL `SarifDiffRenderer` (`--format sarif` and single-pass `--sarif <file>`) and `GitHubAnnotationsDiffRenderer` (`--format github`) on `check` and `diff`, `--fail-on <action|review|any>` alert-tier exit gating (`AlertFailThreshold` and `DiffReport.HasAlertsAtOrAbove`, implicitly enabling exit-1 alert gating while keeping `any` on bare `--exit-code` / `--exit-on-alerts`), and synced `check --help` (`--impact-only`, `--exit-on-alerts`, full 10-token `--section` list, `--sarif`, `--fail-on`) and `diff --help`:
  - Emits SARIF 2.1.0 with rules `SDD001`..`SDD005` (`Removed`, `BrokenId`, `Reparented`, `Modified`, `NewWatchedDescendant`), `1` `result` per `ImpactAlert` (`%SRCROOT%`-relative `locations[0]` with `.`/`..` dot-segment normalization, RFC 3986 path-segment escaping, and `file:///` fallback without `uriBaseId` outside `%SRCROOT%`, plus `originalUriBaseIds`, `relatedLocations` for `Provenance[1..]`, watch-profile `startLine: 1` fallback, and deterministic SHA-256 `partialFingerprints`), and tool execution notifications for `ScanWarning` and `WatchProfileWarning`.
  - Emits escaped GitHub Actions `::error`, `::warning`, and `::notice` workflow commands (`3` call sites per alert by default or all sites under `--full`, plus `ScanWarning` and `WatchProfileWarning`), enforces input/`SPT_Data`/watch/`--out` overlap guards and `ExcludedOutputFiles` on `--sarif <file>`, rejects `-f sarif|github`, `--sarif`, and `--fail-on` on `diff` without `--watch` or `--scan-dir` (`exit 2`), and preserves raw `stdout` purity when `-o` is omitted.
- Upgraded `spt-data-diff init --detect [--from <source>]` to partition `ModScanResult.ScannedFiles` in a single directory scan (`O(files)`), print a `Detected:` terminal summary, and sync `init --help` (keeping plain `spt-data-diff init .` byte-identical to `examples/mod.watch.jsonc`):
  - Single-scan folder narrowing canonicalizes the mod root, recognizes `.mjs`/`.cjs`/`.mts`/`.cts` root tooling manifests, rejects root manifests with `MongoId` or symbolic provenance and late non-manifest root files, and preserves `1`–`4` active subdirectory narrowing and cross-drive `--out`.
  - Passes `TemplateHierarchy.FromSnapshots(snapshot, snapshot)` under `--from` to seed resolved `QuestTpl.*` (formatted via `SptNameResolver.GetQuestName`) and category-gated `ItemTpl.*` alongside `Traders.*` and `HideoutAreas.*` into `// <DisplayName>` `watchedIds`.
  - Added `ImpactAnalyzer.ContainsSnapshotCatalogId(SptSnapshot, MongoId)` across all 15 entity catalog domains (honoring canonicalized config ephemeral `_id` stripping) to emit unrecognized non-`ModDeclaredIds` 24-hex literals under `--from` as commented `// "<id>" // ...` candidate lines with `file:line` provenance inside `ignoredIds` (`0` active).
- Added `docs/REFERENCE.md` for full CLI flags, alert tiers, symbolic resolution rules, watch-profile mechanics, and CI workflows, tightened `README.md` into a quickstart-first landing page targeting SPT 3.11-4.1 (with full GitHub links for NuGet.org and standalone release archives), and refreshed `SptDataDiff.Cli` NuGet `<Description>` and `<PackageTags>`.

### Fixed

- Closed six `HideoutDiffEngine` `--parent` subtree slicing leaks: sliced `hideout/settings.json` via `ConfigsDiffEngine.TrySliceConfigElement`, guarded non-item `HideoutAreaEntry` and `HideoutStage` scalars behind `!filter.IsActive` (retaining item-filtered `Stage.Container`), projected `HideoutBonus` (`TemplateId` and `Filter`) and `HideoutImprovement` (`Requirements` and `Bonuses`, omitting `ImprovementTime`-only diffs under `--parent`), retained `DiffSingleRecipe` scalars strictly when `EndProduct` matches `--parent`, suppressed `DiffScavRecipes` scalars on one-sided payment matches, guarded unowned `Global` and all `Slot` hideout customisation scalars, and filtered hideout `Requirements` and `Conditions` via `ConfigsDiffEngine.ContainsAnyAllowedId`.

## [0.5.0] - 2026-12-07

Snapshot-backed symbolic resolution for `Traders.*`, `HideoutAreas.*` (TypeScript and C# PascalCase), and profile-free SPT configs (`ConfigTypes.*` and C# `<Stem>Config` DI types), opt-in `spt-data-diff init --detect [--from <source>]` watch-profile pre-population, and `Node`-first template hierarchy resolution (`schemaVersion: 2`).

### Added

- Line-accurate symbolic `SourceProvenance` (`SymbolicReference` and `SymbolicConfigProvenance`) in `ModDirectoryScanner` across comment-stripped `.cs`, `.ts`, and `.js` files, adding C# PascalCase `HideoutAreas.<Member>` detection and closed-set detection for the 28 SPT `<Stem>Config` DI types in `.cs` files importing `SPTarkov.Server.Core.Models.Spt.Config` (or fully-qualified `SPTarkov.Server.Core.Models.Spt.Config.<Stem>Config`) with string-literal and member-declaration false-positive guards.
- Snapshot-backed `SymbolicSnapshotResolver` and `ImpactAnalyzer` resolution with zero hardcoded BSG MongoIds:
  - Resolves `Traders.*` (`UPPER_SNAKE_CASE`) against `Locales["{id} Nickname"]` and `Base.Nickname` (including `LIGHTHOUSEKEEPER -> Lightkeeper` and `BTR -> BTR Driver` across SPT 3.11–5.0+ nickname shifts).
  - Resolves TypeScript `UPPER_SNAKE_CASE` and C# PascalCase `HideoutAreas.*` (`HideoutAreas.WaterCloset`, `IntelligenceCenter`, `AirFilteringUnit`, `ChristmasIllumination`) via integer `HideoutAreaEntry.Type` (`0..27`), silently skipping sentinel (`NOTSET = -1`) and inactive (`CHRISTMAS_TREE = 21`) areas and respecting `WatchProfile.IgnoredIds`.
  - Auto-evaluates scanned `ConfigTypes.*` and C# `<Stem>Config` files against `configs/*.json` with `file:line` provenance strictly when `mod.watch.jsonc` is absent (`profile is null`), leaving `WatchProfile.WatchedConfigs` as the sole config source of truth when a watch profile is active.
  - Maps `BaseClasses.*` symbols to canonical `Node._name` suggestions in `[JsonIgnore]` `SymbolicReferenceHint` alongside `[JsonIgnore]` `ResolvedSymbolicSummary` notes in Markdown `## Mod Impact` and `-o` terminal summaries without altering `schemas/*.schema.json`.
- Opt-in smart watch-profile generation via `spt-data-diff init [mod-dir] --detect [--from <spt-dir|snap.json.gz>]` (keeping plain `spt-data-diff init .` byte-identical to `examples/mod.watch.jsonc` and rejecting `--from` without `--detect` with `exit 2`):
  - Pre-populates `watchedConfigs` (`ConfigTypes.*` and gated C# `<Stem>Config` DI types), `watchedParents` (`BaseClasses.*` mapped to canonical category `Node._name` strings, excluding root `Item`), and narrowed `scanDirs` (`1`–`4` active subdirectories when the mod root contains zero non-manifest scannable files, retaining `[normalizedScanDir]` on mixed-root or `> 4`-subdirectory layouts and emitting a `stderr` warning on `.dll`-only folders).
  - Resolves scanned `Traders.*` and `HideoutAreas.*` against `--from <spt-dir|snap.json.gz>` into sorted 24-hex `watchedIds` entries with sanitized `// <DisplayName>` JSONC comments and `--out` overlap protection.

### Changed

- Updated `TemplateHierarchy.ResolveMatchingRoots` and `ResolveSubtree` to prefer category `Node` templates over same-named `Item` templates (such as the `"AmmoBox"` category `Node` vs. the `"Wooden ammo box"` `LootContainer` `Item`), falling back to `Item` matches only when no `Node` matches the query.

## [0.4.0] - 2026-12-07

SPT 3.11–5.0+ compatibility (`schemaVersion: 2`), `spt-data-diff check` one-command mod porting workflow, `hideout`/`globals`/`bots` diff sections, clothing and item sub-slot MongoId coverage, JSON self-ID `BrokenId` suppression and symbolic enum hints, major-version Markdown rollups (`--full`), and urgency-grouped Mod Impact alerts.

### Added

- `check` command (`spt-data-diff check <before> <after> [mod-dir]`) defaulting `[mod-dir]` to `.`, auto-discovering `<mod-dir>/mod.watch.jsonc`, rendering Mod Impact only by default, and exiting `1` on `--exit-code` strictly when actionable Mod Impact alerts exist.
- `diff --impact-only`, `-s|--section impact` (combinable as `-s impact,items`), and `--exit-on-alerts` flags, plus concise `-o|--out` terminal `stdout` summaries (including suppressed JSON self-ID counts and symbolic enum hints), `stderr` warnings and hints on `0`-file / `.dll`-only or symbolic-only scans, and `--out` self-scan exclusion.
- Optional `database/templates/customization.json` loading and `<id> Name` / `<id> ShortName` locale retention in `SptSnapshot` (`schemaVersion: 2`), with backward-compatible `.v2.json.gz` deserialization when `"customization"` is omitted or `null`.
- SPT 5.0 Quest and Location diff coverage: `isStoryQuest`, `notDisplayedQuest`, `inBufferZoneOnly`, `StoryChapterId` (`mainQuests.json` + `mainQuestNotes.json`), `Conditions.AutoStart`, pruned `quests.json[id].localization.en` English name fallback seeding, `LocationUnlock` / `TraderDialogueUnlock` / `CompletableItem` resolution, 5.0 map flags, `AccessRequirements` (`access.menu_*`/`transit_*`), 1-to-1 `BossSpawns` (`BossLocationSpawn[]`), and `Extracts` (`exits`, `secretExits`, `allExtracts.json`).
- Three new diff sections (`--section hideout,globals,bots`) with `--parent` template subtree slicing:
  - `hideout`: `settings.json`, `areas.json` (stripping ephemeral bonus/improvement IDs and retaining `hideout_area_<type>_name` locales), `production.json` (`recipes` and `scavRecipes`, including bare `QuestComplete` requirements), and `customisation.json` (stripping ephemeral condition IDs).
  - `globals`: `globals.json` `config` (unordered 24-hex sets and `RestrictionsInRaid` keyed by `TemplateId`), `Mastering`, `ItemPresets` (canonical item trees stripping ephemeral `_parent`/`_id`/`parentId`), `bot_presets`, `BotWeaponScatterings`, and `LocationInfection`.
  - `bots`: `bots/core.json` and curated `bots/types/*.json` health variants, experience, slot chances, equipment/ammo/item/mod pools, `[]`/`{}`-normalized generation weights/whitelists, and `skills.Common` (skipping procedural build/difficulty blobs so `.json.gz` snapshots remain `< 10 MB`).
- Lossless `items.reparentings` and `items.bulkPropertyRollups` (`>= 100` identical `_props` and mirrored `_props` spine property changes) in `DiffReport`, default `Mod Impact` Markdown caps (`25` alerts per alert kind preserving full tier counts, `8` detail lines per alert sorting non-`locations` deltas ahead of `locations` lines, and `3`-entry provenance previews), and `--full` on `spt-data-diff check` and `diff` to expand all `Mod Impact` alerts/details/provenance, bulk property rollups, `Verified References`, high-cardinality `Economy`/`Locations`/`Traders`/`Quests`/`Bots` lists (top-25 capped by default), and inline set/multiset previews.
- Urgency-grouped Markdown `## Mod Impact` output (`Action Required`, `Review Changes`, `Informational`) placed first in `## Summary` with tailored fix hints (including `ignoredIds` and `watchedConfigs` guidance), suppressed JSON self-ID notes, symbolic enum hints, `ScanWarning` callouts, plain-English entity labels, and null-safe `DiffReport.NameResolver` 24-hex ID resolution across set diffs, quest conditions/rewards, multi-group trader barter offers, hideout scav recipes/customisations, weapon mastering, and bot mod slots.
- `Reparented` Mod Impact alert kind (detecting watched item and clothing `_parent` changes, `watchedParents` subtree exits, and intermediate-node insertions), plus catalog indexing and domain-removal checks ahead of `Config` fallback for `Customization` / `CustomizationNode` (including `_proto` prototypes and `Modified` `_name` & `_props` deltas), `ItemSlot` (`Slots`, `Grids`, `Chambers`, `StackSlots`, `Cartridges`), `QuestCondition` (recursive counter/visibility conditions), `StoryChapter`, `HideoutArea`, `HideoutRecipe`, `HideoutCustomisation`, and `ItemPreset` MongoIds.
- `watchedConfigs` support for `globals.json[:<path>]` and `bots/core.json[:<path>]` (with `[SPT_Runtime/][SPT_Data/|Aki_Data/][Server/]` prefix normalization across `configs/` and `database/`), urgency-sorted alerts (`Removed -> BrokenId -> Reparented -> Modified -> NewWatchedDescendant`), and concrete `before -> after` deltas across watched clothing and all nine diff sections.
- Extension-aware `ModDirectoryScanner` comment stripping for `.cfg` (`#`/`;`), `.yml`/`.yaml` (`#`), and `.xml` (`<!-- -->` and CDATA) alongside `.cs`/`.ts`/`.js`/`.json`/`.jsonc`, universal `*.d.ts` TypeScript declaration stub skipping (preserving real source and JSON files in `types/`), default `build`/`out`/`artifacts` directory exclusions, and automatic self-poisoning skip for generated `DiffReport`/`WatchProfile`/`SptSnapshot` JSON artifacts.
- Automatic `BrokenId` suppression for non-vanilla JSON/JSONC identity fields (`_id`, `id`, `Id`, `ID`, `newId`, `NewId`, `customId`, `CustomId`) and custom template keys (`_props`, `_type`, `itemTplToClone`, `newItem`, `QuestName`, `conditions`) with malformed-JSON raw-hex fallback (preserving vanilla overrides, explicit `watchedIds`, broken `_tpl`/`sell_category`/`target`/dangling `parentId` references, and C#/TS literals), plus comment-stripped `UPPER_SNAKE_CASE` C#/TS/JS symbolic SPT enum detection (`ItemTpl`, `BaseClasses`, `Traders`, `QuestTpl`, `HideoutAreas`, `ConfigTypes` mapped to `watchedConfigs` filenames) without altering `schemas/diff-report.v2.schema.json`.
- `schemas/diff-report.v2.schema.json` and `schemas/watch-profile.v2.schema.json` while keeping `schemas/*.v1.schema.json` untouched on disk.

### Changed

- Bumped snapshot and diff report `schemaVersion` to `2` with actionable regeneration and `.json.gz` gzip diagnostics; `WatchProfileLoader` and `ImpactAnalyzer` accept both `schemaVersion` `1` and `2`, `spt-data-diff init` emits `schemaVersion: 2` (with cross-drive / cross-root `scanDirs` support), and `SptDataLoader.TryResolveDataPaths` auto-resolves SPT `3.11` through `5.0+` install roots (`SPT_Data`, `SPT_Data/Server`, `SPT_Runtime/SPT_Data`, `Aki_Data/Server`, and `database/`) with modded 3.11 reader fallbacks (blank optional int strings, array-root `production.json` + optional `hideout/scavcase.json`, symmetric string/object `composedKey`) and resolved `DataRoot` `--out` overlap protection.
- Updated CLI `--help` and usage error output with contextual per-subcommand help, exit-code documentation (`0`, `1`, `2`), and a concise `0`-argument PowerShell overview, simplified starter `mod.watch.jsonc` comments in plain English, refreshed `SptDataDiff.Cli` and `SptDataDiff.Core` package descriptions around mod porting, and updated `README.md`, `CONTRIBUTING.md`, and the GitHub bug report template for Windows PowerShell and `check` workflows.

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
