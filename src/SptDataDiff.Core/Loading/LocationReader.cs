using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal static class LocationReader
{
    private const int MaxChildDepth = 32;

    public static SortedDictionary<string, LocationData> ReadLocations(string databaseDir)
    {
        var locationsRoot = Path.Combine(databaseDir, "locations");
        var result = new SortedDictionary<string, LocationData>(StringComparer.Ordinal);
        if (!Directory.Exists(locationsRoot))
        {
            return result;
        }

        var mapDirs = Directory.EnumerateDirectories(locationsRoot)
            .OrderBy(static d => Path.GetFileName(d), StringComparer.Ordinal);

        foreach (var mapDir in mapDirs)
        {
            var basePath = Path.Combine(mapDir, "base.json");
            if (!File.Exists(basePath))
            {
                continue;
            }

            var mapKey = Path.GetFileName(mapDir);
            var locBase = ReadBase(basePath, mapKey);
            var staticLoot = ReadStaticLoot(Path.Combine(mapDir, "staticLoot.json"));
            var staticAmmo = ReadStaticAmmo(Path.Combine(mapDir, "staticAmmo.json"));
            var looseLoot = ReadLooseLoot(Path.Combine(mapDir, "looseLoot.json"));
            var staticContainers = ReadStaticContainers(Path.Combine(mapDir, "staticContainers.json"));

            result[mapKey] = new LocationData(
                MapKey: mapKey,
                Base: locBase,
                StaticLoot: staticLoot,
                StaticAmmo: staticAmmo,
                LooseLoot: looseLoot,
                StaticContainers: staticContainers);
        }

        return result;
    }

    private static LocationBase ReadBase(string basePath, string mapKey)
    {
        using var doc = LoaderJsonHelpers.ParseFile(basePath);
        var root = doc.RootElement;

        var baseId = LoaderJsonHelpers.ReadOptionalString(root, "_Id") ?? string.Empty;
        var id = LoaderJsonHelpers.ReadOptionalString(root, "Id") ?? mapKey;
        var rawName = LoaderJsonHelpers.ReadOptionalString(root, "Name") ?? string.Empty;
        var enabled = LoaderJsonHelpers.ReadOptionalBool(root, "Enabled", caseInsensitive: true) ?? false;
        var globalMod = LoaderJsonHelpers.ReadOptionalDoubleAllowString(root, "GlobalLootChanceModifier", caseInsensitive: true);
        var globalModPvE = LoaderJsonHelpers.ReadOptionalDoubleAllowString(root, "GlobalLootChanceModifierPvE", caseInsensitive: true);
        var accessKeys = LoaderJsonHelpers.ReadSortedMongoIdSet(root, "AccessKeys", caseInsensitive: true);
        var accessKeysPvE = LoaderJsonHelpers.ReadSortedMongoIdSet(root, "AccessKeysPvE", caseInsensitive: true);

        return new LocationBase(
            BaseId: baseId,
            Id: id,
            RawName: rawName,
            Enabled: enabled,
            GlobalLootChanceModifier: globalMod,
            GlobalLootChanceModifierPvE: globalModPvE,
            AccessKeys: accessKeys,
            AccessKeysPvE: accessKeysPvE);
    }

    private static SortedDictionary<MongoId, StaticContainerPool> ReadStaticLoot(string staticLootPath)
    {
        var pools = new SortedDictionary<MongoId, StaticContainerPool>();
        if (!File.Exists(staticLootPath))
        {
            return pools;
        }

        using var doc = LoaderJsonHelpers.ParseFile(staticLootPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return pools;
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (!MongoId.TryParse(prop.Name, out var containerTpl) || prop.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var poolObj = prop.Value;
            var countWeightsByCount = new SortedDictionary<int, List<double>>();
            if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(poolObj, "itemcountDistribution", out var icdArr)
                && icdArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in icdArr.EnumerateArray())
                {
                    var cnt = LoaderJsonHelpers.ReadIntAllowString(entry, "count", 0, caseInsensitive: true);
                    var rel = LoaderJsonHelpers.ReadDoubleAllowString(entry, "relativeProbability", 0.0, caseInsensitive: true);
                    if (!countWeightsByCount.TryGetValue(cnt, out var bucket))
                    {
                        bucket = [];
                        countWeightsByCount[cnt] = bucket;
                    }

                    bucket.Add(rel);
                }
            }

            var countDist = new List<ItemCountWeight>(countWeightsByCount.Count);
            var countWeightTerms = new List<double>(countWeightsByCount.Count);
            var weightedCountTerms = new List<double>(countWeightsByCount.Count);

            foreach (var (cnt, terms) in countWeightsByCount)
            {
                var relSum = LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(terms));
                countDist.Add(new ItemCountWeight(cnt, relSum));
                if (relSum > 0.0)
                {
                    countWeightTerms.Add(relSum);
                    weightedCountTerms.Add(cnt * relSum);
                }
            }

            var totalCountWeight = LoaderJsonHelpers.SumDeterministic(countWeightTerms);
            var expectedItemCount = totalCountWeight > 0.0
                ? LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(weightedCountTerms) / totalCountWeight)
                : 0.0;

            var (itemsByTpl, totalPoolWeight) = ReadPoolDistribution(poolObj, "itemDistribution");
            pools[containerTpl] = new StaticContainerPool(
                ExpectedItemCount: expectedItemCount,
                TotalPoolWeight: totalPoolWeight,
                ItemCountDistribution: countDist,
                ItemsByTpl: itemsByTpl);
        }

        return pools;
    }

    private static SortedDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>> ReadStaticAmmo(string staticAmmoPath)
    {
        var result = new SortedDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>>(StringComparer.Ordinal);
        if (!File.Exists(staticAmmoPath))
        {
            return result;
        }

        using var doc = LoaderJsonHelpers.ParseFile(staticAmmoPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var (itemsByTpl, _) = ReadPoolDistributionArray(prop.Value);
            result[prop.Name] = itemsByTpl;
        }

        return result;
    }

    private static (SortedDictionary<MongoId, StaticPoolItem> ItemsByTpl, double TotalWeight) ReadPoolDistribution(
        JsonElement parentObj,
        string arrayName)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(parentObj, arrayName, out var arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return (new SortedDictionary<MongoId, StaticPoolItem>(), 0.0);
        }

        return ReadPoolDistributionArray(arr);
    }

    private static (SortedDictionary<MongoId, StaticPoolItem> ItemsByTpl, double TotalWeight) ReadPoolDistributionArray(
        JsonElement arr)
    {
        var weightsByTpl = new SortedDictionary<MongoId, List<double>>();
        var allTerms = new List<double>();

        foreach (var entry in arr.EnumerateArray())
        {
            var tplStr = LoaderJsonHelpers.ReadOptionalString(entry, "tpl", caseInsensitive: true);
            if (string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var tpl))
            {
                continue;
            }

            var rel = LoaderJsonHelpers.ReadDoubleAllowString(entry, "relativeProbability", 0.0, caseInsensitive: true);
            if (rel < 0.0)
            {
                rel = 0.0;
            }

            if (!weightsByTpl.TryGetValue(tpl, out var list))
            {
                list = [];
                weightsByTpl[tpl] = list;
            }

            list.Add(rel);
            if (rel > 0.0)
            {
                allTerms.Add(rel);
            }
        }

        var totalWeight = LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(allTerms));
        var itemsByTpl = new SortedDictionary<MongoId, StaticPoolItem>();
        foreach (var (tpl, terms) in weightsByTpl)
        {
            var relSum = LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(terms));
            var share = totalWeight > 0.0
                ? LoaderJsonHelpers.RoundShare(relSum / totalWeight)
                : 0.0;
            itemsByTpl[tpl] = new StaticPoolItem(relSum, share);
        }

        return (itemsByTpl, totalWeight);
    }

    private static LooseLootSummary ReadLooseLoot(string looseLootPath)
    {
        if (!File.Exists(looseLootPath))
        {
            return new LooseLootSummary(
                new SortedDictionary<MongoId, LooseSpawnSummary>(),
                new SortedDictionary<MongoId, ForcedSpawnSummary>());
        }

        using var doc = LoaderJsonHelpers.ParseFile(looseLootPath);
        var root = doc.RootElement;

        var spawnpoints = new SortedDictionary<MongoId, LooseSpawnSummary>();
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "spawnpoints", out var spArr)
            && spArr.ValueKind == JsonValueKind.Array)
        {
            var accumulators = new Dictionary<MongoId, LooseSpawnAccumulator>();
            foreach (var sp in spArr.EnumerateArray())
            {
                ProcessLooseSpawnpoint(sp, accumulators);
            }

            foreach (var (tpl, acc) in accumulators)
            {
                var variants = acc.ChildVariantCounts.Count == 0
                    ? []
                    : acc.ChildVariantCounts
                        .OrderBy(static kvp => kvp.Key, CanonicalLootTreeComparer.Instance)
                        .Select(static kvp => new LooseChildTreeVariant(kvp.Key, kvp.Value))
                        .ToArray();

                spawnpoints[tpl] = new LooseSpawnSummary(
                    SpawnpointCount: acc.SpawnpointCount,
                    AlwaysSpawnCount: acc.AlwaysSpawnCount,
                    TotalRelWeight: LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(acc.RelWeights)),
                    ExpectedSpawns: LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(acc.ExpectedSpawnTerms)),
                    ExpectedUnits: LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(acc.ExpectedUnitTerms)),
                    MaxProbability: acc.MaxProbability,
                    ChildVariants: variants);
            }
        }

        var forced = new SortedDictionary<MongoId, ForcedSpawnSummary>();
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "spawnpointsForced", out var forcedArr)
            && forcedArr.ValueKind == JsonValueKind.Array)
        {
            var forcedAccumulators = new Dictionary<MongoId, ForcedSpawnAccumulator>();
            foreach (var spf in forcedArr.EnumerateArray())
            {
                ProcessForcedSpawnpoint(spf, forcedAccumulators);
            }

            foreach (var (tpl, acc) in forcedAccumulators)
            {
                forced[tpl] = new ForcedSpawnSummary(
                    PointCount: acc.PointCount,
                    AlwaysSpawnCount: acc.AlwaysSpawnCount,
                    ExpectedSpawns: LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(acc.ExpectedSpawnTerms)),
                    ExpectedUnits: LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(acc.ExpectedUnitTerms)));
            }
        }

        return new LooseLootSummary(spawnpoints, forced);
    }

    private static void ProcessLooseSpawnpoint(
        JsonElement sp,
        Dictionary<MongoId, LooseSpawnAccumulator> accumulators)
    {
        if (sp.ValueKind != JsonValueKind.Object
            || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(sp, "template", out var tplObj)
            || tplObj.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var rawProb = LoaderJsonHelpers.ReadDoubleAllowString(sp, "probability", 0.0, caseInsensitive: true);
        var isAlwaysSpawn = LoaderJsonHelpers.ReadOptionalBool(tplObj, "IsAlwaysSpawn", caseInsensitive: true) ?? false;
        var isGuaranteed = isAlwaysSpawn || rawProb >= 1.0;
        var effectiveProb = LoaderJsonHelpers.EffectiveProbability(rawProb, isAlwaysSpawn);

        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(tplObj, "Items", out var itemsArr)
            || itemsArr.ValueKind != JsonValueKind.Array
            || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(sp, "itemDistribution", out var distArr)
            || distArr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var rootsByJoinKey = new Dictionary<string, RawLootItem>(StringComparer.Ordinal);
        Dictionary<string, List<RawLootItem>>? childrenByParentId = null;

        foreach (var itemEl in itemsArr.EnumerateArray())
        {
            if (itemEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var itemId = LoaderJsonHelpers.ReadOptionalString(itemEl, "_id") ?? string.Empty;
            var tplStr = LoaderJsonHelpers.ReadOptionalString(itemEl, "_tpl");
            if (string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var itemTpl))
            {
                continue;
            }

            var parentId = LoaderJsonHelpers.ReadOptionalString(itemEl, "parentId");
            JsonElement? upd = itemEl.TryGetProperty("upd", out var updEl) && updEl.ValueKind == JsonValueKind.Object
                ? updEl
                : null;

            if (string.IsNullOrEmpty(parentId))
            {
                var composedKey = LoaderJsonHelpers.ReadOptionalString(itemEl, "composedKey");
                var joinKey = !string.IsNullOrEmpty(composedKey) ? composedKey : itemId;
                if (!string.IsNullOrEmpty(joinKey))
                {
                    rootsByJoinKey.TryAdd(joinKey, new RawLootItem(itemId, itemTpl, string.Empty, upd));
                }
            }
            else
            {
                var slotId = LoaderJsonHelpers.ReadOptionalString(itemEl, "slotId") ?? string.Empty;
                childrenByParentId ??= new Dictionary<string, List<RawLootItem>>(StringComparer.Ordinal);
                if (!childrenByParentId.TryGetValue(parentId, out var siblings))
                {
                    siblings = [];
                    childrenByParentId[parentId] = siblings;
                }

                siblings.Add(new RawLootItem(itemId, itemTpl, slotId, upd));
            }
        }

        var distEntries = new List<(string Key, double RelProb)>();
        var spotWeightTerms = new List<double>();
        foreach (var distEl in distArr.EnumerateArray())
        {
            if (distEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? distKey = null;
            if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(distEl, "composedKey", out var ckObj)
                && ckObj.ValueKind == JsonValueKind.Object)
            {
                distKey = LoaderJsonHelpers.ReadOptionalString(ckObj, "key", caseInsensitive: true);
            }

            if (string.IsNullOrEmpty(distKey))
            {
                continue;
            }

            var relProb = LoaderJsonHelpers.ReadDoubleAllowString(distEl, "relativeProbability", 0.0, caseInsensitive: true);
            if (relProb < 0.0)
            {
                relProb = 0.0;
            }

            distEntries.Add((distKey, relProb));
            if (relProb > 0.0)
            {
                spotWeightTerms.Add(relProb);
            }
        }

        var sumRelProb = LoaderJsonHelpers.SumDeterministic(spotWeightTerms);
        var seenRootTpls = new HashSet<MongoId>();
        Dictionary<MongoId, List<double>>? spotProbsByTpl = null;

        foreach (var (distKey, relProb) in distEntries)
        {
            if (!rootsByJoinKey.TryGetValue(distKey, out var rootItem))
            {
                continue;
            }

            var rootTpl = rootItem.Tpl;
            if (!accumulators.TryGetValue(rootTpl, out var acc))
            {
                acc = new LooseSpawnAccumulator();
                accumulators[rootTpl] = acc;
            }

            if (seenRootTpls.Add(rootTpl))
            {
                acc.SpawnpointCount++;
                if (isGuaranteed)
                {
                    acc.AlwaysSpawnCount++;
                }
            }

            if (relProb > 0.0)
            {
                acc.RelWeights.Add(relProb);
            }

            var entryProb = sumRelProb > 0.0 && relProb > 0.0
                ? effectiveProb * (relProb / sumRelProb)
                : 0.0;

            if (entryProb > 0.0)
            {
                var stackCount = LoaderJsonHelpers.ParseStackObjectsCountOrDefault(rootItem.Upd, defaultValue: 1);
                acc.ExpectedSpawnTerms.Add(entryProb);
                acc.ExpectedUnitTerms.Add(entryProb * stackCount);

                spotProbsByTpl ??= [];
                if (!spotProbsByTpl.TryGetValue(rootTpl, out var spotTerms))
                {
                    spotTerms = [];
                    spotProbsByTpl[rootTpl] = spotTerms;
                }

                spotTerms.Add(entryProb);
            }

            if (childrenByParentId is not null && !string.IsNullOrEmpty(rootItem.Id))
            {
                var childTree = BuildCanonicalLootChildren(rootItem.Id, childrenByParentId, depth: 1);
                if (childTree.Count > 0)
                {
                    acc.ChildVariantCounts[childTree] = acc.ChildVariantCounts.GetValueOrDefault(childTree) + 1;
                }
            }
        }

        if (spotProbsByTpl is not null)
        {
            foreach (var (tpl, spotTerms) in spotProbsByTpl)
            {
                var spotProb = LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(spotTerms));
                var acc = accumulators[tpl];
                if (spotProb > acc.MaxProbability)
                {
                    acc.MaxProbability = spotProb;
                }
            }
        }
    }

    private static void ProcessForcedSpawnpoint(
        JsonElement spf,
        Dictionary<MongoId, ForcedSpawnAccumulator> accumulators)
    {
        if (spf.ValueKind != JsonValueKind.Object
            || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(spf, "template", out var tplObj)
            || tplObj.ValueKind != JsonValueKind.Object
            || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(tplObj, "Items", out var itemsArr)
            || itemsArr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var rawProb = LoaderJsonHelpers.ReadDoubleAllowString(spf, "probability", 0.0, caseInsensitive: true);
        var isAlwaysSpawn = LoaderJsonHelpers.ReadOptionalBool(tplObj, "IsAlwaysSpawn", caseInsensitive: true) ?? false;
        var isGuaranteed = isAlwaysSpawn || rawProb >= 1.0;
        var effectiveProb = LoaderJsonHelpers.EffectiveProbability(rawProb, isAlwaysSpawn);

        var seenInPoint = new HashSet<MongoId>();
        foreach (var itemEl in itemsArr.EnumerateArray())
        {
            if (itemEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var parentId = LoaderJsonHelpers.ReadOptionalString(itemEl, "parentId");
            if (!string.IsNullOrEmpty(parentId))
            {
                continue;
            }

            var tplStr = LoaderJsonHelpers.ReadOptionalString(itemEl, "_tpl");
            if (string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var rootTpl))
            {
                continue;
            }

            if (!accumulators.TryGetValue(rootTpl, out var acc))
            {
                acc = new ForcedSpawnAccumulator();
                accumulators[rootTpl] = acc;
            }

            if (seenInPoint.Add(rootTpl))
            {
                acc.PointCount++;
                if (isGuaranteed)
                {
                    acc.AlwaysSpawnCount++;
                }
            }

            JsonElement? upd = itemEl.TryGetProperty("upd", out var updEl) && updEl.ValueKind == JsonValueKind.Object
                ? updEl
                : null;
            var stackCount = LoaderJsonHelpers.ParseStackObjectsCountOrDefault(upd, defaultValue: 1);

            if (effectiveProb > 0.0)
            {
                acc.ExpectedSpawnTerms.Add(effectiveProb);
                acc.ExpectedUnitTerms.Add(effectiveProb * stackCount);
            }
        }
    }

    private static StaticContainersSummary ReadStaticContainers(string staticContainersPath)
    {
        if (!File.Exists(staticContainersPath))
        {
            return new StaticContainersSummary(
                [],
                new SortedDictionary<MongoId, StaticContainerTplSummary>(),
                []);
        }

        using var doc = LoaderJsonHelpers.ParseFile(staticContainersPath);
        var root = doc.RootElement;

        // 1. Flat top-level Items[] on staticWeapons (no .template wrapper)
        var staticWeapons = new List<StaticWeaponEntry>();
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "staticWeapons", out var swArr)
            && swArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var weaponObj in swArr.EnumerateArray())
            {
                if (weaponObj.ValueKind != JsonValueKind.Object
                    || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(weaponObj, "Items", out var itemsArr)
                    || itemsArr.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var roots = new List<RawLootItem>();
                Dictionary<string, List<RawLootItem>>? childrenByParent = null;

                foreach (var itemEl in itemsArr.EnumerateArray())
                {
                    if (itemEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var id = LoaderJsonHelpers.ReadOptionalString(itemEl, "_id") ?? string.Empty;
                    var tplStr = LoaderJsonHelpers.ReadOptionalString(itemEl, "_tpl");
                    if (string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var tpl))
                    {
                        continue;
                    }

                    var parentId = LoaderJsonHelpers.ReadOptionalString(itemEl, "parentId");
                    var slotId = LoaderJsonHelpers.ReadOptionalString(itemEl, "slotId") ?? string.Empty;
                    JsonElement? upd = itemEl.TryGetProperty("upd", out var updEl) && updEl.ValueKind == JsonValueKind.Object
                        ? updEl
                        : null;

                    if (string.IsNullOrEmpty(parentId))
                    {
                        roots.Add(new RawLootItem(id, tpl, slotId, upd));
                    }
                    else
                    {
                        childrenByParent ??= new Dictionary<string, List<RawLootItem>>(StringComparer.Ordinal);
                        if (!childrenByParent.TryGetValue(parentId, out var siblings))
                        {
                            siblings = [];
                            childrenByParent[parentId] = siblings;
                        }

                        siblings.Add(new RawLootItem(id, tpl, slotId, upd));
                    }
                }

                foreach (var rootWeapon in roots)
                {
                    var fireMode = LoaderJsonHelpers.ExtractFireMode(rootWeapon.Upd);
                    var children = childrenByParent is not null && !string.IsNullOrEmpty(rootWeapon.Id)
                        ? BuildCanonicalLootChildren(rootWeapon.Id, childrenByParent, depth: 1)
                        : [];
                    staticWeapons.Add(new StaticWeaponEntry(rootWeapon.Tpl, fireMode, children));
                }
            }
        }

        staticWeapons.Sort(StaticWeaponEntryComparer.Instance);

        // 2. staticContainers
        var containerTplById = new Dictionary<string, MongoId>(StringComparer.Ordinal);
        var containerAccumulators = new Dictionary<MongoId, StaticContainerAccumulator>();

        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "staticContainers", out var scArr)
            && scArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var scObj in scArr.EnumerateArray())
            {
                if (scObj.ValueKind != JsonValueKind.Object
                    || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(scObj, "template", out var tplObj)
                    || tplObj.ValueKind != JsonValueKind.Object
                    || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(tplObj, "Items", out var itemsArr)
                    || itemsArr.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                MongoId? firstTpl = null;
                foreach (var itemEl in itemsArr.EnumerateArray())
                {
                    var tplStr = LoaderJsonHelpers.ReadOptionalString(itemEl, "_tpl");
                    if (!string.IsNullOrWhiteSpace(tplStr) && MongoId.TryParse(tplStr, out var parsedTpl))
                    {
                        firstTpl = parsedTpl;
                        break;
                    }
                }

                if (firstTpl is not { } containerTpl)
                {
                    continue;
                }

                var containerId = LoaderJsonHelpers.ReadOptionalString(tplObj, "Id");
                if (!string.IsNullOrEmpty(containerId))
                {
                    containerTplById.TryAdd(containerId, containerTpl);
                }

                var rawProb = LoaderJsonHelpers.ReadDoubleAllowString(scObj, "probability", 0.0, caseInsensitive: true);
                var isAlwaysSpawn = LoaderJsonHelpers.ReadOptionalBool(tplObj, "IsAlwaysSpawn", caseInsensitive: true) ?? false;
                var isGuaranteed = isAlwaysSpawn || rawProb >= 1.0;
                var effectiveProb = LoaderJsonHelpers.EffectiveProbability(rawProb, isAlwaysSpawn);

                if (!containerAccumulators.TryGetValue(containerTpl, out var acc))
                {
                    acc = new StaticContainerAccumulator();
                    containerAccumulators[containerTpl] = acc;
                }

                acc.TotalCount++;
                if (isGuaranteed)
                {
                    acc.AlwaysSpawnCount++;
                }

                if (effectiveProb > 0.0)
                {
                    acc.ProbTerms.Add(effectiveProb);
                }
            }
        }

        var containersByTpl = new SortedDictionary<MongoId, StaticContainerTplSummary>();
        foreach (var (tpl, acc) in containerAccumulators)
        {
            containersByTpl[tpl] = new StaticContainerTplSummary(
                TotalCount: acc.TotalCount,
                AlwaysSpawnCount: acc.AlwaysSpawnCount,
                SumProbability: LoaderJsonHelpers.RoundCanonical(LoaderJsonHelpers.SumDeterministic(acc.ProbTerms)));
        }

        // 3. staticForced
        var staticForced = new List<StaticForcedEntry>();
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "staticForced", out var sfArr)
            && sfArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var sfObj in sfArr.EnumerateArray())
            {
                if (sfObj.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var containerId = LoaderJsonHelpers.ReadOptionalString(sfObj, "containerId", caseInsensitive: true) ?? string.Empty;
                var itemTplStr = LoaderJsonHelpers.ReadOptionalString(sfObj, "itemTpl", caseInsensitive: true);
                if (string.IsNullOrWhiteSpace(itemTplStr) || !MongoId.TryParse(itemTplStr, out var itemTpl))
                {
                    continue;
                }

                MongoId? containerTpl = containerTplById.TryGetValue(containerId, out var matchedContainerTpl)
                    ? matchedContainerTpl
                    : null;

                staticForced.Add(new StaticForcedEntry(containerId, containerTpl, itemTpl));
            }
        }

        staticForced.Sort(static (a, b) =>
        {
            var c = string.CompareOrdinal(a.ContainerId, b.ContainerId);
            if (c != 0)
            {
                return c;
            }

            c = Nullable.Compare(a.ContainerTpl, b.ContainerTpl);
            return c != 0 ? c : a.ItemTpl.CompareTo(b.ItemTpl);
        });

        return new StaticContainersSummary(staticWeapons, containersByTpl, staticForced);
    }

    private static List<CanonicalLootItemNode> BuildCanonicalLootChildren(
        string parentId,
        Dictionary<string, List<RawLootItem>> childrenByParentId,
        int depth)
    {
        if (depth > MaxChildDepth || !childrenByParentId.TryGetValue(parentId, out var rawChildren))
        {
            return [];
        }

        var nodes = new List<CanonicalLootItemNode>(rawChildren.Count);
        foreach (var child in rawChildren)
        {
            var stackCount = LoaderJsonHelpers.ParseStackObjectsCountOrDefault(child.Upd, defaultValue: 1);
            var fireMode = LoaderJsonHelpers.ExtractFireMode(child.Upd);
            var folded = LoaderJsonHelpers.ExtractFolded(child.Upd);
            var subChildren = !string.IsNullOrEmpty(child.Id) && !string.Equals(child.Id, parentId, StringComparison.Ordinal)
                ? BuildCanonicalLootChildren(child.Id, childrenByParentId, depth + 1)
                : [];

            nodes.Add(new CanonicalLootItemNode(child.SlotId, child.Tpl, stackCount, fireMode, folded, subChildren));
        }

        nodes.Sort(CanonicalLootTreeComparer.Instance);
        return nodes;
    }

    private readonly record struct RawLootItem(string Id, MongoId Tpl, string SlotId, JsonElement? Upd);

    private sealed class LooseSpawnAccumulator
    {
        public int SpawnpointCount { get; set; }

        public int AlwaysSpawnCount { get; set; }

        public double MaxProbability { get; set; }

        public List<double> RelWeights { get; } = [];

        public List<double> ExpectedSpawnTerms { get; } = [];

        public List<double> ExpectedUnitTerms { get; } = [];

        public Dictionary<IReadOnlyList<CanonicalLootItemNode>, int> ChildVariantCounts { get; } =
            new(CanonicalLootTreeComparer.Instance);
    }

    private sealed class ForcedSpawnAccumulator
    {
        public int PointCount { get; set; }

        public int AlwaysSpawnCount { get; set; }

        public List<double> ExpectedSpawnTerms { get; } = [];

        public List<double> ExpectedUnitTerms { get; } = [];
    }

    private sealed class StaticContainerAccumulator
    {
        public int TotalCount { get; set; }

        public int AlwaysSpawnCount { get; set; }

        public List<double> ProbTerms { get; } = [];
    }
}

