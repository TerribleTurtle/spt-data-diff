using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class BotsDiffEngine
{
    public static BotsDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);

        var bBots = before.Bots;
        var aBots = after.Bots;

        var coreChanges = DiffCore(bBots.Core, aBots.Core, filter);

        var botKeys = new SortedSet<string>(bBots.Types.Keys, StringComparer.Ordinal);
        foreach (var k in aBots.Types.Keys)
        {
            botKeys.Add(k);
        }

        var added = new List<BotTypeSummaryEntry>();
        var removed = new List<BotTypeSummaryEntry>();
        var modified = new List<BotTypeModification>();

        foreach (var botKey in botKeys)
        {
            var inB = bBots.Types.TryGetValue(botKey, out var bBot);
            var inA = aBots.Types.TryGetValue(botKey, out var aBot);

            if (!inB && inA)
            {
                if (!filter.IsActive || BotMatchesFilter(aBot!, filter))
                {
                    added.Add(ToSummary(aBot!));
                }
            }
            else if (inB && !inA)
            {
                if (!filter.IsActive || BotMatchesFilter(bBot!, filter))
                {
                    removed.Add(ToSummary(bBot!));
                }
            }
            else if (inB && inA)
            {
                if (filter.IsActive && !BotMatchesFilter(bBot!, filter) && !BotMatchesFilter(aBot!, filter))
                {
                    continue;
                }

                var mod = DiffSingleBot(bBot!, aBot!, filter, names);
                if (mod.HasChanges)
                {
                    modified.Add(mod);
                }
            }
        }

        return new BotsDiffSection(
            CoreChanges: coreChanges,
            AddedTypes: added,
            RemovedTypes: removed,
            ModifiedTypes: modified);
    }

    private static IReadOnlyList<JsonValueChange> DiffCore(
        JsonElement before,
        JsonElement after,
        TemplateSubtreeFilter filter)
    {
        var bObj = before.ValueKind == JsonValueKind.Object ? before : BotsSection.EmptyJsonObject;
        var aObj = after.ValueKind == JsonValueKind.Object ? after : BotsSection.EmptyJsonObject;

        JsonElement effectiveBefore;
        JsonElement effectiveAfter;
        if (filter.IsActive)
        {
            var hasB = ConfigsDiffEngine.TrySliceConfigElement(bObj, path: string.Empty, parentProp: string.Empty, filter, out var slicedB);
            var hasA = ConfigsDiffEngine.TrySliceConfigElement(aObj, path: string.Empty, parentProp: string.Empty, filter, out var slicedA);
            if (!hasB && !hasA)
            {
                return [];
            }

            effectiveBefore = hasB ? slicedB : BotsSection.EmptyJsonObject;
            effectiveAfter = hasA ? slicedA : BotsSection.EmptyJsonObject;
        }
        else
        {
            effectiveBefore = bObj;
            effectiveAfter = aObj;
        }

        return JsonElementDiffer.DiffConfigElements(effectiveBefore, effectiveAfter);
    }

    private static BotTypeSummaryEntry ToSummary(BotTypeData bot) =>
        new(
            BotType: bot.BotType,
            EquipmentSlotCount: bot.Inventory.Equipment.Count,
            AmmoCaliberCount: bot.Inventory.Ammo.Count,
            ModdedParentCount: bot.Inventory.Mods.Count);

    private static BotTypeModification DiffSingleBot(
        BotTypeData before,
        BotTypeData after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var healthChanges = filter.IsActive ? [] : DiffHealth(before.Health, after.Health);
        var experienceChanges = filter.IsActive ? [] : DiffExperience(before.Experience, after.Experience);
        var chanceChanges = filter.IsActive ? [] : DiffChances(before.Chances, after.Chances);

        var poolChanges = new List<BotPoolItemDelta>();
        DiffWeightedPools("Equipment", before.Inventory.Equipment, after.Inventory.Equipment, filter, names, poolChanges);
        DiffWeightedPools("Ammo", before.Inventory.Ammo, after.Inventory.Ammo, filter, names, poolChanges);
        DiffWeightedPools("Items", before.Inventory.Items, after.Inventory.Items, filter, names, poolChanges);
        DiffGenerationWhitelists(before.Generation, after.Generation, filter, names, poolChanges);

        var modChanges = DiffMods(before.Inventory.Mods, after.Inventory.Mods, filter, names);
        var generationWeightChanges = filter.IsActive ? [] : DiffGenerationWeights(before.Generation, after.Generation);
        var skillChanges = filter.IsActive ? [] : DiffSkills(before.Skills, after.Skills);

        return new BotTypeModification(
            BotType: after.BotType,
            HealthChanges: healthChanges,
            ExperienceChanges: experienceChanges,
            ChanceChanges: chanceChanges,
            PoolChanges: poolChanges,
            ModChanges: modChanges,
            GenerationWeightChanges: generationWeightChanges,
            SkillChanges: skillChanges);
    }

    private static List<ScalarFieldChange> DiffHealth(BotHealthSummary before, BotHealthSummary after)
    {
        var changes = new List<ScalarFieldChange>();
        CompareMinMaxRange("Hydration", before.Hydration, after.Hydration, changes);
        CompareMinMaxRange("Energy", before.Energy, after.Energy, changes);
        CompareMinMaxRange("Temperature", before.Temperature, after.Temperature, changes);

        var (addedVariants, removedVariants) = HideoutDiffEngine.CountMultisetDelta(
            before.BodyPartVariants.Select(BotReader.FormatBodyPartVariantSignature),
            after.BodyPartVariants.Select(BotReader.FormatBodyPartVariantSignature));

        if (addedVariants > 0 || removedVariants > 0)
        {
            changes.Add(new ScalarFieldChange(
                "BodyParts",
                $"{IntStr(before.BodyPartVariants.Count)} variant(s)",
                $"{IntStr(after.BodyPartVariants.Count)} variant(s) (+{IntStr(addedVariants)} / -{IntStr(removedVariants)})"));
        }

        return changes;
    }

    private static IReadOnlyList<JsonValueChange> DiffExperience(JsonElement before, JsonElement after)
    {
        var bObj = before.ValueKind == JsonValueKind.Object ? before : BotsSection.EmptyJsonObject;
        var aObj = after.ValueKind == JsonValueKind.Object ? after : BotsSection.EmptyJsonObject;
        return JsonElementDiffer.DiffConfigElements(bObj, aObj);
    }

    private static List<ScalarFieldChange> DiffChances(BotChancesSummary before, BotChancesSummary after)
    {
        var changes = new List<ScalarFieldChange>();
        DiffStringDoubleMap("equipment", before.Equipment, after.Equipment, changes);
        DiffStringDoubleMap("weaponMods", before.WeaponMods, after.WeaponMods, changes);
        DiffStringDoubleMap("equipmentMods", before.EquipmentMods, after.EquipmentMods, changes);
        return changes;
    }

    private static void DiffWeightedPools(
        string poolKind,
        IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, double>> before,
        IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, double>> after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        List<BotPoolItemDelta> sink)
    {
        var groupKeys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            groupKeys.Add(k);
        }

        foreach (var groupKey in groupKeys)
        {
            before.TryGetValue(groupKey, out var bPool);
            after.TryGetValue(groupKey, out var aPool);
            DiffSingleWeightedPool(poolKind, groupKey, bPool, aPool, filter, names, sink);
        }
    }

    private static void DiffGenerationWhitelists(
        IReadOnlyDictionary<string, BotGenerationCategory> before,
        IReadOnlyDictionary<string, BotGenerationCategory> after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        List<BotPoolItemDelta> sink)
    {
        var catKeys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            catKeys.Add(k);
        }

        foreach (var catKey in catKeys)
        {
            var bWl = before.TryGetValue(catKey, out var bCat) ? bCat.Whitelist : null;
            var aWl = after.TryGetValue(catKey, out var aCat) ? aCat.Whitelist : null;
            DiffSingleWeightedPool("GenerationWhitelist", catKey, bWl, aWl, filter, names, sink);
        }
    }

    private static void DiffSingleWeightedPool(
        string poolKind,
        string groupKey,
        IReadOnlyDictionary<MongoId, double>? beforePool,
        IReadOnlyDictionary<MongoId, double>? afterPool,
        TemplateSubtreeFilter filter,
        DiffNameResolver names,
        List<BotPoolItemDelta> sink)
    {
        var ids = new SortedSet<MongoId>();
        if (beforePool is not null)
        {
            foreach (var id in beforePool.Keys)
            {
                ids.Add(id);
            }
        }

        if (afterPool is not null)
        {
            foreach (var id in afterPool.Keys)
            {
                ids.Add(id);
            }
        }

        foreach (var id in ids)
        {
            if (!filter.Contains(id))
            {
                continue;
            }

            double bWeight = 0.0;
            double aWeight = 0.0;
            var inB = beforePool is not null && beforePool.TryGetValue(id, out bWeight);
            var inA = afterPool is not null && afterPool.TryGetValue(id, out aWeight);

            if (!inB && inA)
            {
                sink.Add(new BotPoolItemDelta(poolKind, groupKey, id, names.GetItemName(id), null, aWeight));
            }
            else if (inB && !inA)
            {
                sink.Add(new BotPoolItemDelta(poolKind, groupKey, id, names.GetItemName(id), bWeight, null));
            }
            else if (inB && inA && !NumericDiffMath.FloatsEqual(bWeight, aWeight))
            {
                sink.Add(new BotPoolItemDelta(poolKind, groupKey, id, names.GetItemName(id), bWeight, aWeight));
            }
        }
    }

    private static List<BotModSlotDiff> DiffMods(
        IReadOnlyDictionary<MongoId, IReadOnlyDictionary<string, IReadOnlyList<MongoId>>> before,
        IReadOnlyDictionary<MongoId, IReadOnlyDictionary<string, IReadOnlyList<MongoId>>> after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var parentIds = new SortedSet<MongoId>(before.Keys);
        foreach (var id in after.Keys)
        {
            parentIds.Add(id);
        }

        var result = new List<BotModSlotDiff>();
        foreach (var parentId in parentIds)
        {
            var parentAllowed = !filter.IsActive || filter.Contains(parentId);
            before.TryGetValue(parentId, out var bSlots);
            after.TryGetValue(parentId, out var aSlots);

            var slotNames = new SortedSet<string>(StringComparer.Ordinal);
            if (bSlots is not null)
            {
                foreach (var s in bSlots.Keys)
                {
                    slotNames.Add(s);
                }
            }

            if (aSlots is not null)
            {
                foreach (var s in aSlots.Keys)
                {
                    slotNames.Add(s);
                }
            }

            foreach (var slotName in slotNames)
            {
                IReadOnlyList<MongoId> bMods = bSlots is not null && bSlots.TryGetValue(slotName, out var bm) ? bm : [];
                IReadOnlyList<MongoId> aMods = aSlots is not null && aSlots.TryGetValue(slotName, out var am) ? am : [];

                if (!parentAllowed)
                {
                    bMods = bMods.Where(filter.Contains).ToArray();
                    aMods = aMods.Where(filter.Contains).ToArray();
                }

                var bSet = bMods.ToHashSet();
                var aSet = aMods.ToHashSet();
                var added = aMods.Where(id => !bSet.Contains(id)).Order().ToArray();
                var removed = bMods.Where(id => !aSet.Contains(id)).Order().ToArray();

                if (added.Length > 0 || removed.Length > 0)
                {
                    result.Add(new BotModSlotDiff(
                        ParentItemId: parentId,
                        ParentDisplayName: names.GetItemName(parentId),
                        SlotName: slotName,
                        ModItems: new MongoIdSetDiff(added, removed)));
                }
            }
        }

        return result;
    }

    private static List<ScalarFieldChange> DiffGenerationWeights(
        IReadOnlyDictionary<string, BotGenerationCategory> before,
        IReadOnlyDictionary<string, BotGenerationCategory> after)
    {
        var catKeys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            catKeys.Add(k);
        }

        var changes = new List<ScalarFieldChange>();
        foreach (var catKey in catKeys)
        {
            var inB = before.TryGetValue(catKey, out var bCat);
            var inA = after.TryGetValue(catKey, out var aCat);

            var bWeights = inB ? bCat!.Weights : EmptyStringDoubleMap;
            var aWeights = inA ? aCat!.Weights : EmptyStringDoubleMap;
            DiffStringDoubleMap($"{catKey}.weights", bWeights, aWeights, changes, IntThenOrdinalComparer.Instance);

            var bMin = inB ? bCat!.Min : null;
            var aMin = inA ? aCat!.Min : null;
            if (!NumericDiffMath.NullableFloatsEqual(bMin, aMin))
            {
                changes.Add(new ScalarFieldChange($"{catKey}.min", FormatNullableNum(bMin), FormatNullableNum(aMin)));
            }

            var bMax = inB ? bCat!.Max : null;
            var aMax = inA ? aCat!.Max : null;
            if (!NumericDiffMath.NullableFloatsEqual(bMax, aMax))
            {
                changes.Add(new ScalarFieldChange($"{catKey}.max", FormatNullableNum(bMax), FormatNullableNum(aMax)));
            }
        }

        return changes;
    }

    private static List<ScalarFieldChange> DiffSkills(
        IReadOnlyDictionary<string, BotMinMaxRange> before,
        IReadOnlyDictionary<string, BotMinMaxRange> after)
    {
        var keys = new SortedSet<string>(before.Keys, StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            keys.Add(k);
        }

        var changes = new List<ScalarFieldChange>();
        foreach (var key in keys)
        {
            before.TryGetValue(key, out var bRange);
            after.TryGetValue(key, out var aRange);
            CompareMinMaxRange($"Common.{key}", bRange, aRange, changes);
        }

        return changes;
    }

    private static void CompareMinMaxRange(
        string field,
        BotMinMaxRange? before,
        BotMinMaxRange? after,
        List<ScalarFieldChange> sink)
    {
        if (before is null && after is null)
        {
            return;
        }

        if (before is not null
            && after is not null
            && NumericDiffMath.FloatsEqual(before.Min, after.Min)
            && NumericDiffMath.FloatsEqual(before.Max, after.Max))
        {
            return;
        }

        sink.Add(new ScalarFieldChange(field, FormatMinMax(before), FormatMinMax(after)));
    }

    private static void DiffStringDoubleMap(
        string prefix,
        IReadOnlyDictionary<string, double> before,
        IReadOnlyDictionary<string, double> after,
        List<ScalarFieldChange> sink,
        IComparer<string>? keyComparer = null)
    {
        var keys = new SortedSet<string>(before.Keys, keyComparer ?? StringComparer.Ordinal);
        foreach (var k in after.Keys)
        {
            keys.Add(k);
        }

        foreach (var key in keys)
        {
            var inB = before.TryGetValue(key, out var bVal);
            var inA = after.TryGetValue(key, out var aVal);
            var label = $"{prefix}.{key}";

            if (!inB && inA)
            {
                sink.Add(new ScalarFieldChange(label, null, NumStr(aVal)));
            }
            else if (inB && !inA)
            {
                sink.Add(new ScalarFieldChange(label, NumStr(bVal), null));
            }
            else if (inB && inA && !NumericDiffMath.FloatsEqual(bVal, aVal))
            {
                sink.Add(new ScalarFieldChange(label, NumStr(bVal), NumStr(aVal)));
            }
        }
    }

    private static bool BotMatchesFilter(BotTypeData bot, TemplateSubtreeFilter filter) =>
        PoolMapMatchesFilter(bot.Inventory.Equipment, filter)
        || PoolMapMatchesFilter(bot.Inventory.Ammo, filter)
        || PoolMapMatchesFilter(bot.Inventory.Items, filter)
        || bot.Inventory.Mods.Any(kvp =>
            filter.Contains(kvp.Key) || kvp.Value.Values.Any(list => list.Any(filter.Contains)))
        || bot.Generation.Values.Any(cat => cat.Whitelist.Keys.Any(filter.Contains));

    private static bool PoolMapMatchesFilter(
        IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, double>> map,
        TemplateSubtreeFilter filter) =>
        map.Values.Any(pool => pool.Keys.Any(filter.Contains));

    private static readonly SortedDictionary<string, double> EmptyStringDoubleMap = new(StringComparer.Ordinal);

    private static string? FormatMinMax(BotMinMaxRange? range) =>
        range is null ? null : $"{NumStr(range.Min)}..{NumStr(range.Max)}";

    private static string? FormatNullableNum(double? val) =>
        val is { } v ? NumStr(v) : null;

    private static string IntStr(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NumStr(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private sealed class IntThenOrdinalComparer : IComparer<string>
    {
        public static IntThenOrdinalComparer Instance { get; } = new();

        public int Compare(string? x, string? y)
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

            var xIsInt = int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var xi);
            var yIsInt = int.TryParse(y, NumberStyles.Integer, CultureInfo.InvariantCulture, out var yi);

            if (xIsInt != yIsInt)
            {
                return xIsInt ? -1 : 1;
            }

            if (xIsInt)
            {
                var numCmp = xi.CompareTo(yi);
                if (numCmp != 0)
                {
                    return numCmp;
                }
            }

            return string.CompareOrdinal(x, y);
        }
    }
}
