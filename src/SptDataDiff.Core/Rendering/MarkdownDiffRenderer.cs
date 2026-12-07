using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static class MarkdownDiffRenderer
{
    public const int DefaultLooseLootMarkdownCap = 25;

    public static string Render(DiffReport report, DiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Render(report, options.FullMarkdown);
    }

    public static string Render(DiffReport report, bool fullMarkdown = false)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.SchemaVersion != SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported diff report schemaVersion '{report.SchemaVersion}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        var sb = new StringBuilder(4096);
        Line(sb, "# SPT Data Diff Report");
        Line(sb);
        Line(sb, $"- **Schema version:** {IntStr(report.SchemaVersion)}");

        if (report.ParentFilters.Count > 0)
        {
            var filters = string.Join(", ", report.ParentFilters.Select(static f => $"`{EscapeInlineCode(f)}`"));
            Line(sb, $"- **Parent filter(s):** {filters}");
        }

        if (report.UnresolvedParentFilters.Count > 0)
        {
            var unresolved = string.Join(", ", report.UnresolvedParentFilters.Select(static f => $"`{EscapeInlineCode(f)}`"));
            Line(sb, $"- **Warning: Unresolved parent filter(s):** {unresolved}");
        }

        Line(
            sb,
            report.HasChangesOrAlerts
                ? "- **Status:** Changes or impact alerts detected."
                : "- **Status:** No changes detected.");
        Line(sb);

        RenderSummaryTable(sb, report);

        if (report.Impact is { } impact)
        {
            Line(sb);
            RenderImpactSection(sb, impact);
        }

        if (report.Items is { HasChanges: true } items)
        {
            Line(sb);
            RenderItemsSection(sb, items, fullMarkdown);
        }

        if (report.Economy is { HasChanges: true } economy)
        {
            Line(sb);
            RenderEconomySection(sb, economy);
        }

        if (report.Configs is { HasChanges: true } configs)
        {
            Line(sb);
            RenderConfigsSection(sb, configs);
        }

        if (report.Locations is { HasChanges: true } locations)
        {
            Line(sb);
            RenderLocationsSection(sb, locations, fullMarkdown);
        }

        if (report.Quests is { HasChanges: true } quests)
        {
            Line(sb);
            RenderQuestsSection(sb, quests);
        }

        if (report.Traders is { HasChanges: true } traders)
        {
            Line(sb);
            RenderTradersSection(sb, traders);
        }

        if (report.Hideout is { HasChanges: true } hideout)
        {
            Line(sb);
            RenderHideoutSection(sb, hideout);
        }

        if (report.Globals is { HasChanges: true } globals)
        {
            Line(sb);
            RenderGlobalsSection(sb, globals);
        }

        if (report.Bots is { HasChanges: true } bots)
        {
            Line(sb);
            RenderBotsSection(sb, bots);
        }

        return sb.ToString();
    }

    private static void RenderSummaryTable(StringBuilder sb, DiffReport report)
    {
        Line(sb, "## Summary");
        Line(sb);
        Line(sb, "| Section | Status |");
        Line(sb, "|---|---|");

        if (report.Items is { } items)
        {
            Line(sb, $"| Items | {FormatAddRemoveModStatus(items.Added.Count, items.Removed.Count, items.Modified.Count)} |");
        }

        if (report.Economy is { } econ)
        {
            var status = !econ.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("categories", econ.AddedCategories.Count + econ.RemovedCategories.Count + econ.ModifiedCategories.Count),
                    ("handbook items", econ.AddedHandbookItems.Count + econ.RemovedHandbookItems.Count + econ.ModifiedHandbookItems.Count),
                    ("flea prices", econ.AddedFleaPrices.Count + econ.RemovedFleaPrices.Count + econ.ModifiedFleaPrices.Count));
            Line(sb, $"| Economy | {status} |");
        }

        if (report.Configs is { } cfg)
        {
            Line(sb, $"| Configs | {FormatAddRemoveModStatus(cfg.AddedFiles.Count, cfg.RemovedFiles.Count, cfg.ModifiedFiles.Count, "file")} |");
        }

        if (report.Locations is { } loc)
        {
            Line(sb, $"| Locations | {FormatAddRemoveModStatus(loc.AddedMaps.Count, loc.RemovedMaps.Count, loc.ModifiedMaps.Count, "map")} |");
        }

        if (report.Quests is { } q)
        {
            Line(sb, $"| Quests | {FormatAddRemoveModStatus(q.Added.Count, q.Removed.Count, q.Modified.Count)} |");
        }

        if (report.Traders is { } t)
        {
            Line(sb, $"| Traders | {FormatAddRemoveModStatus(t.Added.Count, t.Removed.Count, t.Modified.Count)} |");
        }

        if (report.Hideout is { } hideout)
        {
            var status = !hideout.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("settings", hideout.SettingsChanges.Count),
                    ("areas", hideout.AddedAreas.Count + hideout.RemovedAreas.Count + hideout.ModifiedAreas.Count),
                    ("recipes", hideout.AddedRecipes.Count + hideout.RemovedRecipes.Count + hideout.ModifiedRecipes.Count),
                    ("scav recipes", hideout.AddedScavRecipes.Count + hideout.RemovedScavRecipes.Count + hideout.ModifiedScavRecipes.Count),
                    ("customisations", hideout.AddedCustomisations.Count + hideout.RemovedCustomisations.Count + hideout.ModifiedCustomisations.Count));
            Line(sb, $"| Hideout | {status} |");
        }

        if (report.Globals is { } globals)
        {
            var status = !globals.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("config properties", globals.ConfigChanges.Count),
                    ("mastering entries", globals.AddedMastering.Count + globals.RemovedMastering.Count + globals.ModifiedMastering.Count),
                    ("item presets", globals.AddedItemPresets.Count + globals.RemovedItemPresets.Count + globals.ModifiedItemPresets.Count),
                    ("bot presets", globals.AddedBotPresets.Count + globals.RemovedBotPresets.Count + globals.ModifiedBotPresets.Count),
                    ("weapon scatterings", globals.AddedWeaponScatterings.Count + globals.RemovedWeaponScatterings.Count + globals.ModifiedWeaponScatterings.Count),
                    ("location infections", globals.LocationInfectionChanges.Count));
            Line(sb, $"| Globals | {status} |");
        }

        if (report.Bots is { } bots)
        {
            var status = !bots.HasChanges
                ? "No changes"
                : FormatPartsStatus(
                    ("core properties", bots.CoreChanges.Count),
                    ("bot types", bots.AddedTypes.Count + bots.RemovedTypes.Count + bots.ModifiedTypes.Count));
            Line(sb, $"| Bots | {status} |");
        }

        if (report.Impact is { } impact)
        {
            var alertPart = impact.Alerts.Count == 0
                ? "0 alerts"
                : $"{IntStr(impact.Alerts.Count)} alert(s)";
            Line(
                sb,
                $"| Mod Impact | {alertPart} ({IntStr(impact.VerifiedIdCount)}/{IntStr(impact.DistinctReferencedIdCount)} ID(s) verified across {IntStr(impact.ScannedFileCount)} file(s)) |");
        }
    }

    private static void RenderImpactSection(StringBuilder sb, ImpactReport impact)
    {
        Line(sb, "## Mod Impact");
        Line(sb);
        Line(
            sb,
            $"- **Scanned files:** {IntStr(impact.ScannedFileCount)} · **Distinct referenced IDs:** {IntStr(impact.DistinctReferencedIdCount)} · **Verified IDs:** {IntStr(impact.VerifiedIdCount)}");
        Line(sb);
        Line(sb, "### Alerts");
        Line(sb);

        if (impact.Alerts.Count == 0)
        {
            Line(sb, "- No impact alerts.");
        }
        else
        {
            foreach (var alert in impact.Alerts)
            {
                var label = !string.IsNullOrWhiteSpace(alert.DisplayName)
                    ? $" - {EscapeInlineText(alert.DisplayName)} ({alert.EntityKind ?? "Unknown"})"
                    : alert.EntityKind is { Length: > 0 } ek
                        ? $" ({ek})"
                        : string.Empty;
                var prov = FormatProvenanceList(alert.Provenance);
                Line(sb, $"- **[{alert.Kind}]** `{EscapeInlineCode(alert.Target)}`{label} [{prov}]");
                foreach (var detail in alert.Details)
                {
                    Line(sb, $"  - {EscapeInlineText(detail)}");
                }
            }
        }

        if (impact.VerifiedIds.Count > 0)
        {
            Line(sb);
            Line(sb, "### Verified References");
            Line(sb);
            Line(sb, "| ID | Kind | Name | Provenance |");
            Line(sb, "|---|---|---|---|");
            foreach (var v in impact.VerifiedIds)
            {
                Line(
                    sb,
                    $"| `{v.Id.Value}` | {EscapeTableCell(v.EntityKind)} | {EscapeTableCell(v.DisplayName)} | {EscapeTableCell(FormatProvenanceList(v.Provenance))} |");
            }
        }
    }

    private static void RenderItemsSection(StringBuilder sb, ItemsDiffSection items, bool fullMarkdown)
    {
        Line(sb, "## Items");

        if (items.Added.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Items");
            Line(sb);
            foreach (var item in items.Added)
            {
                var parent = item.ParentId is { } pid
                    ? $", parent: {EscapeInlineText(item.ParentDisplayName ?? pid.Value)} (`{pid.Value}`)"
                    : string.Empty;
                Line(sb, $"- **{EscapeInlineText(item.DisplayName)}** ({EscapeInlineText(item.ShortName)}) - `{item.Id.Value}` [{item.Type}{parent}]");
            }
        }

        if (items.Removed.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Items");
            Line(sb);
            foreach (var item in items.Removed)
            {
                var parent = item.ParentId is { } pid
                    ? $", parent: {EscapeInlineText(item.ParentDisplayName ?? pid.Value)} (`{pid.Value}`)"
                    : string.Empty;
                Line(sb, $"- **{EscapeInlineText(item.DisplayName)}** ({EscapeInlineText(item.ShortName)}) - `{item.Id.Value}` [{item.Type}{parent}]");
            }
        }

        if (items.Reparentings.Count > 0)
        {
            Line(sb);
            Line(sb, "### Parent Hierarchy Migrations");
            Line(sb);
            Line(sb, "| From Parent | To Parent | Items |");
            Line(sb, "|---|---|---|");
            foreach (var group in items.Reparentings)
            {
                var fromCell = FormatParentTableCell(group.BeforeParentId, group.BeforeParentDisplayName);
                var toCell = FormatParentTableCell(group.AfterParentId, group.AfterParentDisplayName);
                Line(sb, $"| {fromCell} | {toCell} | {IntStr(group.ItemCount)} |");
            }
        }

        if (items.BulkPropertyRollups.Count > 0)
        {
            Line(sb);
            Line(sb, "### Bulk Schema Property Rollups");
            Line(sb);
            Line(sb, "| Property | Change | Value | Items |");
            Line(sb, "|---|---|---|---|");
            foreach (var rollup in items.BulkPropertyRollups)
            {
                var propCell = $"`{EscapeTableCell(EscapeInlineCode("_props." + rollup.Path))}`";
                var valueCell = FormatRollupValueCell(rollup);
                Line(sb, $"| {propCell} | {rollup.Kind} | {valueCell} | {IntStr(rollup.ItemCount)} |");
            }
        }

        if (items.Modified.Count > 0)
        {
            var rolledUpKeys = new HashSet<PropertyChangeSignatureKey>();
            if (!fullMarkdown && items.BulkPropertyRollups.Count > 0)
            {
                foreach (var rollup in items.BulkPropertyRollups)
                {
                    rolledUpKeys.Add(ItemsDiffEngine.CreateSignatureKey(rollup));
                }
            }

            Line(sb);
            Line(sb, "### Modified Items");
            Line(sb);

            var collapsedBulkOnlyCount = 0;
            foreach (var mod in items.Modified)
            {
                IReadOnlyList<ScalarFieldChange> visibleSpine = rolledUpKeys.Count == 0
                    ? mod.SpineChanges
                    : mod.SpineChanges
                        .Where(sc => !ItemsDiffEngine.TryCreateMirroredSpineSignatureKey(sc, out var key)
                            || !rolledUpKeys.Contains(key))
                        .ToArray();

                IReadOnlyList<JsonValueChange> visibleProps = rolledUpKeys.Count == 0
                    ? mod.PropsChanges
                    : mod.PropsChanges
                        .Where(pc => !rolledUpKeys.Contains(ItemsDiffEngine.CreateSignatureKey(pc)))
                        .ToArray();

                if (!fullMarkdown && visibleSpine.Count == 0 && visibleProps.Count == 0)
                {
                    collapsedBulkOnlyCount++;
                    continue;
                }

                Line(sb, $"- **{EscapeInlineText(mod.DisplayName)}** ({EscapeInlineText(mod.ShortName)}) - `{mod.Id.Value}` [{mod.Type}]");
                foreach (var sc in visibleSpine)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                foreach (var pc in visibleProps)
                {
                    Line(sb, $"  - {FormatJsonValueChange("_props." + pc.Path, pc)}");
                }
            }

            if (collapsedBulkOnlyCount > 0)
            {
                Line(
                    sb,
                    $"- _... {IntStr(collapsedBulkOnlyCount)} item(s) with only bulk rolled-up property changes omitted (pass `--full` to expand)._");
            }
        }
    }

    private static string FormatParentTableCell(MongoId? parentId, string? parentDisplayName) =>
        parentId is { } pid
            ? $"{EscapeTableCell(parentDisplayName ?? pid.Value)} (`{pid.Value}`)"
            : "none";

    private static string FormatRollupValueCell(BulkPropertyRollup rollup) =>
        rollup.Kind switch
        {
            JsonChangeKind.Added => $"`{EscapeTableCell(FormatJsonPreview(rollup.AfterValue))}`",
            JsonChangeKind.Removed => $"was `{EscapeTableCell(FormatJsonPreview(rollup.BeforeValue))}`",
            JsonChangeKind.Modified =>
                $"`{EscapeTableCell(FormatJsonPreview(rollup.BeforeValue))}` -> `{EscapeTableCell(FormatJsonPreview(rollup.AfterValue))}`",
            JsonChangeKind.SetChanged =>
                $"+{IntStr(rollup.SetAdded?.Count ?? 0)} / -{IntStr(rollup.SetRemoved?.Count ?? 0)}",
            JsonChangeKind.MultisetChanged => EscapeTableCell(FormatMultisetDeltas(rollup.MultisetDeltas)),
            _ => rollup.Kind.ToString(),
        };

    private static void RenderEconomySection(StringBuilder sb, EconomyDiffSection econ)
    {
        Line(sb, "## Economy");

        if (econ.AddedCategories.Count > 0 || econ.RemovedCategories.Count > 0 || econ.ModifiedCategories.Count > 0)
        {
            Line(sb);
            Line(sb, "### Handbook Categories");
            Line(sb);
            foreach (var c in econ.AddedCategories)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(c.DisplayName)} (`{c.Id.Value}`)");
            }

            foreach (var c in econ.RemovedCategories)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(c.DisplayName)} (`{c.Id.Value}`)");
            }

            foreach (var c in econ.ModifiedCategories)
            {
                var bParent = c.BeforeParentDisplayName ?? c.BeforeParentId?.Value ?? "none";
                var aParent = c.AfterParentDisplayName ?? c.AfterParentId?.Value ?? "none";
                Line(sb, $"- **[Moved]** {EscapeInlineText(c.DisplayName)} (`{c.Id.Value}`): parent `{EscapeInlineCode(bParent)}` -> `{EscapeInlineCode(aParent)}`");
            }
        }

        if (econ.AddedHandbookItems.Count > 0 || econ.RemovedHandbookItems.Count > 0 || econ.ModifiedHandbookItems.Count > 0)
        {
            Line(sb);
            Line(sb, "### Handbook Items");
            Line(sb);
            foreach (var i in econ.AddedHandbookItems)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(i.DisplayName)} (`{i.Id.Value}`): {NumStr(i.Price)} RUB in {EscapeInlineText(i.CategoryDisplayName)} (`{i.CategoryId.Value}`)");
            }

            foreach (var i in econ.RemovedHandbookItems)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(i.DisplayName)} (`{i.Id.Value}`): was {NumStr(i.Price)} RUB in {EscapeInlineText(i.CategoryDisplayName)} (`{i.CategoryId.Value}`)");
            }

            foreach (var m in econ.ModifiedHandbookItems)
            {
                var parts = new List<string>(2);
                if (m.CategoryMove is { } mv)
                {
                    var bp = mv.BeforeParentDisplayName ?? mv.BeforeParentId?.Value ?? "none";
                    var ap = mv.AfterParentDisplayName ?? mv.AfterParentId?.Value ?? "none";
                    parts.Add($"category `{EscapeInlineCode(bp)}` -> `{EscapeInlineCode(ap)}`");
                }

                if (m.PriceChange is { } pd)
                {
                    parts.Add($"price {FormatPriceDelta(pd)}");
                }

                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`): {string.Join("; ", parts)}");
            }
        }

        if (econ.AddedFleaPrices.Count > 0 || econ.RemovedFleaPrices.Count > 0 || econ.ModifiedFleaPrices.Count > 0)
        {
            Line(sb);
            Line(sb, "### Flea Market Prices");
            Line(sb);
            foreach (var f in econ.AddedFleaPrices)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(f.DisplayName)} (`{f.Id.Value}`): {NumStr(f.Price)} RUB");
            }

            foreach (var f in econ.RemovedFleaPrices)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(f.DisplayName)} (`{f.Id.Value}`): was {NumStr(f.Price)} RUB");
            }

            foreach (var f in econ.ModifiedFleaPrices)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(f.DisplayName)} (`{f.Id.Value}`): {FormatPriceDelta(f.PriceChange)}");
            }
        }
    }

    private static void RenderConfigsSection(StringBuilder sb, ConfigsDiffSection cfg)
    {
        Line(sb, "## Configs");

        if (cfg.AddedFiles.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Config Files");
            Line(sb);
            foreach (var f in cfg.AddedFiles)
            {
                Line(sb, $"- `{EscapeInlineCode(f)}`");
            }
        }

        if (cfg.RemovedFiles.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Config Files");
            Line(sb);
            foreach (var f in cfg.RemovedFiles)
            {
                Line(sb, $"- `{EscapeInlineCode(f)}`");
            }
        }

        foreach (var fileDiff in cfg.ModifiedFiles)
        {
            Line(sb);
            Line(sb, $"### `{EscapeInlineCode(fileDiff.FileName)}`");
            Line(sb);
            foreach (var change in fileDiff.Changes)
            {
                Line(sb, $"- {FormatJsonValueChange(change.Path, change)}");
            }
        }
    }

    private static void RenderLocationsSection(StringBuilder sb, LocationsDiffSection locations, bool fullMarkdown)
    {
        Line(sb, "## Locations");

        if (locations.AddedMaps.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Maps");
            Line(sb);
            foreach (var m in locations.AddedMaps)
            {
                Line(sb, $"- **{EscapeInlineText(m.DisplayName)}** (`{EscapeInlineCode(m.MapKey)}`, enabled: {BoolStr(m.Enabled)})");
            }
        }

        if (locations.RemovedMaps.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Maps");
            Line(sb);
            foreach (var m in locations.RemovedMaps)
            {
                Line(sb, $"- **{EscapeInlineText(m.DisplayName)}** (`{EscapeInlineCode(m.MapKey)}`, enabled: {BoolStr(m.Enabled)})");
            }
        }

        foreach (var map in locations.ModifiedMaps)
        {
            Line(sb);
            Line(sb, $"### {EscapeInlineText(map.DisplayName)} (`{EscapeInlineCode(map.MapKey)}`)");
            Line(sb);

            if (map.Base is { HasChanges: true } baseDiff)
            {
                foreach (var sc in baseDiff.ScalarChanges)
                {
                    Line(sb, $"- **Base `{EscapeInlineCode(sc.Field)}`:** `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                AppendMongoIdSetDiffBullet(sb, "Base AccessKeys", baseDiff.AccessKeys);
                AppendMongoIdSetDiffBullet(sb, "Base AccessKeysPvE", baseDiff.AccessKeysPvE);

                foreach (var modeDiff in baseDiff.AccessRequirements)
                {
                    foreach (var a in modeDiff.Added)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Added]** {EscapeInlineText(a.DisplayName)} (`{a.ItemId.Value}`) x{IntStr(a.Count)}");
                    }

                    foreach (var r in modeDiff.Removed)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Removed]** {EscapeInlineText(r.DisplayName)} (`{r.ItemId.Value}`) x{IntStr(r.Count)}");
                    }

                    foreach (var m in modeDiff.Modified)
                    {
                        Line(
                            sb,
                            $"- **Base AccessRequirements `{EscapeInlineCode(modeDiff.Mode)}` [Modified]** {EscapeInlineText(m.DisplayName)} (`{m.ItemId.Value}`): count {IntStr(m.BeforeCount)} -> {IntStr(m.AfterCount)}");
                    }
                }
            }

            if (map.StaticLoot is { HasChanges: true } sl)
            {
                foreach (var ac in sl.AddedContainers)
                {
                    Line(sb, $"- **StaticLoot [Added Container]** {EscapeInlineText(ac.ContainerDisplayName)} (`{ac.ContainerId.Value}`): expectedItems={NumStr(ac.ExpectedItemCount)}, items={IntStr(ac.Items.Count)}");
                }

                foreach (var rc in sl.RemovedContainers)
                {
                    Line(sb, $"- **StaticLoot [Removed Container]** {EscapeInlineText(rc.ContainerDisplayName)} (`{rc.ContainerId.Value}`)");
                }

                foreach (var mc in sl.ModifiedContainers)
                {
                    Line(
                        sb,
                        $"- **StaticLoot [Modified Container]** {EscapeInlineText(mc.ContainerDisplayName)} (`{mc.ContainerId.Value}`): expectedItems {NumStr(mc.BeforeExpectedItemCount)} -> {NumStr(mc.AfterExpectedItemCount)}, totalWeight {NumStr(mc.BeforeTotalPoolWeight)} -> {NumStr(mc.AfterTotalPoolWeight)}");
                    foreach (var ai in mc.AddedItems)
                    {
                        Line(sb, $"  - **[Added]** {EscapeInlineText(ai.DisplayName)} (`{ai.ItemId.Value}`): weight={NumStr(ai.RelativeProbability)}, share={PctFromRatio(ai.Share)}");
                    }

                    foreach (var ri in mc.RemovedItems)
                    {
                        Line(sb, $"  - **[Removed]** {EscapeInlineText(ri.DisplayName)} (`{ri.ItemId.Value}`): was weight={NumStr(ri.RelativeProbability)}, share={PctFromRatio(ri.Share)}");
                    }

                    foreach (var mi in mc.ModifiedItems)
                    {
                        Line(
                            sb,
                            $"  - **[Modified]** {EscapeInlineText(mi.DisplayName)} (`{mi.ItemId.Value}`): weight {NumStr(mi.Before.RelativeProbability)} -> {NumStr(mi.After.RelativeProbability)}, share {PctFromRatio(mi.Before.Share)} -> {PctFromRatio(mi.After.Share)}");
                    }
                }
            }

            if (map.StaticAmmo is { HasChanges: true } sa)
            {
                foreach (var ac in sa.AddedCalibers)
                {
                    Line(sb, $"- **StaticAmmo [Added Caliber]** `{EscapeInlineCode(ac.Caliber)}` ({IntStr(ac.Items.Count)} item(s))");
                }

                foreach (var rc in sa.RemovedCalibers)
                {
                    Line(sb, $"- **StaticAmmo [Removed Caliber]** `{EscapeInlineCode(rc.Caliber)}`");
                }

                foreach (var mc in sa.ModifiedCalibers)
                {
                    Line(sb, $"- **StaticAmmo [Modified Caliber]** `{EscapeInlineCode(mc.Caliber)}`: +{IntStr(mc.AddedItems.Count)} / -{IntStr(mc.RemovedItems.Count)} / ~{IntStr(mc.ModifiedItems.Count)}");
                }
            }

            if (map.LooseLoot is { HasChanges: true } ll)
            {
                var visibleAdded = !fullMarkdown && ll.AddedSpawnpoints.Count > DefaultLooseLootMarkdownCap
                    ? ll.AddedSpawnpoints
                        .OrderByDescending(static sp => sp.Summary.ExpectedSpawns)
                        .ThenByDescending(static sp => sp.Summary.ExpectedUnits)
                        .ThenByDescending(static sp => sp.Summary.SpawnpointCount)
                        .ThenBy(static sp => sp.ItemId)
                        .Take(DefaultLooseLootMarkdownCap)
                    : ll.AddedSpawnpoints;

                foreach (var sp in visibleAdded)
                {
                    Line(sb, $"- **LooseLoot [Added]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points={IntStr(sp.Summary.SpawnpointCount)}, expectedSpawns={NumStr(sp.Summary.ExpectedSpawns)}, expectedUnits={NumStr(sp.Summary.ExpectedUnits)}");
                }

                if (!fullMarkdown && ll.AddedSpawnpoints.Count > DefaultLooseLootMarkdownCap)
                {
                    Line(
                        sb,
                        $"- _... {IntStr(ll.AddedSpawnpoints.Count - DefaultLooseLootMarkdownCap)} more LooseLoot [Added] spawnpoint item(s) omitted (pass `--full` to expand)._");
                }

                var visibleRemoved = !fullMarkdown && ll.RemovedSpawnpoints.Count > DefaultLooseLootMarkdownCap
                    ? ll.RemovedSpawnpoints
                        .OrderByDescending(static sp => sp.Summary.ExpectedSpawns)
                        .ThenByDescending(static sp => sp.Summary.ExpectedUnits)
                        .ThenByDescending(static sp => sp.Summary.SpawnpointCount)
                        .ThenBy(static sp => sp.ItemId)
                        .Take(DefaultLooseLootMarkdownCap)
                    : ll.RemovedSpawnpoints;

                foreach (var sp in visibleRemoved)
                {
                    Line(sb, $"- **LooseLoot [Removed]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): was points={IntStr(sp.Summary.SpawnpointCount)}, expectedSpawns={NumStr(sp.Summary.ExpectedSpawns)}");
                }

                if (!fullMarkdown && ll.RemovedSpawnpoints.Count > DefaultLooseLootMarkdownCap)
                {
                    Line(
                        sb,
                        $"- _... {IntStr(ll.RemovedSpawnpoints.Count - DefaultLooseLootMarkdownCap)} more LooseLoot [Removed] spawnpoint item(s) omitted (pass `--full` to expand)._");
                }

                var visibleModified = !fullMarkdown && ll.ModifiedSpawnpoints.Count > DefaultLooseLootMarkdownCap
                    ? ll.ModifiedSpawnpoints
                        .OrderByDescending(static sp => Math.Abs(sp.After.ExpectedSpawns - sp.Before.ExpectedSpawns))
                        .ThenByDescending(static sp => Math.Abs(sp.After.ExpectedUnits - sp.Before.ExpectedUnits))
                        .ThenByDescending(static sp => Math.Abs(sp.After.SpawnpointCount - sp.Before.SpawnpointCount))
                        .ThenBy(static sp => sp.ItemId)
                        .Take(DefaultLooseLootMarkdownCap)
                    : ll.ModifiedSpawnpoints;

                foreach (var sp in visibleModified)
                {
                    Line(
                        sb,
                        $"- **LooseLoot [Modified]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points {IntStr(sp.Before.SpawnpointCount)} -> {IntStr(sp.After.SpawnpointCount)}, expectedSpawns {NumStr(sp.Before.ExpectedSpawns)} -> {NumStr(sp.After.ExpectedSpawns)}, expectedUnits {NumStr(sp.Before.ExpectedUnits)} -> {NumStr(sp.After.ExpectedUnits)}");
                }

                if (!fullMarkdown && ll.ModifiedSpawnpoints.Count > DefaultLooseLootMarkdownCap)
                {
                    Line(
                        sb,
                        $"- _... {IntStr(ll.ModifiedSpawnpoints.Count - DefaultLooseLootMarkdownCap)} more LooseLoot [Modified] spawnpoint item(s) omitted (pass `--full` to expand)._");
                }

                foreach (var fp in ll.AddedForced)
                {
                    Line(sb, $"- **ForcedLoot [Added]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): points={IntStr(fp.Summary.PointCount)}, expectedSpawns={NumStr(fp.Summary.ExpectedSpawns)}");
                }

                foreach (var fp in ll.RemovedForced)
                {
                    Line(sb, $"- **ForcedLoot [Removed]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): was points={IntStr(fp.Summary.PointCount)}");
                }

                foreach (var fp in ll.ModifiedForced)
                {
                    Line(sb, $"- **ForcedLoot [Modified]** {EscapeInlineText(fp.DisplayName)} (`{fp.ItemId.Value}`): expectedSpawns {NumStr(fp.Before.ExpectedSpawns)} -> {NumStr(fp.After.ExpectedSpawns)}");
                }
            }

            if (map.StaticContainers is { HasChanges: true } scDiff)
            {
                foreach (var wd in scDiff.WeaponDeltas)
                {
                    Line(sb, $"- **StaticWeapons** {EscapeInlineText(wd.DisplayName)} (`{wd.Weapon.RootTpl.Value}`): count {IntStr(wd.BeforeCount)} -> {IntStr(wd.AfterCount)}");
                }

                foreach (var ac in scDiff.AddedContainers)
                {
                    Line(sb, $"- **StaticContainers [Added]** {EscapeInlineText(ac.DisplayName)} (`{ac.ContainerId.Value}`): total={IntStr(ac.Summary.TotalCount)}, sumProb={NumStr(ac.Summary.SumProbability)}");
                }

                foreach (var rc in scDiff.RemovedContainers)
                {
                    Line(sb, $"- **StaticContainers [Removed]** {EscapeInlineText(rc.DisplayName)} (`{rc.ContainerId.Value}`): was total={IntStr(rc.Summary.TotalCount)}");
                }

                foreach (var mc in scDiff.ModifiedContainers)
                {
                    Line(
                        sb,
                        $"- **StaticContainers [Modified]** {EscapeInlineText(mc.DisplayName)} (`{mc.ContainerId.Value}`): total {IntStr(mc.Before.TotalCount)} -> {IntStr(mc.After.TotalCount)}, sumProb {NumStr(mc.Before.SumProbability)} -> {NumStr(mc.After.SumProbability)}");
                }

                foreach (var fd in scDiff.ForcedDeltas)
                {
                    var containerLabel = fd.ContainerDisplayName is { Length: > 0 } cn
                        ? $" in {EscapeInlineText(cn)}"
                        : string.Empty;
                    Line(sb, $"- **StaticForced** {EscapeInlineText(fd.ItemDisplayName)} (`{fd.Forced.ItemTpl.Value}`){containerLabel}: count {IntStr(fd.BeforeCount)} -> {IntStr(fd.AfterCount)}");
                }
            }

            if (map.BossSpawns is { HasChanges: true } bossDiff)
            {
                AppendBossSpawnsDiff(sb, bossDiff);
            }

            if (map.Extracts is { HasChanges: true } extDiff)
            {
                AppendExitListDiff(sb, "Exit", extDiff.Exits);
                AppendSecretExitListDiff(sb, extDiff.SecretExits);
                AppendExitListDiff(sb, "AllExtracts", extDiff.AllExtracts);
            }
        }
    }

    private static void AppendBossSpawnsDiff(StringBuilder sb, BossSpawnsDiff bossDiff)
    {
        foreach (var a in bossDiff.Added)
        {
            Line(
                sb,
                $"- **BossSpawn [Added]** `{EscapeInlineCode(a.BossName)}` ({FormatBossSpawnContext(a)}): chance={NumStr(a.BossChance)}%, escort=`{EscapeInlineCode(a.BossEscortType)}` x`{EscapeInlineCode(a.BossEscortAmount)}`, supports={IntStr(a.Supports.Count)}");
        }

        foreach (var r in bossDiff.Removed)
        {
            Line(
                sb,
                $"- **BossSpawn [Removed]** `{EscapeInlineCode(r.BossName)}` ({FormatBossSpawnContext(r)}): was chance={NumStr(r.BossChance)}%, escort=`{EscapeInlineCode(r.BossEscortType)}` x`{EscapeInlineCode(r.BossEscortAmount)}`, supports={IntStr(r.Supports.Count)}");
        }

        foreach (var m in bossDiff.Modified)
        {
            Line(
                sb,
                $"- **BossSpawn [Modified]** `{EscapeInlineCode(m.After.BossName)}` ({FormatBossSpawnContext(m.After)}): {FormatBossSpawnDeltaSummary(m.Before, m.After)}");
        }
    }

    private static string FormatBossSpawnContext(BossSpawnEntry spawn)
    {
        var zone = string.IsNullOrEmpty(spawn.BossZone) ? "any" : EscapeInlineText(spawn.BossZone);
        return string.IsNullOrEmpty(spawn.TriggerId)
            ? $"zone={zone}"
            : $"zone={zone}, trigger={EscapeInlineText(spawn.TriggerId)}";
    }

    private static string FormatBossSpawnDeltaSummary(BossSpawnEntry before, BossSpawnEntry after)
    {
        var parts = new List<string>();
        if (Math.Abs(before.BossChance - after.BossChance) >= 1e-9)
        {
            parts.Add($"chance {NumStr(before.BossChance)}% -> {NumStr(after.BossChance)}%");
        }

        if (!string.Equals(before.BossDifficult, after.BossDifficult, StringComparison.Ordinal))
        {
            parts.Add($"difficulty `{EscapeInlineCode(before.BossDifficult)}` -> `{EscapeInlineCode(after.BossDifficult)}`");
        }

        if (!string.Equals(before.BossEscortType, after.BossEscortType, StringComparison.Ordinal)
            || !string.Equals(before.BossEscortAmount, after.BossEscortAmount, StringComparison.Ordinal)
            || !string.Equals(before.BossEscortDifficult, after.BossEscortDifficult, StringComparison.Ordinal))
        {
            parts.Add($"escort `{EscapeInlineCode(before.BossEscortType)}` x`{EscapeInlineCode(before.BossEscortAmount)}` -> `{EscapeInlineCode(after.BossEscortType)}` x`{EscapeInlineCode(after.BossEscortAmount)}`");
        }

        if (Math.Abs(before.Time - after.Time) >= 1e-9)
        {
            parts.Add($"time {NumStr(before.Time)} -> {NumStr(after.Time)}");
        }

        if (Math.Abs(before.Delay - after.Delay) >= 1e-9)
        {
            parts.Add($"delay {NumStr(before.Delay)} -> {NumStr(after.Delay)}");
        }

        if (before.ForceSpawn != after.ForceSpawn)
        {
            parts.Add($"forceSpawn {BoolStr(before.ForceSpawn)} -> {BoolStr(after.ForceSpawn)}");
        }

        if (before.IgnoreMaxBots != after.IgnoreMaxBots)
        {
            parts.Add($"ignoreMaxBots {BoolStr(before.IgnoreMaxBots)} -> {BoolStr(after.IgnoreMaxBots)}");
        }

        if (before.RandomTimeSpawn != after.RandomTimeSpawn)
        {
            parts.Add($"randomTimeSpawn {BoolStr(before.RandomTimeSpawn)} -> {BoolStr(after.RandomTimeSpawn)}");
        }

        if (before.DependKarma != after.DependKarma)
        {
            parts.Add($"dependKarma {BoolStr(before.DependKarma)} -> {BoolStr(after.DependKarma)}");
        }

        if (before.DependKarmaPvE != after.DependKarmaPvE)
        {
            parts.Add($"dependKarmaPvE {BoolStr(before.DependKarmaPvE)} -> {BoolStr(after.DependKarmaPvE)}");
        }

        if (!string.Equals(before.TriggerName, after.TriggerName, StringComparison.Ordinal))
        {
            parts.Add($"triggerName `{EscapeInlineCode(before.TriggerName)}` -> `{EscapeInlineCode(after.TriggerName)}`");
        }

        if (!before.SpawnModes.SequenceEqual(after.SpawnModes, StringComparer.Ordinal))
        {
            parts.Add($"modes [{string.Join(", ", before.SpawnModes)}] -> [{string.Join(", ", after.SpawnModes)}]");
        }

        if (!BossSupportsEqualForRender(before.Supports, after.Supports))
        {
            parts.Add($"supports {FormatBossSupports(before.Supports)} -> {FormatBossSupports(after.Supports)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static bool BossSupportsEqualForRender(IReadOnlyList<BossSupportEntry> left, IReadOnlyList<BossSupportEntry> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].BossEscortType, right[i].BossEscortType, StringComparison.Ordinal)
                || !string.Equals(left[i].BossEscortAmount, right[i].BossEscortAmount, StringComparison.Ordinal)
                || !left[i].BossEscortDifficult.SequenceEqual(right[i].BossEscortDifficult, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatBossSupports(IReadOnlyList<BossSupportEntry> supports) =>
        supports.Count == 0
            ? "[]"
            : $"[{string.Join("; ", supports.Select(static s => $"{EscapeInlineText(s.BossEscortType)} x{EscapeInlineText(s.BossEscortAmount)} ({string.Join("/", s.BossEscortDifficult)})"))}]";

    private static void AppendExitListDiff(StringBuilder sb, string label, LocationExitListDiff diff)
    {
        foreach (var a in diff.Added)
        {
            var sideTag = a.Exit.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            var itemTag = FormatOptionalExitItemTag(a.Exit.RequiredItemId, a.RequiredItemDisplayName, a.Exit.Count);
            Line(
                sb,
                $"- **{label} [Added]** `{EscapeInlineCode(a.Exit.Name)}`{sideTag}: chance={NumStr(a.Exit.Chance)}%, time={NumStr(a.Exit.ExfiltrationTime)}s{itemTag}");
        }

        foreach (var r in diff.Removed)
        {
            var sideTag = r.Exit.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            var itemTag = FormatOptionalExitItemTag(r.Exit.RequiredItemId, r.RequiredItemDisplayName, r.Exit.Count);
            Line(
                sb,
                $"- **{label} [Removed]** `{EscapeInlineCode(r.Exit.Name)}`{sideTag}: was chance={NumStr(r.Exit.Chance)}%, time={NumStr(r.Exit.ExfiltrationTime)}s{itemTag}");
        }

        foreach (var m in diff.Modified)
        {
            var sideTag = m.After.Side is { Length: > 0 } side ? $" [{EscapeInlineText(side)}]" : string.Empty;
            Line(
                sb,
                $"- **{label} [Modified]** `{EscapeInlineCode(m.After.Name)}`{sideTag}: {FormatExitDeltaSummary(m)}");
        }
    }

    private static string FormatOptionalExitItemTag(MongoId? itemId, string? displayName, int count)
    {
        if (itemId is not { } id)
        {
            return string.Empty;
        }

        var countSuffix = count > 0 ? $" x{IntStr(count)}" : string.Empty;
        return $", item={EscapeInlineText(displayName ?? id.Value)} (`{id.Value}`){countSuffix}";
    }

    private static string FormatExitDeltaSummary(LocationExitModification mod)
    {
        var b = mod.Before;
        var a = mod.After;
        var parts = new List<string>();

        if (Math.Abs(b.Chance - a.Chance) >= 1e-9)
        {
            parts.Add($"chance {NumStr(b.Chance)}% -> {NumStr(a.Chance)}%");
        }

        if (NullableDoublesDiffer(b.ChancePvE, a.ChancePvE))
        {
            parts.Add($"chancePvE `{FormatNullableDoubleRender(b.ChancePvE)}` -> `{FormatNullableDoubleRender(a.ChancePvE)}`");
        }

        if (Math.Abs(b.ExfiltrationTime - a.ExfiltrationTime) >= 1e-9)
        {
            parts.Add($"time {NumStr(b.ExfiltrationTime)}s -> {NumStr(a.ExfiltrationTime)}s");
        }

        if (NullableDoublesDiffer(b.ExfiltrationTimePvE, a.ExfiltrationTimePvE))
        {
            parts.Add($"timePvE `{FormatNullableDoubleRender(b.ExfiltrationTimePvE)}` -> `{FormatNullableDoubleRender(a.ExfiltrationTimePvE)}`");
        }

        if (Math.Abs(b.MinTime - a.MinTime) >= 1e-9 || Math.Abs(b.MaxTime - a.MaxTime) >= 1e-9)
        {
            parts.Add($"window {NumStr(b.MinTime)}-{NumStr(b.MaxTime)}s -> {NumStr(a.MinTime)}-{NumStr(a.MaxTime)}s");
        }

        if (NullableDoublesDiffer(b.MinTimePvE, a.MinTimePvE) || NullableDoublesDiffer(b.MaxTimePvE, a.MaxTimePvE))
        {
            parts.Add($"windowPvE `{FormatNullableDoubleRender(b.MinTimePvE)}`..`{FormatNullableDoubleRender(b.MaxTimePvE)}` -> `{FormatNullableDoubleRender(a.MinTimePvE)}`..`{FormatNullableDoubleRender(a.MaxTimePvE)}`");
        }

        if (b.RequiredItemId != a.RequiredItemId)
        {
            var bItem = b.RequiredItemId is { } bid ? $"{EscapeInlineText(mod.BeforeRequiredItemDisplayName ?? bid.Value)} (`{bid.Value}`)" : "`none`";
            var aItem = a.RequiredItemId is { } aid ? $"{EscapeInlineText(mod.AfterRequiredItemDisplayName ?? aid.Value)} (`{aid.Value}`)" : "`none`";
            parts.Add($"item {bItem} -> {aItem}");
        }
        else if (a.RequiredItemId is { } sameId && (b.Count != a.Count || b.CountPvE != a.CountPvE))
        {
            parts.Add($"item={EscapeInlineText(mod.AfterRequiredItemDisplayName ?? sameId.Value)} (`{sameId.Value}`)");
        }

        if (b.Count != a.Count)
        {
            parts.Add($"count {IntStr(b.Count)} -> {IntStr(a.Count)}");
        }

        if (b.CountPvE != a.CountPvE)
        {
            parts.Add($"countPvE `{FormatNullableIntRender(b.CountPvE)}` -> `{FormatNullableIntRender(a.CountPvE)}`");
        }

        if (!string.Equals(b.PassageRequirement, a.PassageRequirement, StringComparison.Ordinal))
        {
            parts.Add($"requirement `{EscapeInlineCode(b.PassageRequirement)}` -> `{EscapeInlineCode(a.PassageRequirement)}`");
        }

        if (!string.Equals(b.ExfiltrationType, a.ExfiltrationType, StringComparison.Ordinal))
        {
            parts.Add($"type `{EscapeInlineCode(b.ExfiltrationType)}` -> `{EscapeInlineCode(a.ExfiltrationType)}`");
        }

        if (!string.Equals(b.EntryPoints, a.EntryPoints, StringComparison.Ordinal))
        {
            parts.Add($"entryPoints `{EscapeInlineCode(b.EntryPoints)}` -> `{EscapeInlineCode(a.EntryPoints)}`");
        }

        if (!string.Equals(b.SptName, a.SptName, StringComparison.Ordinal))
        {
            parts.Add($"sptName `{FormatNullableScalar(b.SptName)}` -> `{FormatNullableScalar(a.SptName)}`");
        }

        if (!string.Equals(b.RequiredSlot, a.RequiredSlot, StringComparison.Ordinal))
        {
            parts.Add($"slot `{FormatNullableScalar(b.RequiredSlot)}` -> `{FormatNullableScalar(a.RequiredSlot)}`");
        }

        if (!string.Equals(b.RequirementTip, a.RequirementTip, StringComparison.Ordinal))
        {
            parts.Add($"tip `{EscapeInlineCode(b.RequirementTip)}` -> `{EscapeInlineCode(a.RequirementTip)}`");
        }

        if (b.PlayersCount != a.PlayersCount)
        {
            parts.Add($"players {IntStr(b.PlayersCount)} -> {IntStr(a.PlayersCount)}");
        }

        if (b.PlayersCountPvE != a.PlayersCountPvE)
        {
            parts.Add($"playersPvE `{FormatNullableIntRender(b.PlayersCountPvE)}` -> `{FormatNullableIntRender(a.PlayersCountPvE)}`");
        }

        if (b.EventAvailable != a.EventAvailable)
        {
            parts.Add($"eventAvailable {BoolStr(b.EventAvailable)} -> {BoolStr(a.EventAvailable)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static void AppendSecretExitListDiff(StringBuilder sb, SecretExitListDiff diff)
    {
        foreach (var a in diff.Added)
        {
            var itemTag = a.Exit.ItemId is { } id
                ? $", item={EscapeInlineText(a.ItemDisplayName ?? id.Value)} (`{id.Value}`)"
                : string.Empty;
            Line(
                sb,
                $"- **SecretExit [Added]** `{EscapeInlineCode(a.Exit.Name)}`: time={NumStr(a.Exit.ExfiltrationTime)}s, pmc={BoolStr(a.Exit.EligibleForPmc)}, scav={BoolStr(a.Exit.EligibleForScav)}{itemTag}");
        }

        foreach (var r in diff.Removed)
        {
            var itemTag = r.Exit.ItemId is { } id
                ? $", item={EscapeInlineText(r.ItemDisplayName ?? id.Value)} (`{id.Value}`)"
                : string.Empty;
            Line(
                sb,
                $"- **SecretExit [Removed]** `{EscapeInlineCode(r.Exit.Name)}`: was time={NumStr(r.Exit.ExfiltrationTime)}s{itemTag}");
        }

        foreach (var m in diff.Modified)
        {
            Line(
                sb,
                $"- **SecretExit [Modified]** `{EscapeInlineCode(m.After.Name)}`: {FormatSecretExitDeltaSummary(m)}");
        }
    }

    private static string FormatSecretExitDeltaSummary(SecretExitModification mod)
    {
        var b = mod.Before;
        var a = mod.After;
        var parts = new List<string>();

        if (b.ItemId != a.ItemId)
        {
            var bItem = b.ItemId is { } bid ? $"{EscapeInlineText(mod.BeforeItemDisplayName ?? bid.Value)} (`{bid.Value}`)" : "`none`";
            var aItem = a.ItemId is { } aid ? $"{EscapeInlineText(mod.AfterItemDisplayName ?? aid.Value)} (`{aid.Value}`)" : "`none`";
            parts.Add($"item {bItem} -> {aItem}");
        }
        else if (a.ItemId is { } sameId)
        {
            parts.Add($"item={EscapeInlineText(mod.AfterItemDisplayName ?? sameId.Value)} (`{sameId.Value}`)");
        }

        if (b.EligibleForPmc != a.EligibleForPmc)
        {
            parts.Add($"pmc {BoolStr(b.EligibleForPmc)} -> {BoolStr(a.EligibleForPmc)}");
        }

        if (b.EligibleForScav != a.EligibleForScav)
        {
            parts.Add($"scav {BoolStr(b.EligibleForScav)} -> {BoolStr(a.EligibleForScav)}");
        }

        if (Math.Abs(b.ExfiltrationTime - a.ExfiltrationTime) >= 1e-9)
        {
            parts.Add($"time {NumStr(b.ExfiltrationTime)}s -> {NumStr(a.ExfiltrationTime)}s");
        }

        if (NullableDoublesDiffer(b.ExfiltrationTimePvE, a.ExfiltrationTimePvE))
        {
            parts.Add($"timePvE `{FormatNullableDoubleRender(b.ExfiltrationTimePvE)}` -> `{FormatNullableDoubleRender(a.ExfiltrationTimePvE)}`");
        }

        if (b.EventAvailable != a.EventAvailable)
        {
            parts.Add($"eventAvailable {BoolStr(b.EventAvailable)} -> {BoolStr(a.EventAvailable)}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "modified";
    }

    private static bool NullableDoublesDiffer(double? left, double? right)
    {
        if (left is null && right is null)
        {
            return false;
        }

        if (left is not { } lv || right is not { } rv)
        {
            return true;
        }

        return Math.Abs(lv - rv) >= 1e-9;
    }

    private static string FormatNullableDoubleRender(double? value) =>
        value is { } v ? NumStr(v) : "null";

    private static string FormatNullableIntRender(int? value) =>
        value is { } v ? IntStr(v) : "null";

    private static void RenderQuestsSection(StringBuilder sb, QuestsDiffSection quests)
    {
        Line(sb, "## Quests");

        if (quests.Added.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Quests");
            Line(sb);
            foreach (var q in quests.Added)
            {
                Line(sb, FormatQuestSummaryBullet(q));
            }
        }

        if (quests.Removed.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Quests");
            Line(sb);
            foreach (var q in quests.Removed)
            {
                Line(sb, FormatQuestSummaryBullet(q));
            }
        }

        foreach (var mod in quests.Modified)
        {
            Line(sb);
            Line(sb, $"### {EscapeInlineText(mod.DisplayName)} (`{mod.Id.Value}`) - {EscapeInlineText(mod.TraderDisplayName)}");
            Line(sb);

            foreach (var sc in mod.ScalarChanges)
            {
                Line(sb, $"- `{EscapeInlineCode(sc.Field)}`: `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
            }

            AppendQuestConditionStage(sb, "AvailableForStart", mod.AvailableForStart);
            AppendQuestConditionStage(sb, "AvailableForFinish", mod.AvailableForFinish);
            AppendQuestConditionStage(sb, "FailConditions", mod.FailConditions);
            AppendQuestConditionStage(sb, "AutoStart", mod.AutoStart);

            AppendQuestRewardStage(sb, "StartedRewards", mod.StartedRewards);
            AppendQuestRewardStage(sb, "SuccessRewards", mod.SuccessRewards);
            AppendQuestRewardStage(sb, "FailRewards", mod.FailRewards);
        }
    }

    private static string FormatQuestSummaryBullet(QuestSummaryEntry q)
    {
        var storyTag = q.IsStoryQuest ? ", story" : string.Empty;
        var chapterTag = q.StoryChapterId is { } cid
            ? $", chapter: {EscapeInlineText(q.StoryChapterDisplayName ?? cid.Value)} (`{cid.Value}`)"
            : string.Empty;
        return $"- **{EscapeInlineText(q.DisplayName)}** (`{q.Id.Value}`) - {EscapeInlineText(q.TraderDisplayName)}, {EscapeInlineText(q.LocationDisplayName)} [{q.Type}{storyTag}{chapterTag}]";
    }

    private static void RenderTradersSection(StringBuilder sb, TradersDiffSection traders)
    {
        Line(sb, "## Traders");

        if (traders.Added.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Traders");
            Line(sb);
            foreach (var t in traders.Added)
            {
                Line(sb, $"- **{EscapeInlineText(t.DisplayName)}** (`{t.Id.Value}`, currency: {EscapeInlineText(t.Currency)})");
            }
        }

        if (traders.Removed.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Traders");
            Line(sb);
            foreach (var t in traders.Removed)
            {
                Line(sb, $"- **{EscapeInlineText(t.DisplayName)}** (`{t.Id.Value}`, currency: {EscapeInlineText(t.Currency)})");
            }
        }

        foreach (var mod in traders.Modified)
        {
            Line(sb);
            Line(sb, $"### {EscapeInlineText(mod.DisplayName)} (`{mod.Id.Value}`)");
            Line(sb);

            if (mod.Base is { HasChanges: true } baseDiff)
            {
                foreach (var sc in baseDiff.ScalarChanges
                    .Concat(baseDiff.LoyaltyChanges)
                    .Concat(baseDiff.InsuranceChanges)
                    .Concat(baseDiff.RepairChanges))
                {
                    Line(sb, $"- **Base `{EscapeInlineCode(sc.Field)}`:** `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                AppendMongoIdSetDiffBullet(sb, "ItemsBuy.Category", baseDiff.ItemsBuyCategory);
                AppendMongoIdSetDiffBullet(sb, "ItemsBuy.IdList", baseDiff.ItemsBuyIdList);
                AppendMongoIdSetDiffBullet(sb, "ItemsBuyProhibited.Category", baseDiff.ItemsBuyProhibitedCategory);
                AppendMongoIdSetDiffBullet(sb, "ItemsBuyProhibited.IdList", baseDiff.ItemsBuyProhibitedIdList);
                AppendMongoIdSetDiffBullet(sb, "Insurance.ExcludedCategory", baseDiff.InsuranceExcludedCategory);
                AppendMongoIdSetDiffBullet(sb, "Repair.ExcludedCategory", baseDiff.RepairExcludedCategory);
                AppendMongoIdSetDiffBullet(sb, "Repair.ExcludedIdList", baseDiff.RepairExcludedIdList);
            }

            if (mod.Offers is { HasChanges: true } offers)
            {
                foreach (var a in offers.Added)
                {
                    Line(sb, $"- **Offer [Added]** {EscapeInlineText(a.DisplayName)} (`{a.Offer.RootTpl.Value}`, LL{IntStr(a.Offer.LoyaltyLevel)}): count {IntStr(a.BeforeCount)} -> {IntStr(a.AfterCount)}");
                }

                foreach (var r in offers.Removed)
                {
                    Line(sb, $"- **Offer [Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Offer.RootTpl.Value}`, LL{IntStr(r.Offer.LoyaltyLevel)}): count {IntStr(r.BeforeCount)} -> {IntStr(r.AfterCount)}");
                }

                foreach (var m in offers.Modified)
                {
                    Line(sb, $"- **Offer [Modified]** {EscapeInlineText(m.DisplayName)} (`{m.RootTpl.Value}`): LL{IntStr(m.Before.LoyaltyLevel)} -> LL{IntStr(m.After.LoyaltyLevel)}");
                }
            }

            if (mod.Suits is { HasChanges: true } suits)
            {
                foreach (var a in suits.Added)
                {
                    Line(sb, $"- **Suit [Added]** {EscapeInlineText(a.DisplayName)} (`{a.Suit.SuiteId.Value}`)");
                }

                foreach (var r in suits.Removed)
                {
                    Line(sb, $"- **Suit [Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Suit.SuiteId.Value}`)");
                }

                foreach (var m in suits.Modified)
                {
                    Line(sb, $"- **Suit [Modified]** {EscapeInlineText(m.DisplayName)} (`{m.SuiteId.Value}`)");
                }
            }

            if (mod.Services is { HasChanges: true } services)
            {
                foreach (var a in services.Added)
                {
                    Line(sb, $"- **Service [Added]** `{EscapeInlineCode(a.ServiceType)}`");
                }

                foreach (var r in services.Removed)
                {
                    Line(sb, $"- **Service [Removed]** `{EscapeInlineCode(r.ServiceType)}`");
                }

                foreach (var m in services.Modified)
                {
                    Line(sb, $"- **Service [Modified]** `{EscapeInlineCode(m.ServiceType)}`");
                }
            }
        }
    }

    private static void RenderHideoutSection(StringBuilder sb, HideoutDiffSection hideout)
    {
        Line(sb, "## Hideout");

        if (hideout.SettingsChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Settings");
            Line(sb);
            foreach (var c in hideout.SettingsChanges)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c)}");
            }
        }

        if (hideout.AddedAreas.Count > 0 || hideout.RemovedAreas.Count > 0 || hideout.ModifiedAreas.Count > 0)
        {
            Line(sb);
            Line(sb, "### Areas");
            Line(sb);

            foreach (var a in hideout.AddedAreas)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.DisplayName)} (`{a.Id.Value}`, type={IntStr(a.AreaType)}, stages={IntStr(a.StageCount)}, enabled={BoolStr(a.Enabled)})");
            }

            foreach (var r in hideout.RemovedAreas)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Id.Value}`, type={IntStr(r.AreaType)})");
            }

            foreach (var m in hideout.ModifiedAreas)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`, type={IntStr(m.AreaType)})");
                foreach (var sc in m.ScalarChanges)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    Line(sb, $"  - Area requirements: +{IntStr(m.AddedRequirementsCount)} / -{IntStr(m.RemovedRequirementsCount)}");
                }

                if (m.AddedStages.Count > 0)
                {
                    Line(sb, $"  - Added stages: {string.Join(", ", m.AddedStages.Select(static s => $"`{EscapeInlineCode(s)}`"))}");
                }

                if (m.RemovedStages.Count > 0)
                {
                    Line(sb, $"  - Removed stages: {string.Join(", ", m.RemovedStages.Select(static s => $"`{EscapeInlineCode(s)}`"))}");
                }

                foreach (var st in m.ModifiedStages)
                {
                    var deltas = new List<string>();
                    foreach (var sc in st.ScalarChanges)
                    {
                        deltas.Add($"`{EscapeInlineCode(sc.Field)}` `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                    }

                    if (st.AddedRequirementsCount > 0 || st.RemovedRequirementsCount > 0)
                    {
                        deltas.Add($"requirements +{IntStr(st.AddedRequirementsCount)}/-{IntStr(st.RemovedRequirementsCount)}");
                    }

                    if (st.AddedBonusesCount > 0 || st.RemovedBonusesCount > 0)
                    {
                        deltas.Add($"bonuses +{IntStr(st.AddedBonusesCount)}/-{IntStr(st.RemovedBonusesCount)}");
                    }

                    if (st.AddedImprovementsCount > 0 || st.RemovedImprovementsCount > 0)
                    {
                        deltas.Add($"improvements +{IntStr(st.AddedImprovementsCount)}/-{IntStr(st.RemovedImprovementsCount)}");
                    }

                    Line(sb, $"  - Stage `{EscapeInlineCode(st.StageKey)}`: {string.Join(", ", deltas)}");
                }
            }
        }

        if (hideout.AddedRecipes.Count > 0 || hideout.RemovedRecipes.Count > 0 || hideout.ModifiedRecipes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Production Recipes");
            Line(sb);

            foreach (var a in hideout.AddedRecipes)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.EndProductDisplayName)} (`{a.EndProduct.Value}`) x{IntStr(a.Count)} in {EscapeInlineText(a.AreaDisplayName)} - recipe `{a.Id.Value}` ({NumStr(a.ProductionTime)}s)");
            }

            foreach (var r in hideout.RemovedRecipes)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.EndProductDisplayName)} (`{r.EndProduct.Value}`) x{IntStr(r.Count)} in {EscapeInlineText(r.AreaDisplayName)} - recipe `{r.Id.Value}`");
            }

            foreach (var m in hideout.ModifiedRecipes)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    parts.Add($"requirements +{IntStr(m.AddedRequirementsCount)}/-{IntStr(m.RemovedRequirementsCount)}");
                }

                Line(sb, $"- **[Modified]** {EscapeInlineText(m.EndProductDisplayName)} (`{m.EndProduct.Value}`) in {EscapeInlineText(m.AreaDisplayName)} (`{m.Id.Value}`): {string.Join(", ", parts)}");
            }
        }

        if (hideout.AddedScavRecipes.Count > 0 || hideout.RemovedScavRecipes.Count > 0 || hideout.ModifiedScavRecipes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Scav Case Recipes");
            Line(sb);

            foreach (var a in hideout.AddedScavRecipes)
            {
                Line(sb, $"- **[Added]** Scav Recipe `{a.Id.Value}` ({NumStr(a.ProductionTime)}s)");
            }

            foreach (var r in hideout.RemovedScavRecipes)
            {
                Line(sb, $"- **[Removed]** Scav Recipe `{r.Id.Value}`");
            }

            foreach (var m in hideout.ModifiedScavRecipes)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                if (m.AddedRequirementsCount > 0 || m.RemovedRequirementsCount > 0)
                {
                    parts.Add($"requirements +{IntStr(m.AddedRequirementsCount)}/-{IntStr(m.RemovedRequirementsCount)}");
                }

                Line(sb, $"- **[Modified]** Scav Recipe `{m.Id.Value}`: {string.Join(", ", parts)}");
            }
        }

        if (hideout.AddedCustomisations.Count > 0 || hideout.RemovedCustomisations.Count > 0 || hideout.ModifiedCustomisations.Count > 0)
        {
            Line(sb);
            Line(sb, "### Customisations");
            Line(sb);

            foreach (var a in hideout.AddedCustomisations)
            {
                var label = a.ItemDisplayName is { Length: > 0 } iname ? $"{EscapeInlineText(iname)} (`{a.SystemName}`)" : $"`{EscapeInlineCode(a.SystemName)}`";
                Line(sb, $"- **[Added {EscapeInlineText(a.Kind)}]** {label} - `{a.Id.Value}` [{EscapeInlineText(a.Type)}]");
            }

            foreach (var r in hideout.RemovedCustomisations)
            {
                var label = r.ItemDisplayName is { Length: > 0 } iname ? $"{EscapeInlineText(iname)} (`{r.SystemName}`)" : $"`{EscapeInlineCode(r.SystemName)}`";
                Line(sb, $"- **[Removed {EscapeInlineText(r.Kind)}]** {label} - `{r.Id.Value}` [{EscapeInlineText(r.Type)}]");
            }

            foreach (var m in hideout.ModifiedCustomisations)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                if (m.AddedConditionsCount > 0 || m.RemovedConditionsCount > 0)
                {
                    parts.Add($"conditions +{IntStr(m.AddedConditionsCount)}/-{IntStr(m.RemovedConditionsCount)}");
                }

                Line(sb, $"- **[Modified {EscapeInlineText(m.Kind)}]** `{EscapeInlineCode(m.SystemName)}` (`{m.Id.Value}`): {string.Join(", ", parts)}");
            }
        }
    }

    private static void RenderGlobalsSection(StringBuilder sb, GlobalsDiffSection globals)
    {
        Line(sb, "## Globals");

        if (globals.ConfigChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Config");
            Line(sb);
            foreach (var c in globals.ConfigChanges)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c)}");
            }
        }

        if (globals.AddedMastering.Count > 0 || globals.RemovedMastering.Count > 0 || globals.ModifiedMastering.Count > 0)
        {
            Line(sb);
            Line(sb, "### Weapon Mastering");
            Line(sb);

            foreach (var a in globals.AddedMastering)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a.Name)}`: L2={IntStr(a.Level2)}, L3={IntStr(a.Level3)}, templates={IntStr(a.Templates.Count)}");
            }

            foreach (var r in globals.RemovedMastering)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r.Name)}`");
            }

            foreach (var m in globals.ModifiedMastering)
            {
                var parts = new List<string>();
                foreach (var sc in m.ScalarChanges)
                {
                    parts.Add($"`{EscapeInlineCode(sc.Field)}` `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                if (m.Templates.HasChanges)
                {
                    parts.Add($"templates +{IntStr(m.Templates.Added.Count)}/-{IntStr(m.Templates.Removed.Count)}");
                }

                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Name)}`: {string.Join(", ", parts)}");
            }
        }

        if (globals.AddedItemPresets.Count > 0 || globals.RemovedItemPresets.Count > 0 || globals.ModifiedItemPresets.Count > 0)
        {
            Line(sb);
            Line(sb, "### Item Presets");
            Line(sb);

            foreach (var a in globals.AddedItemPresets)
            {
                Line(sb, $"- **[Added]** {EscapeInlineText(a.DisplayName)} (`{a.Id.Value}`)");
            }

            foreach (var r in globals.RemovedItemPresets)
            {
                Line(sb, $"- **[Removed]** {EscapeInlineText(r.DisplayName)} (`{r.Id.Value}`)");
            }

            foreach (var m in globals.ModifiedItemPresets)
            {
                Line(sb, $"- **[Modified]** {EscapeInlineText(m.DisplayName)} (`{m.Id.Value}`)");
                foreach (var sc in m.ScalarChanges)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                foreach (var tc in m.ItemTreeChanges)
                {
                    Line(sb, $"  - {FormatJsonValueChange("_items" + tc.Path, tc)}");
                }
            }
        }

        if (globals.AddedBotPresets.Count > 0 || globals.RemovedBotPresets.Count > 0 || globals.ModifiedBotPresets.Count > 0)
        {
            Line(sb);
            Line(sb, "### Bot Presets");
            Line(sb);

            foreach (var a in globals.AddedBotPresets)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a)}`");
            }

            foreach (var r in globals.RemovedBotPresets)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r)}`");
            }

            foreach (var m in globals.ModifiedBotPresets)
            {
                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Key)}` ({IntStr(m.Changes.Count)} change(s))");
                foreach (var c in m.Changes)
                {
                    Line(sb, $"  - {FormatJsonValueChange(c.Path, c)}");
                }
            }
        }

        if (globals.AddedWeaponScatterings.Count > 0 || globals.RemovedWeaponScatterings.Count > 0 || globals.ModifiedWeaponScatterings.Count > 0)
        {
            Line(sb);
            Line(sb, "### Weapon Scatterings");
            Line(sb);

            foreach (var a in globals.AddedWeaponScatterings)
            {
                Line(sb, $"- **[Added]** `{EscapeInlineCode(a.Name)}`: 1m={NumStr(a.PriorityScatter1Meter)}, 10m={NumStr(a.PriorityScatter10Meter)}, 100m={NumStr(a.PriorityScatter100Meter)}");
            }

            foreach (var r in globals.RemovedWeaponScatterings)
            {
                Line(sb, $"- **[Removed]** `{EscapeInlineCode(r.Name)}`");
            }

            foreach (var m in globals.ModifiedWeaponScatterings)
            {
                var parts = m.ScalarChanges.Select(static sc =>
                    $"`{EscapeInlineCode(sc.Field)}` `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                Line(sb, $"- **[Modified]** `{EscapeInlineCode(m.Name)}`: {string.Join(", ", parts)}");
            }
        }

        if (globals.LocationInfectionChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### Location Infection");
            Line(sb);
            foreach (var sc in globals.LocationInfectionChanges)
            {
                Line(sb, $"- `{EscapeInlineCode(sc.Field)}`: `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
            }
        }
    }

    private static void RenderBotsSection(StringBuilder sb, BotsDiffSection bots)
    {
        Line(sb, "## Bots");

        if (bots.CoreChanges.Count > 0)
        {
            Line(sb);
            Line(sb, "### `core.json`");
            Line(sb);
            foreach (var c in bots.CoreChanges)
            {
                Line(sb, $"- {FormatJsonValueChange(c.Path, c)}");
            }
        }

        if (bots.AddedTypes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Added Bot Types");
            Line(sb);
            foreach (var a in bots.AddedTypes)
            {
                Line(sb, $"- `{EscapeInlineCode(a.BotType)}` (equipmentSlots={IntStr(a.EquipmentSlotCount)}, ammoCalibers={IntStr(a.AmmoCaliberCount)}, moddedParents={IntStr(a.ModdedParentCount)})");
            }
        }

        if (bots.RemovedTypes.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Bot Types");
            Line(sb);
            foreach (var r in bots.RemovedTypes)
            {
                Line(sb, $"- `{EscapeInlineCode(r.BotType)}`");
            }
        }

        foreach (var mod in bots.ModifiedTypes)
        {
            Line(sb);
            Line(sb, $"### `{EscapeInlineCode(mod.BotType)}`");
            Line(sb);

            foreach (var hc in mod.HealthChanges)
            {
                Line(sb, $"- **Health `{EscapeInlineCode(hc.Field)}`:** `{FormatNullableScalar(hc.Before)}` -> `{FormatNullableScalar(hc.After)}`");
            }

            foreach (var ec in mod.ExperienceChanges)
            {
                Line(sb, $"- **Experience** {FormatJsonValueChange(ec.Path, ec)}");
            }

            foreach (var cc in mod.ChanceChanges)
            {
                Line(sb, $"- **Chances `{EscapeInlineCode(cc.Field)}`:** `{FormatNullableScalar(cc.Before)}` -> `{FormatNullableScalar(cc.After)}`");
            }

            foreach (var pc in mod.PoolChanges)
            {
                var weightDesc = (pc.BeforeWeight, pc.AfterWeight) switch
                {
                    (null, { } aw) => $"added (weight={NumStr(aw)})",
                    ({ } bw, null) => $"removed (was weight={NumStr(bw)})",
                    ({ } bw, { } aw) => $"weight {NumStr(bw)} -> {NumStr(aw)}",
                    _ => "changed",
                };
                Line(sb, $"- **{EscapeInlineText(pc.PoolKind)} `{EscapeInlineCode(pc.GroupKey)}`:** {EscapeInlineText(pc.DisplayName)} (`{pc.ItemId.Value}`) {weightDesc}");
            }

            foreach (var mc in mod.ModChanges)
            {
                Line(sb, $"- **Mods** {EscapeInlineText(mc.ParentDisplayName)} (`{mc.ParentItemId.Value}`) `{EscapeInlineCode(mc.SlotName)}`: +{IntStr(mc.ModItems.Added.Count)} / -{IntStr(mc.ModItems.Removed.Count)}");
            }

            foreach (var gc in mod.GenerationWeightChanges)
            {
                Line(sb, $"- **Generation `{EscapeInlineCode(gc.Field)}`:** `{FormatNullableScalar(gc.Before)}` -> `{FormatNullableScalar(gc.After)}`");
            }

            foreach (var sc in mod.SkillChanges)
            {
                Line(sb, $"- **Skills `{EscapeInlineCode(sc.Field)}`:** `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
            }
        }
    }

    private static void AppendQuestConditionStage(StringBuilder sb, string stageName, QuestConditionStageDiff stage)
    {
        if (!stage.HasChanges)
        {
            return;
        }

        Line(
            sb,
            $"- **{stageName}:** +{IntStr(stage.Added.Count)} added, -{IntStr(stage.Removed.Count)} removed, ~{IntStr(stage.Modified.Count)} modified");
    }

    private static void AppendQuestRewardStage(StringBuilder sb, string stageName, QuestRewardStageDiff stage)
    {
        if (!stage.HasChanges)
        {
            return;
        }

        Line(
            sb,
            $"- **{stageName}:** +{IntStr(stage.AddedOrIncreased.Count)} added/increased, -{IntStr(stage.RemovedOrDecreased.Count)} removed/decreased, ~{IntStr(stage.Modified.Count)} modified");
    }

    private static void AppendMongoIdSetDiffBullet(StringBuilder sb, string label, MongoIdSetDiff diff)
    {
        if (!diff.HasChanges)
        {
            return;
        }

        var parts = new List<string>(2);
        if (diff.Added.Count > 0)
        {
            parts.Add($"+[{string.Join(", ", diff.Added.Select(static x => x.Value))}]");
        }

        if (diff.Removed.Count > 0)
        {
            parts.Add($"-[{string.Join(", ", diff.Removed.Select(static x => x.Value))}]");
        }

        Line(sb, $"- **{label}:** {string.Join(" ", parts)}");
    }

    private static string FormatJsonValueChange(string fullPath, JsonValueChange change)
    {
        var codePath = $"`{EscapeInlineCode(fullPath)}`";
        return change.Kind switch
        {
            JsonChangeKind.Added =>
                $"{codePath} (**Added**): `{FormatJsonPreview(change.AfterValue)}`",
            JsonChangeKind.Removed =>
                $"{codePath} (**Removed**): was `{FormatJsonPreview(change.BeforeValue)}`",
            JsonChangeKind.Modified =>
                $"{codePath} (**Modified**): `{FormatJsonPreview(change.BeforeValue)}` -> `{FormatJsonPreview(change.AfterValue)}`",
            JsonChangeKind.SetChanged =>
                $"{codePath} (**SetChanged**): +{IntStr(change.SetAdded?.Count ?? 0)} / -{IntStr(change.SetRemoved?.Count ?? 0)}",
            JsonChangeKind.MultisetChanged =>
                $"{codePath} (**MultisetChanged**): {FormatMultisetDeltas(change.MultisetDeltas)}",
            _ => $"{codePath} (**{change.Kind}**)",
        };
    }

    private static string FormatMultisetDeltas(IReadOnlyList<MultisetCountDelta>? deltas)
    {
        if (deltas is null || deltas.Count == 0)
        {
            return "0 deltas";
        }

        return string.Join(
            ", ",
            deltas.Take(5).Select(static d => $"`{EscapeInlineCode(Truncate(d.Element, 60))}` ({IntStr(d.BeforeCount)} -> {IntStr(d.AfterCount)})"));
    }

    private static string FormatJsonPreview(JsonElement? element)
    {
        if (element is not { } el)
        {
            return "null";
        }

        var text = LoaderJsonHelpers.CanonicalJsonText(el);
        return EscapeInlineCode(Truncate(text, 120));
    }

    private static string FormatPriceDelta(PriceDelta pd)
    {
        var sign = pd.AbsoluteDelta >= 0 ? "+" : string.Empty;
        var pctPart = pd.PercentDelta is { } pct
            ? $", {(pct >= 0 ? "+" : string.Empty)}{NumStr(pct)}%"
            : string.Empty;
        return $"{NumStr(pd.Before)} -> {NumStr(pd.After)} RUB ({sign}{NumStr(pd.AbsoluteDelta)} RUB{pctPart})";
    }

    private static string FormatProvenanceList(IReadOnlyList<SourceProvenance> provenance)
    {
        if (provenance.Count == 0)
        {
            return "unknown";
        }

        var formatted = provenance
            .Take(3)
            .Select(static p => p.Line is { } ln ? $"{p.Source}:{IntStr(ln)}" : p.Source)
            .ToArray();

        return provenance.Count > 3
            ? $"{string.Join(", ", formatted)} (+{IntStr(provenance.Count - 3)} more)"
            : string.Join(", ", formatted);
    }

    private static string FormatAddRemoveModStatus(int added, int removed, int modified, string? noun = null)
    {
        if (added == 0 && removed == 0 && modified == 0)
        {
            return "No changes";
        }

        var unit = noun is { Length: > 0 } ? $" {noun}(s)" : string.Empty;
        var parts = new List<string>(3);
        if (added > 0)
        {
            parts.Add($"{IntStr(added)} added");
        }

        if (removed > 0)
        {
            parts.Add($"{IntStr(removed)} removed");
        }

        if (modified > 0)
        {
            parts.Add($"{IntStr(modified)} modified");
        }

        return string.Join(", ", parts) + unit;
    }

    private static string FormatPartsStatus(params (string Label, int Count)[] parts)
    {
        var active = parts
            .Where(static p => p.Count > 0)
            .Select(static p => $"{IntStr(p.Count)} {p.Label} changed")
            .ToArray();

        return active.Length == 0 ? "No changes" : string.Join(", ", active);
    }

    private static string FormatNullableScalar(string? value) =>
        value is null ? "null" : EscapeInlineCode(value);

    private static string EscapeTableCell(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal);

    private static string EscapeInlineText(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private static string EscapeInlineCode(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("`", "'", StringComparison.Ordinal);

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : string.Concat(text.AsSpan(0, maxLength - 3), "...");

    private static string IntStr(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NumStr(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string PctFromRatio(double share) =>
        $"{(share * 100.0).ToString("0.####", CultureInfo.InvariantCulture)}%";

    private static string BoolStr(bool value) => value ? "true" : "false";

    private static void Line(StringBuilder sb, string text = "")
    {
        sb.Append(text);
        sb.Append('\n');
    }
}