internal sealed class CanonicalLootTreeComparer :
    IEqualityComparer<IReadOnlyList<CanonicalLootItemNode>>,
    IComparer<IReadOnlyList<CanonicalLootItemNode>>,
    IComparer<CanonicalLootItemNode>
{
    public static readonly CanonicalLootTreeComparer Instance = new();

    public bool Equals(IReadOnlyList<CanonicalLootItemNode>? x, IReadOnlyList<CanonicalLootItemNode>? y)
    {
        if (ReferenceEquals(x, y))
        {
            return true;
        }

        if (x is null || y is null || x.Count != y.Count)
        {
            return false;
        }

        for (var i = 0; i < x.Count; i++)
        {
            if (!NodesEqual(x[i], y[i]))
            {
                return false;
            }
        }

        return true;
    }

    public int GetHashCode(IReadOnlyList<CanonicalLootItemNode> obj)
    {
        var hc = new HashCode();
        hc.Add(obj.Count);
        for (var i = 0; i < obj.Count; i++)
        {
            AddNodeHash(ref hc, obj[i]);
        }

        return hc.ToHashCode();
    }

    public int Compare(IReadOnlyList<CanonicalLootItemNode>? x, IReadOnlyList<CanonicalLootItemNode>? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var min = Math.Min(x.Count, y.Count);
        for (var i = 0; i < min; i++)
        {
            var c = Compare(x[i], y[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return x.Count.CompareTo(y.Count);
    }

    public int Compare(CanonicalLootItemNode? x, CanonicalLootItemNode? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var c = string.CompareOrdinal(x.SlotId, y.SlotId);
        if (c != 0)
        {
            return c;
        }

        c = x.Tpl.CompareTo(y.Tpl);
        if (c != 0)
        {
            return c;
        }

        c = x.StackCount.CompareTo(y.StackCount);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.FireMode, y.FireMode);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.Folded, y.Folded);
        return c != 0 ? c : Compare(x.Children, y.Children);
    }

    private bool NodesEqual(CanonicalLootItemNode a, CanonicalLootItemNode b) =>
        string.Equals(a.SlotId, b.SlotId, StringComparison.Ordinal)
        && a.Tpl == b.Tpl
        && a.StackCount == b.StackCount
        && string.Equals(a.FireMode, b.FireMode, StringComparison.Ordinal)
        && a.Folded == b.Folded
        && Equals(a.Children, b.Children);

    private static void AddNodeHash(ref HashCode hc, CanonicalLootItemNode node)
    {
        hc.Add(node.SlotId, StringComparer.Ordinal);
        hc.Add(node.Tpl);
        hc.Add(node.StackCount);
        hc.Add(node.FireMode, StringComparer.Ordinal);
        hc.Add(node.Folded);
        hc.Add(node.Children.Count);
        for (var i = 0; i < node.Children.Count; i++)
        {
            AddNodeHash(ref hc, node.Children[i]);
        }
    }
}

internal sealed class StaticWeaponEntryComparer : IComparer<StaticWeaponEntry>
{
    public static readonly StaticWeaponEntryComparer Instance = new();

    public int Compare(StaticWeaponEntry? x, StaticWeaponEntry? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null)
        {
            return -1;
        }

        if (y is null)
        {
            return 1;
        }

        var c = x.RootTpl.CompareTo(y.RootTpl);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.FireMode, y.FireMode);
        return c != 0 ? c : CanonicalLootTreeComparer.Instance.Compare(x.Children, y.Children);
    }
}
