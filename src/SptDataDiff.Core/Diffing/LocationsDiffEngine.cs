using System.Globalization;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class LocationsDiffEngine
{
    public static LocationsDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        DiffOptions options)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(options);

        var mapKeys = new SortedSet<string>(before.Locations.Keys, StringComparer.Ordinal);
        foreach (var mk in after.Locations.Keys)
        {
            mapKeys.Add(mk);
        }

        var addedMaps = new List<LocationSummaryEntry>();
        var removedMaps = new List<LocationSummaryEntry>();
        var modifiedMaps = new List<LocationModification>();

        foreach (var mapKey in mapKeys)
        {
            var inB = before.Locations.TryGetValue(mapKey, out var bLoc);
            var inA = after.Locations.TryGetValue(mapKey, out var aLoc);

            if (!inB && inA)
            {
                if (!filter.IsActive || LocationReferencesFilter(aLoc!, filter))
                {
                    addedMaps.Add(new LocationSummaryEntry(mapKey, names.GetLocationName(mapKey), aLoc!.Base.Enabled));
                }

                continue;
            }

            if (inB && !inA)
            {
                if (!filter.IsActive || LocationReferencesFilter(bLoc!, filter))
                {
                    removedMaps.Add(new LocationSummaryEntry(mapKey, names.GetLocationName(mapKey), bLoc!.Base.Enabled));
                }

                continue;
            }

            var mod = DiffSingleLocation(bLoc!, aLoc!, filter, names, options);
            if (mod.HasChanges)
            {
                modifiedMaps.Add(mod);
            }
        }

        return new LocationsDiffSection(addedMaps, removedMaps, modifiedMaps);
    }

    private static LocationModification DiffSingleLocation(
        LocationData before,
        LocationData after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        DiffOptions options)
    {
        var baseDiff = DiffBase(before.Base, after.Base, filter);
        var staticLootDiff = DiffStaticLoot(before.StaticLoot, after.StaticLoot, filter, names, options.MinLootPct);
        var staticAmmoDiff = DiffStaticAmmo(before.StaticAmmo, after.StaticAmmo, filter, names, options.MinLootPct);
        var looseLootDiff = DiffLooseLoot(before.LooseLoot, after.LooseLoot, filter, names, options.MinLootPct);
        var staticContainersDiff = DiffStaticContainers(before.StaticContainers, after.StaticContainers, filter, names, options.MinLootPct);

        return new LocationModification(
            MapKey: after.MapKey,
            DisplayName: names.GetLocationName(after.MapKey),
            Base: baseDiff.HasChanges ? baseDiff : null,
            StaticLoot: staticLootDiff.HasChanges ? staticLootDiff : null,
            StaticAmmo: staticAmmoDiff.HasChanges ? staticAmmoDiff : null,
            LooseLoot: looseLootDiff.HasChanges ? looseLootDiff : null,
            StaticContainers: staticContainersDiff.HasChanges ? staticContainersDiff : null);
    }

    private static LocationBaseDiff DiffBase(
        LocationBase before,
        LocationBase after,
        TemplateSubtreeFilter filter)
    {
        var scalars = new List<ScalarFieldChange>();

        if (!filter.IsActive)
        {
            if (before.Enabled != after.Enabled)
            {
                scalars.Add(new ScalarFieldChange("Enabled", FormatBool(before.Enabled), FormatBool(after.Enabled)));
            }

            if (!NumericDiffMath.NullableFloatsEqual(before.GlobalLootChanceModifier, after.GlobalLootChanceModifier))
            {
                scalars.Add(new ScalarFieldChange(
                    "GlobalLootChanceModifier",
                    FormatNullableDouble(before.GlobalLootChanceModifier),
                    FormatNullableDouble(after.GlobalLootChanceModifier)));
            }

            if (!NumericDiffMath.NullableFloatsEqual(before.GlobalLootChanceModifierPvE, after.GlobalLootChanceModifierPvE))
            {
                scalars.Add(new ScalarFieldChange(
                    "GlobalLootChanceModifierPvE",
                    FormatNullableDouble(before.GlobalLootChanceModifierPvE),
                    FormatNullableDouble(after.GlobalLootChanceModifierPvE)));
            }
        }

        var accessKeys = DiffMongoIdSets(before.AccessKeys, after.AccessKeys, filter);
        var accessKeysPvE = DiffMongoIdSets(before.AccessKeysPvE, after.AccessKeysPvE, filter);

        return new LocationBaseDiff(scalars, accessKeys, accessKeysPvE);
    }

    internal static MongoIdSetDiff DiffMongoIdSets(
        IReadOnlyList<MongoId> beforeList,
        IReadOnlyList<MongoId> afterList,
        TemplateSubtreeFilter filter)
    {
        var bSet = new SortedSet<MongoId>();
        foreach (var id in beforeList)
        {
            if (filter.Contains(id))
            {
                bSet.Add(id);
            }
        }

        var aSet = new SortedSet<MongoId>();
        foreach (var id in afterList)
        {
            if (filter.Contains(id))
            {
                aSet.Add(id);
            }
        }

        var added = new List<MongoId>();
        foreach (var id in aSet)
        {
            if (!bSet.Contains(id))
            {
                added.Add(id);
            }
        }

        var removed = new List<MongoId>();
        foreach (var id in bSet)
        {
            if (!aSet.Contains(id))
            {
                removed.Add(id);
            }
        }

        return new MongoIdSetDiff(added, removed);
    }

    private static StaticLootDiff DiffStaticLoot(
        IReadOnlyDictionary<MongoId, StaticContainerPool> beforePools,
        IReadOnlyDictionary<MongoId, StaticContainerPool> afterPools,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        double minLootPct)
    {
        var containerIds = new SortedSet<MongoId>(beforePools.Keys);
        foreach (var cid in afterPools.Keys)
        {
            containerIds.Add(cid);
        }

        var addedContainers = new List<StaticContainerPoolEntry>();
        var removedContainers = new List<StaticContainerPoolEntry>();
        var modifiedContainers = new List<StaticContainerPoolModification>();

        foreach (var cid in containerIds)
        {
            var containerMatchesDirectly = filter.Contains(cid);
            var inB = beforePools.TryGetValue(cid, out var bPool);
            var inA = afterPools.TryGetValue(cid, out var aPool);

            if (!inB && inA)
            {
                var items = ProjectPoolItems(aPool!, containerMatchesDirectly ? TemplateSubtreeFilter.Unfiltered : filter, names, includeExpectedPerContainer: true);
                if (!filter.IsActive || containerMatchesDirectly || items.Count > 0)
                {
                    addedContainers.Add(new StaticContainerPoolEntry(
                        cid,
                        names.GetItemName(cid),
                        aPool!.ExpectedItemCount,
                        aPool.TotalPoolWeight,
                        items));
                }

                continue;
            }

            if (inB && !inA)
            {
                var items = ProjectPoolItems(bPool!, containerMatchesDirectly ? TemplateSubtreeFilter.Unfiltered : filter, names, includeExpectedPerContainer: true);
                if (!filter.IsActive || containerMatchesDirectly || items.Count > 0)
                {
                    removedContainers.Add(new StaticContainerPoolEntry(
                        cid,
                        names.GetItemName(cid),
                        bPool!.ExpectedItemCount,
                        bPool.TotalPoolWeight,
                        items));
                }

                continue;
            }

            var itemFilter = containerMatchesDirectly ? TemplateSubtreeFilter.Unfiltered : filter;
            var bFilteredItems = FilterPoolDictionary(bPool!.ItemsByTpl, itemFilter);
            var aFilteredItems = FilterPoolDictionary(aPool!.ItemsByTpl, itemFilter);

            if (filter.IsActive && !containerMatchesDirectly && bFilteredItems.Count == 0 && aFilteredItems.Count == 0)
            {
                continue;
            }

            var distChanged = false;
            if (!filter.IsActive || containerMatchesDirectly)
            {
                var rawDistDiff = !ItemCountDistributionsEqual(bPool.ItemCountDistribution, aPool.ItemCountDistribution);
                distChanged = minLootPct <= 0.0
                    ? rawDistDiff
                    : NumericDiffMath.MeetsLootThreshold(bPool.ExpectedItemCount, aPool.ExpectedItemCount, minLootPct);
            }
            else if (bFilteredItems.Count > 0 || aFilteredItems.Count > 0)
            {
                // Under --parent item slicing, preserve pool ExpectedItemCount & TotalPoolWeight;
                // flag distribution change only if ExpectedItemCount itself shifted above threshold
                distChanged = NumericDiffMath.MeetsLootThreshold(bPool.ExpectedItemCount, aPool.ExpectedItemCount, minLootPct);
            }

            var (addedItems, removedItems, modifiedItems) = DiffPoolItemMaps(
                bFilteredItems,
                aFilteredItems,
                bPool.ExpectedItemCount,
                aPool.ExpectedItemCount,
                names,
                minLootPct);

            var mod = new StaticContainerPoolModification(
                ContainerId: cid,
                ContainerDisplayName: names.GetItemName(cid),
                BeforeExpectedItemCount: bPool.ExpectedItemCount,
                AfterExpectedItemCount: aPool.ExpectedItemCount,
                BeforeTotalPoolWeight: bPool.TotalPoolWeight,
                AfterTotalPoolWeight: aPool.TotalPoolWeight,
                DistributionChanged: distChanged,
                AddedItems: addedItems,
                RemovedItems: removedItems,
                ModifiedItems: modifiedItems);

            if (mod.HasChanges)
            {
                modifiedContainers.Add(mod);
            }
        }

        return new StaticLootDiff(addedContainers, removedContainers, modifiedContainers);
    }

    private static StaticAmmoDiff DiffStaticAmmo(
        IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>> beforeAmmo,
        IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>> afterAmmo,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        double minLootPct)
    {
        var calibers = new SortedSet<string>(beforeAmmo.Keys, StringComparer.Ordinal);
        foreach (var cal in afterAmmo.Keys)
        {
            calibers.Add(cal);
        }

        var addedCalibers = new List<StaticAmmoCaliberEntry>();
        var removedCalibers = new List<StaticAmmoCaliberEntry>();
        var modifiedCalibers = new List<StaticAmmoCaliberModification>();

        foreach (var caliber in calibers)
        {
            var inB = beforeAmmo.TryGetValue(caliber, out var bMap);
            var inA = afterAmmo.TryGetValue(caliber, out var aMap);

            if (!inB && inA)
            {
                var filtered = FilterPoolDictionary(aMap!, filter);
                if (!filter.IsActive || filtered.Count > 0)
                {
                    addedCalibers.Add(new StaticAmmoCaliberEntry(caliber, ToPoolEntries(filtered, expectedCount: null, names)));
                }

                continue;
            }

            if (inB && !inA)
            {
                var filtered = FilterPoolDictionary(bMap!, filter);
                if (!filter.IsActive || filtered.Count > 0)
                {
                    removedCalibers.Add(new StaticAmmoCaliberEntry(caliber, ToPoolEntries(filtered, expectedCount: null, names)));
                }

                continue;
            }

            var bFiltered = FilterPoolDictionary(bMap!, filter);
            var aFiltered = FilterPoolDictionary(aMap!, filter);
            if (filter.IsActive && bFiltered.Count == 0 && aFiltered.Count == 0)
            {
                continue;
            }

            var (added, removed, modified) = DiffPoolItemMaps(
                bFiltered,
                aFiltered,
                beforeExpectedItemCount: null,
                afterExpectedItemCount: null,
                names,
                minLootPct);

            var calMod = new StaticAmmoCaliberModification(caliber, added, removed, modified);
            if (calMod.HasChanges)
            {
                modifiedCalibers.Add(calMod);
            }
        }

        return new StaticAmmoDiff(addedCalibers, removedCalibers, modifiedCalibers);
    }

    private static (
        List<StaticPoolItemEntry> Added,
        List<StaticPoolItemEntry> Removed,
        List<StaticPoolItemModification> Modified) DiffPoolItemMaps(
        SortedDictionary<MongoId, StaticPoolItem> beforeMap,
        SortedDictionary<MongoId, StaticPoolItem> afterMap,
        double? beforeExpectedItemCount,
        double? afterExpectedItemCount,
        DiffNameResolver names,
        double minLootPct)
    {
        var itemIds = new SortedSet<MongoId>(beforeMap.Keys);
        foreach (var id in afterMap.Keys)
        {
            itemIds.Add(id);
        }

        var added = new List<StaticPoolItemEntry>();
        var removed = new List<StaticPoolItemEntry>();
        var modified = new List<StaticPoolItemModification>();

        foreach (var id in itemIds)
        {
            var inB = beforeMap.TryGetValue(id, out var bVal);
            var inA = afterMap.TryGetValue(id, out var aVal);

            if (!inB && inA)
            {
                var exp = afterExpectedItemCount is { } ae ? NumericDiffMath.RoundExpectedPerContainer(ae, aVal!.Share) : (double?)null;
                added.Add(new StaticPoolItemEntry(id, names.GetItemName(id), aVal!.RelativeProbability, aVal.Share, exp));
            }
            else if (inB && !inA)
            {
                var exp = beforeExpectedItemCount is { } be ? NumericDiffMath.RoundExpectedPerContainer(be, bVal!.Share) : (double?)null;
                removed.Add(new StaticPoolItemEntry(id, names.GetItemName(id), bVal!.RelativeProbability, bVal.Share, exp));
            }
            else if (inB && inA)
            {
                double? bExp = beforeExpectedItemCount is { } be ? NumericDiffMath.RoundExpectedPerContainer(be, bVal!.Share) : null;
                double? aExp = afterExpectedItemCount is { } ae ? NumericDiffMath.RoundExpectedPerContainer(ae, aVal!.Share) : null;

                bool changed;
                if (minLootPct <= 0.0)
                {
                    changed = !NumericDiffMath.FloatsEqual(bVal!.RelativeProbability, aVal!.RelativeProbability)
                        || !NumericDiffMath.FloatsEqual(bVal.Share, aVal.Share, NumericDiffMath.ShareEpsilon)
                        || !NumericDiffMath.NullableFloatsEqual(bExp, aExp, NumericDiffMath.ShareEpsilon);
                }
                else
                {
                    changed = NumericDiffMath.MeetsLootThreshold(bVal!.Share, aVal!.Share, minLootPct, NumericDiffMath.ShareEpsilon)
                        || (bExp is { } bev && aExp is { } aev && NumericDiffMath.MeetsLootThreshold(bev, aev, minLootPct, NumericDiffMath.ShareEpsilon));
                }

                if (changed)
                {
                    modified.Add(new StaticPoolItemModification(
                        ItemId: id,
                        DisplayName: names.GetItemName(id),
                        Before: bVal,
                        After: aVal,
                        BeforeExpectedPerContainer: bExp,
                        AfterExpectedPerContainer: aExp));
                }
            }
        }

        return (added, removed, modified);
    }

    private static LooseLootDiff DiffLooseLoot(
        LooseLootSummary before,
        LooseLootSummary after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        double minLootPct)
    {
        var spIds = new SortedSet<MongoId>(before.Spawnpoints.Keys);
        foreach (var id in after.Spawnpoints.Keys)
        {
            spIds.Add(id);
        }

        var addedSp = new List<LooseSpawnEntry>();
        var removedSp = new List<LooseSpawnEntry>();
        var modifiedSp = new List<LooseSpawnModification>();

        foreach (var id in spIds)
        {
            var inB = before.Spawnpoints.TryGetValue(id, out var bSp);
            var inA = after.Spawnpoints.TryGetValue(id, out var aSp);

            var bMatches = inB && LooseSummaryMatchesFilter(id, bSp!, filter);
            var aMatches = inA && LooseSummaryMatchesFilter(id, aSp!, filter);

            if (!bMatches && !aMatches)
            {
                continue;
            }

            if (!inB && inA)
            {
                addedSp.Add(new LooseSpawnEntry(id, names.GetItemName(id), aSp!));
            }
            else if (inB && !inA)
            {
                removedSp.Add(new LooseSpawnEntry(id, names.GetItemName(id), bSp!));
            }
            else if (inB && inA && IsLooseSpawnModified(bSp!, aSp!, minLootPct))
            {
                modifiedSp.Add(new LooseSpawnModification(id, names.GetItemName(id), bSp!, aSp!));
            }
        }

        var forcedIds = new SortedSet<MongoId>(before.SpawnpointsForced.Keys);
        foreach (var id in after.SpawnpointsForced.Keys)
        {
            forcedIds.Add(id);
        }

        var addedForced = new List<ForcedSpawnEntry>();
        var removedForced = new List<ForcedSpawnEntry>();
        var modifiedForced = new List<ForcedSpawnModification>();

        foreach (var id in forcedIds)
        {
            if (!filter.Contains(id))
            {
                continue;
            }

            var inB = before.SpawnpointsForced.TryGetValue(id, out var bF);
            var inA = after.SpawnpointsForced.TryGetValue(id, out var aF);

            if (!inB && inA)
            {
                addedForced.Add(new ForcedSpawnEntry(id, names.GetItemName(id), aF!));
            }
            else if (inB && !inA)
            {
                removedForced.Add(new ForcedSpawnEntry(id, names.GetItemName(id), bF!));
            }
            else if (inB && inA && IsForcedSpawnModified(bF!, aF!, minLootPct))
            {
                modifiedForced.Add(new ForcedSpawnModification(id, names.GetItemName(id), bF!, aF!));
            }
        }

        return new LooseLootDiff(addedSp, removedSp, modifiedSp, addedForced, removedForced, modifiedForced);
    }

    private static bool IsLooseSpawnModified(LooseSpawnSummary before, LooseSpawnSummary after, double minLootPct)
    {
        var variantsEqual = ChildVariantsEqual(before.ChildVariants, after.ChildVariants);

        if (minLootPct <= 0.0)
        {
            return before.SpawnpointCount != after.SpawnpointCount
                || before.AlwaysSpawnCount != after.AlwaysSpawnCount
                || !NumericDiffMath.FloatsEqual(before.TotalRelWeight, after.TotalRelWeight)
                || !NumericDiffMath.FloatsEqual(before.ExpectedSpawns, after.ExpectedSpawns)
                || !NumericDiffMath.FloatsEqual(before.ExpectedUnits, after.ExpectedUnits)
                || !NumericDiffMath.FloatsEqual(before.MaxProbability, after.MaxProbability)
                || !variantsEqual;
        }

        if (before.AlwaysSpawnCount != after.AlwaysSpawnCount || !variantsEqual)
        {
            return true;
        }

        return NumericDiffMath.MeetsLootThreshold(before.ExpectedSpawns, after.ExpectedSpawns, minLootPct)
            || NumericDiffMath.MeetsLootThreshold(before.ExpectedUnits, after.ExpectedUnits, minLootPct)
            || NumericDiffMath.MeetsLootThreshold(before.MaxProbability, after.MaxProbability, minLootPct)
            || NumericDiffMath.MeetsLootThreshold(before.SpawnpointCount, after.SpawnpointCount, minLootPct);
    }

    private static bool IsForcedSpawnModified(ForcedSpawnSummary before, ForcedSpawnSummary after, double minLootPct)
    {
        if (minLootPct <= 0.0)
        {
            return before.PointCount != after.PointCount
                || before.AlwaysSpawnCount != after.AlwaysSpawnCount
                || !NumericDiffMath.FloatsEqual(before.ExpectedSpawns, after.ExpectedSpawns)
                || !NumericDiffMath.FloatsEqual(before.ExpectedUnits, after.ExpectedUnits);
        }

        if (before.AlwaysSpawnCount != after.AlwaysSpawnCount)
        {
            return true;
        }

        return NumericDiffMath.MeetsLootThreshold(before.ExpectedSpawns, after.ExpectedSpawns, minLootPct)
            || NumericDiffMath.MeetsLootThreshold(before.ExpectedUnits, after.ExpectedUnits, minLootPct)
            || NumericDiffMath.MeetsLootThreshold(before.PointCount, after.PointCount, minLootPct);
    }

    private static StaticContainersDiff DiffStaticContainers(
        StaticContainersSummary before,
        StaticContainersSummary after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        double minLootPct)
    {
        // 1. StaticWeapons multiset
        var bWeapons = FilterStaticWeapons(before.StaticWeapons, filter);
        var aWeapons = FilterStaticWeapons(after.StaticWeapons, filter);
        var weaponDeltas = DiffWeaponMultiset(bWeapons, aWeapons, names);

        // 2. ContainersByTpl
        var containerIds = new SortedSet<MongoId>(before.ContainersByTpl.Keys);
        foreach (var cid in after.ContainersByTpl.Keys)
        {
            containerIds.Add(cid);
        }

        var addedContainers = new List<StaticContainerCountEntry>();
        var removedContainers = new List<StaticContainerCountEntry>();
        var modifiedContainers = new List<StaticContainerCountModification>();

        foreach (var cid in containerIds)
        {
            if (!filter.Contains(cid))
            {
                continue;
            }

            var inB = before.ContainersByTpl.TryGetValue(cid, out var bSummary);
            var inA = after.ContainersByTpl.TryGetValue(cid, out var aSummary);

            if (!inB && inA)
            {
                addedContainers.Add(new StaticContainerCountEntry(cid, names.GetItemName(cid), aSummary!));
            }
            else if (inB && !inA)
            {
                removedContainers.Add(new StaticContainerCountEntry(cid, names.GetItemName(cid), bSummary!));
            }
            else if (inB && inA && IsStaticContainerSummaryModified(bSummary!, aSummary!, minLootPct))
            {
                modifiedContainers.Add(new StaticContainerCountModification(cid, names.GetItemName(cid), bSummary!, aSummary!));
            }
        }

        // 3. StaticForced multiset
        var bForced = FilterStaticForced(before.StaticForced, filter);
        var aForced = FilterStaticForced(after.StaticForced, filter);
        var forcedDeltas = DiffStaticForcedMultiset(bForced, aForced, names);

        return new StaticContainersDiff(
            WeaponDeltas: weaponDeltas,
            AddedContainers: addedContainers,
            RemovedContainers: removedContainers,
            ModifiedContainers: modifiedContainers,
            ForcedDeltas: forcedDeltas);
    }

    private static bool IsStaticContainerSummaryModified(
        StaticContainerTplSummary before,
        StaticContainerTplSummary after,
        double minLootPct)
    {
        if (minLootPct <= 0.0)
        {
            return before.TotalCount != after.TotalCount
                || before.AlwaysSpawnCount != after.AlwaysSpawnCount
                || !NumericDiffMath.FloatsEqual(before.SumProbability, after.SumProbability);
        }

        if (before.AlwaysSpawnCount != after.AlwaysSpawnCount)
        {
            return true;
        }

        return NumericDiffMath.MeetsLootThreshold(before.SumProbability, after.SumProbability, minLootPct)
            || NumericDiffMath.MeetsLootThreshold(before.TotalCount, after.TotalCount, minLootPct);
    }

    private static List<StaticWeaponCountDelta> DiffWeaponMultiset(
        List<StaticWeaponEntry> before,
        List<StaticWeaponEntry> after,
        DiffNameResolver names)
    {
        var allDistinct = new List<StaticWeaponEntry>();
        var bCounts = CountWeaponMultiset(before, allDistinct);
        var aCounts = CountWeaponMultiset(after, allDistinct);

        allDistinct.Sort(StaticWeaponEntryComparer.Instance);
        var deltas = new List<StaticWeaponCountDelta>();

        foreach (var weapon in allDistinct)
        {
            var bCnt = GetWeaponCount(bCounts, weapon);
            var aCnt = GetWeaponCount(aCounts, weapon);
            if (bCnt != aCnt)
            {
                deltas.Add(new StaticWeaponCountDelta(weapon, names.GetItemName(weapon.RootTpl), bCnt, aCnt));
            }
        }

        return deltas;
    }

    private static List<StaticForcedCountDelta> DiffStaticForcedMultiset(
        List<StaticForcedEntry> before,
        List<StaticForcedEntry> after,
        DiffNameResolver names)
    {
        var bCounts = new Dictionary<StaticForcedEntry, int>();
        foreach (var e in before)
        {
            bCounts[e] = bCounts.GetValueOrDefault(e) + 1;
        }

        var aCounts = new Dictionary<StaticForcedEntry, int>();
        foreach (var e in after)
        {
            aCounts[e] = aCounts.GetValueOrDefault(e) + 1;
        }

        var keys = new HashSet<StaticForcedEntry>(bCounts.Keys);
        keys.UnionWith(aCounts.Keys);

        var ordered = keys
            .OrderBy(static e => e.ContainerId, StringComparer.Ordinal)
            .ThenBy(static e => e.ContainerTpl)
            .ThenBy(static e => e.ItemTpl)
            .ToArray();

        var deltas = new List<StaticForcedCountDelta>();
        foreach (var entry in ordered)
        {
            var bCnt = bCounts.GetValueOrDefault(entry);
            var aCnt = aCounts.GetValueOrDefault(entry);
            if (bCnt != aCnt)
            {
                deltas.Add(new StaticForcedCountDelta(
                    Forced: entry,
                    ItemDisplayName: names.GetItemName(entry.ItemTpl),
                    ContainerDisplayName: entry.ContainerTpl is { } ct ? names.GetItemName(ct) : null,
                    BeforeCount: bCnt,
                    AfterCount: aCnt));
            }
        }

        return deltas;
    }

    private static List<(StaticWeaponEntry Item, int Count)> CountWeaponMultiset(
        List<StaticWeaponEntry> items,
        List<StaticWeaponEntry> distinctAccumulator)
    {
        var comparer = StaticWeaponEntryComparer.Instance;
        var counts = new List<(StaticWeaponEntry Item, int Count)>();
        foreach (var item in items)
        {
            var idx = counts.FindIndex(x => comparer.Compare(x.Item, item) == 0);
            if (idx >= 0)
            {
                counts[idx] = (counts[idx].Item, counts[idx].Count + 1);
            }
            else
            {
                counts.Add((item, 1));
                if (!distinctAccumulator.Any(d => comparer.Compare(d, item) == 0))
                {
                    distinctAccumulator.Add(item);
                }
            }
        }

        return counts;
    }

    private static int GetWeaponCount(List<(StaticWeaponEntry Item, int Count)> counts, StaticWeaponEntry target)
    {
        var comparer = StaticWeaponEntryComparer.Instance;
        foreach (var (item, count) in counts)
        {
            if (comparer.Compare(item, target) == 0)
            {
                return count;
            }
        }

        return 0;
    }

    private static bool LocationReferencesFilter(LocationData loc, TemplateSubtreeFilter filter)
    {
        if (loc.Base.AccessKeys.Any(filter.Contains) || loc.Base.AccessKeysPvE.Any(filter.Contains))
        {
            return true;
        }

        foreach (var (cid, pool) in loc.StaticLoot)
        {
            if (filter.Contains(cid) || pool.ItemsByTpl.Keys.Any(filter.Contains))
            {
                return true;
            }
        }

        foreach (var ammoPool in loc.StaticAmmo.Values)
        {
            if (ammoPool.Keys.Any(filter.Contains))
            {
                return true;
            }
        }

        foreach (var (tpl, sp) in loc.LooseLoot.Spawnpoints)
        {
            if (LooseSummaryMatchesFilter(tpl, sp, filter))
            {
                return true;
            }
        }

        if (loc.LooseLoot.SpawnpointsForced.Keys.Any(filter.Contains))
        {
            return true;
        }

        if (loc.StaticContainers.ContainersByTpl.Keys.Any(filter.Contains))
        {
            return true;
        }

        if (FilterStaticWeapons(loc.StaticContainers.StaticWeapons, filter).Count > 0)
        {
            return true;
        }

        return FilterStaticForced(loc.StaticContainers.StaticForced, filter).Count > 0;
    }

    private static bool LooseSummaryMatchesFilter(MongoId rootTpl, LooseSpawnSummary summary, TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive || filter.Contains(rootTpl))
        {
            return true;
        }

        foreach (var variant in summary.ChildVariants)
        {
            if (LootNodesMatchFilter(variant.ChildTree, filter))
            {
                return true;
            }
        }

        return false;
    }

    private static List<StaticWeaponEntry> FilterStaticWeapons(
        IReadOnlyList<StaticWeaponEntry> weapons,
        TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. weapons];
        }

        var result = new List<StaticWeaponEntry>();
        foreach (var w in weapons)
        {
            if (filter.Contains(w.RootTpl) || LootNodesMatchFilter(w.Children, filter))
            {
                result.Add(w);
            }
        }

        return result;
    }

    private static List<StaticForcedEntry> FilterStaticForced(
        IReadOnlyList<StaticForcedEntry> entries,
        TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. entries];
        }

        var result = new List<StaticForcedEntry>();
        foreach (var e in entries)
        {
            if (filter.Contains(e.ItemTpl) || (e.ContainerTpl is { } ct && filter.Contains(ct)))
            {
                result.Add(e);
            }
        }

        return result;
    }

    private static bool LootNodesMatchFilter(IReadOnlyList<CanonicalLootItemNode> nodes, TemplateSubtreeFilter filter)
    {
        foreach (var node in nodes)
        {
            if (filter.Contains(node.Tpl) || LootNodesMatchFilter(node.Children, filter))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ChildVariantsEqual(
        IReadOnlyList<LooseChildTreeVariant> left,
        IReadOnlyList<LooseChildTreeVariant> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].VariantCount != right[i].VariantCount
                || !CanonicalLootTreeComparer.Instance.Equals(left[i].ChildTree, right[i].ChildTree))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ItemCountDistributionsEqual(
        IReadOnlyList<ItemCountWeight> left,
        IReadOnlyList<ItemCountWeight> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].Count != right[i].Count
                || !NumericDiffMath.FloatsEqual(left[i].RelativeProbability, right[i].RelativeProbability))
            {
                return false;
            }
        }

        return true;
    }

    private static SortedDictionary<MongoId, StaticPoolItem> FilterPoolDictionary(
        IReadOnlyDictionary<MongoId, StaticPoolItem> pool,
        TemplateSubtreeFilter filter)
    {
        var sorted = new SortedDictionary<MongoId, StaticPoolItem>();
        foreach (var (tpl, val) in pool)
        {
            if (filter.Contains(tpl))
            {
                sorted[tpl] = val;
            }
        }

        return sorted;
    }

    private static List<StaticPoolItemEntry> ProjectPoolItems(
        StaticContainerPool pool,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        bool includeExpectedPerContainer)
    {
        var filtered = FilterPoolDictionary(pool.ItemsByTpl, filter);
        return ToPoolEntries(
            filtered,
            includeExpectedPerContainer ? pool.ExpectedItemCount : null,
            names);
    }

    private static List<StaticPoolItemEntry> ToPoolEntries(
        SortedDictionary<MongoId, StaticPoolItem> map,
        double? expectedCount,
        DiffNameResolver names)
    {
        var list = new List<StaticPoolItemEntry>(map.Count);
        foreach (var (tpl, val) in map)
        {
            var exp = expectedCount is { } ec
                ? NumericDiffMath.RoundExpectedPerContainer(ec, val.Share)
                : (double?)null;
            list.Add(new StaticPoolItemEntry(tpl, names.GetItemName(tpl), val.RelativeProbability, val.Share, exp));
        }

        return list;
    }

    private static string FormatBool(bool value) => value ? "true" : "false";

    private static string? FormatNullableDouble(double? value) =>
        value?.ToString("G", CultureInfo.InvariantCulture);
}
