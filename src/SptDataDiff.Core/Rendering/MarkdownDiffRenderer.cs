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
    public static string Render(DiffReport report)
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
            RenderItemsSection(sb, items);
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
            RenderLocationsSection(sb, locations);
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
            Line(sb, $"| Hideout | {(hideout.HasChanges ? "Changes detected" : "No changes")} |");
        }

        if (report.Globals is { } globals)
        {
            Line(sb, $"| Globals | {(globals.HasChanges ? "Changes detected" : "No changes")} |");
        }

        if (report.Bots is { } bots)
        {
            Line(sb, $"| Bots | {(bots.HasChanges ? "Changes detected" : "No changes")} |");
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

    private static void RenderItemsSection(StringBuilder sb, ItemsDiffSection items)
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

        if (items.Modified.Count > 0)
        {
            Line(sb);
            Line(sb, "### Modified Items");
            Line(sb);
            foreach (var mod in items.Modified)
            {
                Line(sb, $"- **{EscapeInlineText(mod.DisplayName)}** ({EscapeInlineText(mod.ShortName)}) - `{mod.Id.Value}` [{mod.Type}]");
                foreach (var sc in mod.SpineChanges)
                {
                    Line(sb, $"  - `{EscapeInlineCode(sc.Field)}`: `{FormatNullableScalar(sc.Before)}` -> `{FormatNullableScalar(sc.After)}`");
                }

                foreach (var pc in mod.PropsChanges)
                {
                    Line(sb, $"  - {FormatJsonValueChange("_props." + pc.Path, pc)}");
                }
            }
        }
    }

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

    private static void RenderLocationsSection(StringBuilder sb, LocationsDiffSection locations)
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
                foreach (var sp in ll.AddedSpawnpoints)
                {
                    Line(sb, $"- **LooseLoot [Added]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points={IntStr(sp.Summary.SpawnpointCount)}, expectedSpawns={NumStr(sp.Summary.ExpectedSpawns)}, expectedUnits={NumStr(sp.Summary.ExpectedUnits)}");
                }

                foreach (var sp in ll.RemovedSpawnpoints)
                {
                    Line(sb, $"- **LooseLoot [Removed]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): was points={IntStr(sp.Summary.SpawnpointCount)}, expectedSpawns={NumStr(sp.Summary.ExpectedSpawns)}");
                }

                foreach (var sp in ll.ModifiedSpawnpoints)
                {
                    Line(
                        sb,
                        $"- **LooseLoot [Modified]** {EscapeInlineText(sp.DisplayName)} (`{sp.ItemId.Value}`): points {IntStr(sp.Before.SpawnpointCount)} -> {IntStr(sp.After.SpawnpointCount)}, expectedSpawns {NumStr(sp.Before.ExpectedSpawns)} -> {NumStr(sp.After.ExpectedSpawns)}, expectedUnits {NumStr(sp.Before.ExpectedUnits)} -> {NumStr(sp.After.ExpectedUnits)}");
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
        }
    }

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
                Line(sb, $"- **{EscapeInlineText(q.DisplayName)}** (`{q.Id.Value}`) - {EscapeInlineText(q.TraderDisplayName)}, {EscapeInlineText(q.LocationDisplayName)} [{q.Type}]");
            }
        }

        if (quests.Removed.Count > 0)
        {
            Line(sb);
            Line(sb, "### Removed Quests");
            Line(sb);
            foreach (var q in quests.Removed)
            {
                Line(sb, $"- **{EscapeInlineText(q.DisplayName)}** (`{q.Id.Value}`) - {EscapeInlineText(q.TraderDisplayName)}, {EscapeInlineText(q.LocationDisplayName)} [{q.Type}]");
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

            AppendQuestRewardStage(sb, "StartedRewards", mod.StartedRewards);
            AppendQuestRewardStage(sb, "SuccessRewards", mod.SuccessRewards);
            AppendQuestRewardStage(sb, "FailRewards", mod.FailRewards);
        }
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
