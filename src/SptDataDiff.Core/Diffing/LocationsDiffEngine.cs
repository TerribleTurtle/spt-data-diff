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
        var baseDiff = DiffBase(before.Base, after.Base, filter, names);
        var staticLootDiff = DiffStaticLoot(before.StaticLoot, after.StaticLoot, filter, names, options.MinLootPct);
        var staticAmmoDiff = DiffStaticAmmo(before.StaticAmmo, after.StaticAmmo, filter, names, options.MinLootPct);
        var looseLootDiff = DiffLooseLoot(before.LooseLoot, after.LooseLoot, filter, names, options.MinLootPct);
        var staticContainersDiff = DiffStaticContainers(before.StaticContainers, after.StaticContainers, filter, names, options.MinLootPct);
        var bossSpawnsDiff = !filter.IsActive ? DiffBossSpawns(before.BossSpawns, after.BossSpawns) : null;
        var extractsDiff = DiffExtracts(before.Extracts, after.Extracts, filter, names);

        return new LocationModification(
            MapKey: after.MapKey,
            DisplayName: names.GetLocationName(after.MapKey),
            Base: baseDiff.HasChanges ? baseDiff : null,
            StaticLoot: staticLootDiff.HasChanges ? staticLootDiff : null,
            StaticAmmo: staticAmmoDiff.HasChanges ? staticAmmoDiff : null,
            LooseLoot: looseLootDiff.HasChanges ? looseLootDiff : null,
            StaticContainers: staticContainersDiff.HasChanges ? staticContainersDiff : null,
            BossSpawns: bossSpawnsDiff is { HasChanges: true } ? bossSpawnsDiff : null,
            Extracts: extractsDiff.HasChanges ? extractsDiff : null);
    }

    private static LocationBaseDiff DiffBase(
        LocationBase before,
        LocationBase after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var scalars = new List<ScalarFieldChange>();

        if (!filter.IsActive)
        {
            AddBoolChange(scalars, "Enabled", before.Enabled, after.Enabled);
            AddBoolChange(scalars, "LockedByQuest", before.LockedByQuest, after.LockedByQuest);
            AddBoolChange(scalars, "HiddenWhenLockedByQuest", before.HiddenWhenLockedByQuest, after.HiddenWhenLockedByQuest);

            if (!string.Equals(before.HighLevelLocationId, after.HighLevelLocationId, StringComparison.Ordinal))
            {
                scalars.Add(new ScalarFieldChange("HighLevelLocationId", before.HighLevelLocationId, after.HighLevelLocationId));
            }

            AddBoolChange(scalars, "IsSecret", before.IsSecret, after.IsSecret);
            AddBoolChange(scalars, "Locked", before.Locked, after.Locked);
            AddBoolChange(scalars, "SafeLocation", before.SafeLocation, after.SafeLocation);
            AddBoolChange(scalars, "DisabledForScav", before.DisabledForScav, after.DisabledForScav);
            AddBoolChange(scalars, "Insurance", before.Insurance, after.Insurance);
            AddBoolChange(scalars, "EnableCoop", before.EnableCoop, after.EnableCoop);

            AddNullableIntChange(scalars, "EscapeTimeLimit", before.EscapeTimeLimit, after.EscapeTimeLimit);
            AddNullableIntChange(scalars, "EscapeTimeLimitPvE", before.EscapeTimeLimitPvE, after.EscapeTimeLimitPvE);
            AddNullableIntChange(scalars, "EscapeTimeLimitCoop", before.EscapeTimeLimitCoop, after.EscapeTimeLimitCoop);
            AddNullableIntChange(scalars, "BotMax", before.BotMax, after.BotMax);
            AddNullableIntChange(scalars, "BotMaxPvE", before.BotMaxPvE, after.BotMaxPvE);
            AddNullableIntChange(scalars, "RequiredPlayerLevelMin", before.RequiredPlayerLevelMin, after.RequiredPlayerLevelMin);
            AddNullableIntChange(scalars, "RequiredPlayerLevelMax", before.RequiredPlayerLevelMax, after.RequiredPlayerLevelMax);

            AddNullableDoubleChange(scalars, "GlobalLootChanceModifier", before.GlobalLootChanceModifier, after.GlobalLootChanceModifier);
            AddNullableDoubleChange(scalars, "GlobalLootChanceModifierPvE", before.GlobalLootChanceModifierPvE, after.GlobalLootChanceModifierPvE);
            AddNullableDoubleChange(scalars, "GlobalContainerChanceModifier", before.GlobalContainerChanceModifier, after.GlobalContainerChanceModifier);

            AddBoolChange(scalars, "ForceOfflineRaidInPvE", before.ForceOfflineRaidInPvE, after.ForceOfflineRaidInPvE);
            AddBoolChange(scalars, "ForceOnlineRaidInPvE", before.ForceOnlineRaidInPvE, after.ForceOnlineRaidInPvE);
            AddBoolChange(scalars, "SavageForceOfflineRaidInPvE", before.SavageForceOfflineRaidInPvE, after.SavageForceOfflineRaidInPvE);
            AddBoolChange(scalars, "SavageForceOnlineRaidInPvE", before.SavageForceOnlineRaidInPvE, after.SavageForceOnlineRaidInPvE);
        }

        var accessKeys = DiffMongoIdSets(before.AccessKeys, after.AccessKeys, filter);
        var accessKeysPvE = DiffMongoIdSets(before.AccessKeysPvE, after.AccessKeysPvE, filter);
        var accessRequirements = DiffAccessRequirements(before.AccessRequirements, after.AccessRequirements, filter, names);

        return new LocationBaseDiff(scalars, accessKeys, accessKeysPvE, accessRequirements);
    }

    private static void AddBoolChange(List<ScalarFieldChange> scalars, string field, bool before, bool after)
    {
        if (before != after)
        {
            scalars.Add(new ScalarFieldChange(field, FormatBool(before), FormatBool(after)));
        }
    }

    private static void AddNullableIntChange(List<ScalarFieldChange> scalars, string field, int? before, int? after)
    {
        if (before != after)
        {
            scalars.Add(new ScalarFieldChange(field, FormatNullableInt(before), FormatNullableInt(after)));
        }
    }

    private static void AddNullableDoubleChange(List<ScalarFieldChange> scalars, string field, double? before, double? after)
    {
        if (!NumericDiffMath.NullableFloatsEqual(before, after))
        {
            scalars.Add(new ScalarFieldChange(field, FormatNullableDouble(before), FormatNullableDouble(after)));
        }
    }

    private static List<AccessRequirementModeDiff> DiffAccessRequirements(
        IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, int>> beforeModes,
        IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, int>> afterModes,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var modes = new SortedSet<string>(beforeModes.Keys, StringComparer.Ordinal);
        foreach (var mode in afterModes.Keys)
        {
            modes.Add(mode);
        }

        var result = new List<AccessRequirementModeDiff>();
        foreach (var mode in modes)
        {
            var bItems = beforeModes.TryGetValue(mode, out var bDict) ? bDict : null;
            var aItems = afterModes.TryGetValue(mode, out var aDict) ? aDict : null;

            var itemIds = new SortedSet<MongoId>();
            if (bItems is not null)
            {
                foreach (var (id, cnt) in bItems)
                {
                    if (cnt > 0 && filter.Contains(id))
                    {
                        itemIds.Add(id);
                    }
                }
            }

            if (aItems is not null)
            {
                foreach (var (id, cnt) in aItems)
                {
                    if (cnt > 0 && filter.Contains(id))
                    {
                        itemIds.Add(id);
                    }
                }
            }

            var added = new List<AccessRequirementItemEntry>();
            var removed = new List<AccessRequirementItemEntry>();
            var modified = new List<AccessRequirementItemModification>();

            foreach (var itemId in itemIds)
            {
                var bCount = bItems is not null && bItems.TryGetValue(itemId, out var bc) && bc > 0 ? bc : 0;
                var aCount = aItems is not null && aItems.TryGetValue(itemId, out var ac) && ac > 0 ? ac : 0;

                if (bCount == 0 && aCount > 0)
                {
                    added.Add(new AccessRequirementItemEntry(itemId, names.GetItemName(itemId), aCount));
                }
                else if (bCount > 0 && aCount == 0)
                {
                    removed.Add(new AccessRequirementItemEntry(itemId, names.GetItemName(itemId), bCount));
                }
                else if (bCount != aCount)
                {
                    modified.Add(new AccessRequirementItemModification(itemId, names.GetItemName(itemId), bCount, aCount));
                }
            }

            var modeDiff = new AccessRequirementModeDiff(mode, added, removed, modified);
            if (modeDiff.HasChanges)
            {
                result.Add(modeDiff);
            }
        }

        return result;
    }

    private static BossSpawnsDiff DiffBossSpawns(
        IReadOnlyList<BossSpawnEntry> beforeList,
        IReadOnlyList<BossSpawnEntry> afterList)
    {
        var distinct = new List<BossSpawnEntry>();
        var bCounts = CountBossSpawnMultiset(beforeList, distinct);
        var aCounts = CountBossSpawnMultiset(afterList, distinct);

        distinct.Sort(BossSpawnEntryComparer.Instance);

        var unmatchedBefore = new List<BossSpawnEntry>();
        var unmatchedAfter = new List<BossSpawnEntry>();

        foreach (var spawn in distinct)
        {
            var bCnt = GetBossSpawnCount(bCounts, spawn);
            var aCnt = GetBossSpawnCount(aCounts, spawn);
            if (bCnt > aCnt)
            {
                for (var i = 0; i < bCnt - aCnt; i++)
                {
                    unmatchedBefore.Add(spawn);
                }
            }
            else if (aCnt > bCnt)
            {
                for (var i = 0; i < aCnt - bCnt; i++)
                {
                    unmatchedAfter.Add(spawn);
                }
            }
        }

        var beforeByKey = new Dictionary<(string BossName, string BossZone, string TriggerId), List<int>>();
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            var s = unmatchedBefore[bi];
            var key = (s.BossName, s.BossZone, s.TriggerId);
            if (!beforeByKey.TryGetValue(key, out var list))
            {
                list = [];
                beforeByKey[key] = list;
            }

            list.Add(bi);
        }

        var afterByKey = new Dictionary<(string BossName, string BossZone, string TriggerId), List<int>>();
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            var s = unmatchedAfter[ai];
            var key = (s.BossName, s.BossZone, s.TriggerId);
            if (!afterByKey.TryGetValue(key, out var list))
            {
                list = [];
                afterByKey[key] = list;
            }

            list.Add(ai);
        }

        var pairedBefore = new bool[unmatchedBefore.Count];
        var pairedAfter = new bool[unmatchedAfter.Count];
        var modified = new List<BossSpawnModification>();

        var orderedKeys = beforeByKey.Keys
            .OrderBy(static k => k.BossName, StringComparer.Ordinal)
            .ThenBy(static k => k.BossZone, StringComparer.Ordinal)
            .ThenBy(static k => k.TriggerId, StringComparer.Ordinal)
            .ToArray();

        foreach (var key in orderedKeys)
        {
            var bIndices = beforeByKey[key];
            if (bIndices.Count == 1
                && afterByKey.TryGetValue(key, out var aIndices)
                && aIndices.Count == 1)
            {
                pairedBefore[bIndices[0]] = true;
                pairedAfter[aIndices[0]] = true;
                modified.Add(new BossSpawnModification(unmatchedBefore[bIndices[0]], unmatchedAfter[aIndices[0]]));
            }
        }

        var removed = new List<BossSpawnEntry>();
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            if (!pairedBefore[bi])
            {
                removed.Add(unmatchedBefore[bi]);
            }
        }

        var added = new List<BossSpawnEntry>();
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            if (!pairedAfter[ai])
            {
                added.Add(unmatchedAfter[ai]);
            }
        }

        added.Sort(BossSpawnEntryComparer.Instance);
        removed.Sort(BossSpawnEntryComparer.Instance);
        return new BossSpawnsDiff(added, removed, modified);
    }

    private static List<(BossSpawnEntry Spawn, int Count)> CountBossSpawnMultiset(
        IReadOnlyList<BossSpawnEntry> spawns,
        List<BossSpawnEntry> distinctAccumulator)
    {
        var counts = new List<(BossSpawnEntry Spawn, int Count)>();
        foreach (var raw in spawns)
        {
            var canonical = CanonicalizeBossSpawn(raw);
            var idx = counts.FindIndex(x => BossSpawnsSemanticallyEqual(x.Spawn, canonical));
            if (idx >= 0)
            {
                counts[idx] = (counts[idx].Spawn, counts[idx].Count + 1);
            }
            else
            {
                counts.Add((canonical, 1));
                if (!distinctAccumulator.Any(d => BossSpawnsSemanticallyEqual(d, canonical)))
                {
                    distinctAccumulator.Add(canonical);
                }
            }
        }

        return counts;
    }

    private static int GetBossSpawnCount(List<(BossSpawnEntry Spawn, int Count)> counts, BossSpawnEntry target)
    {
        foreach (var (spawn, count) in counts)
        {
            if (BossSpawnsSemanticallyEqual(spawn, target))
            {
                return count;
            }
        }

        return 0;
    }

    private static BossSpawnEntry CanonicalizeBossSpawn(BossSpawnEntry spawn)
    {
        var sortedModes = spawn.SpawnModes
            .Where(static m => !string.IsNullOrWhiteSpace(m))
            .Select(static m => m.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var sortedSupports = spawn.Supports
            .Select(static s => new BossSupportEntry(
                s.BossEscortType,
                s.BossEscortDifficult
                    .Where(static d => !string.IsNullOrWhiteSpace(d))
                    .Select(static d => d.Trim())
                    .Order(StringComparer.Ordinal)
                    .ToArray(),
                s.BossEscortAmount))
            .OrderBy(static s => s, BossSupportEntryComparer.Instance)
            .ToArray();

        return spawn with
        {
            BossChance = LoaderJsonHelpers.RoundCanonical(spawn.BossChance),
            Time = LoaderJsonHelpers.RoundCanonical(spawn.Time),
            Delay = LoaderJsonHelpers.RoundCanonical(spawn.Delay),
            SpawnModes = sortedModes,
            Supports = sortedSupports,
        };
    }

    private static bool BossSpawnsSemanticallyEqual(BossSpawnEntry a, BossSpawnEntry b)
    {
        if (!string.Equals(a.BossName, b.BossName, StringComparison.Ordinal)
            || !NumericDiffMath.FloatsEqual(a.BossChance, b.BossChance)
            || !string.Equals(a.BossDifficult, b.BossDifficult, StringComparison.Ordinal)
            || !string.Equals(a.BossEscortType, b.BossEscortType, StringComparison.Ordinal)
            || !string.Equals(a.BossEscortDifficult, b.BossEscortDifficult, StringComparison.Ordinal)
            || !string.Equals(a.BossEscortAmount, b.BossEscortAmount, StringComparison.Ordinal)
            || !string.Equals(a.BossZone, b.BossZone, StringComparison.Ordinal)
            || !NumericDiffMath.FloatsEqual(a.Time, b.Time)
            || !NumericDiffMath.FloatsEqual(a.Delay, b.Delay)
            || a.ForceSpawn != b.ForceSpawn
            || a.IgnoreMaxBots != b.IgnoreMaxBots
            || a.RandomTimeSpawn != b.RandomTimeSpawn
            || a.DependKarma != b.DependKarma
            || a.DependKarmaPvE != b.DependKarmaPvE
            || !string.Equals(a.TriggerId, b.TriggerId, StringComparison.Ordinal)
            || !string.Equals(a.TriggerName, b.TriggerName, StringComparison.Ordinal)
            || !a.SpawnModes.SequenceEqual(b.SpawnModes, StringComparer.Ordinal)
            || a.Supports.Count != b.Supports.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Supports.Count; i++)
        {
            var sa = a.Supports[i];
            var sb = b.Supports[i];
            if (!string.Equals(sa.BossEscortType, sb.BossEscortType, StringComparison.Ordinal)
                || !string.Equals(sa.BossEscortAmount, sb.BossEscortAmount, StringComparison.Ordinal)
                || !sa.BossEscortDifficult.SequenceEqual(sb.BossEscortDifficult, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static LocationExtractsDiff DiffExtracts(
        LocationExtractsSummary before,
        LocationExtractsSummary after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names) =>
        new(
            Exits: DiffExitList(before.Exits, after.Exits, filter, names),
            SecretExits: DiffSecretExitList(before.SecretExits, after.SecretExits, filter, names),
            AllExtracts: DiffExitList(before.AllExtracts, after.AllExtracts, filter, names));

    private static LocationExitListDiff DiffExitList(
        IReadOnlyList<LocationExitEntry> beforeList,
        IReadOnlyList<LocationExitEntry> afterList,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var bFiltered = FilterExits(beforeList, filter);
        var aFiltered = FilterExits(afterList, filter);

        var distinct = new List<LocationExitEntry>();
        var bCounts = CountExitMultiset(bFiltered, distinct);
        var aCounts = CountExitMultiset(aFiltered, distinct);
        distinct.Sort(LocationExitEntryComparer.Instance);

        var unmatchedBefore = new List<LocationExitEntry>();
        var unmatchedAfter = new List<LocationExitEntry>();

        foreach (var exit in distinct)
        {
            var bCnt = GetExitCount(bCounts, exit);
            var aCnt = GetExitCount(aCounts, exit);
            if (bCnt > aCnt)
            {
                for (var i = 0; i < bCnt - aCnt; i++)
                {
                    unmatchedBefore.Add(exit);
                }
            }
            else if (aCnt > bCnt)
            {
                for (var i = 0; i < aCnt - bCnt; i++)
                {
                    unmatchedAfter.Add(exit);
                }
            }
        }

        var pairedBefore = new bool[unmatchedBefore.Count];
        var pairedAfter = new bool[unmatchedAfter.Count];
        var modified = new List<LocationExitModification>();

        PairUnmatchedExits(
            unmatchedBefore,
            unmatchedAfter,
            pairedBefore,
            pairedAfter,
            modified,
            names,
            static e => $"{e.Name}|{e.Side ?? string.Empty}|{e.SptName ?? string.Empty}|{e.EntryPoints}");
        PairUnmatchedExits(
            unmatchedBefore,
            unmatchedAfter,
            pairedBefore,
            pairedAfter,
            modified,
            names,
            static e => $"{e.Name}|{e.Side ?? string.Empty}");

        modified.Sort(static (x, y) =>
        {
            var c = string.CompareOrdinal(x.Before.Name, y.Before.Name);
            if (c != 0)
            {
                return c;
            }

            c = string.CompareOrdinal(x.Before.Side, y.Before.Side);
            if (c != 0)
            {
                return c;
            }

            var xSpt = string.Equals(x.Before.SptName, x.After.SptName, StringComparison.Ordinal) ? x.Before.SptName : null;
            var ySpt = string.Equals(y.Before.SptName, y.After.SptName, StringComparison.Ordinal) ? y.Before.SptName : null;
            c = string.CompareOrdinal(xSpt, ySpt);
            if (c != 0)
            {
                return c;
            }

            var xEp = string.Equals(x.Before.EntryPoints, x.After.EntryPoints, StringComparison.Ordinal) ? x.Before.EntryPoints : null;
            var yEp = string.Equals(y.Before.EntryPoints, y.After.EntryPoints, StringComparison.Ordinal) ? y.Before.EntryPoints : null;
            return string.CompareOrdinal(xEp, yEp);
        });

        var removed = new List<LocationExitDiffEntry>();
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            if (!pairedBefore[bi])
            {
                var e = unmatchedBefore[bi];
                removed.Add(new LocationExitDiffEntry(e, ResolveOptionalItemName(e.RequiredItemId, names)));
            }
        }

        var added = new List<LocationExitDiffEntry>();
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            if (!pairedAfter[ai])
            {
                var e = unmatchedAfter[ai];
                added.Add(new LocationExitDiffEntry(e, ResolveOptionalItemName(e.RequiredItemId, names)));
            }
        }

        return new LocationExitListDiff(added, removed, modified);
    }

    private static void PairUnmatchedExits(
        List<LocationExitEntry> unmatchedBefore,
        List<LocationExitEntry> unmatchedAfter,
        bool[] pairedBefore,
        bool[] pairedAfter,
        List<LocationExitModification> modified,
        DiffNameResolver names,
        Func<LocationExitEntry, string> keySelector)
    {
        var beforeByKey = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            if (pairedBefore[bi])
            {
                continue;
            }

            var key = keySelector(unmatchedBefore[bi]);
            if (!beforeByKey.TryGetValue(key, out var list))
            {
                list = [];
                beforeByKey[key] = list;
            }

            list.Add(bi);
        }

        var afterByKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            if (pairedAfter[ai])
            {
                continue;
            }

            var key = keySelector(unmatchedAfter[ai]);
            if (!afterByKey.TryGetValue(key, out var list))
            {
                list = [];
                afterByKey[key] = list;
            }

            list.Add(ai);
        }

        foreach (var (key, bIndices) in beforeByKey)
        {
            if (bIndices.Count == 1
                && afterByKey.TryGetValue(key, out var aIndices)
                && aIndices.Count == 1)
            {
                var bi = bIndices[0];
                var ai = aIndices[0];
                pairedBefore[bi] = true;
                pairedAfter[ai] = true;
                var bExit = unmatchedBefore[bi];
                var aExit = unmatchedAfter[ai];
                modified.Add(new LocationExitModification(
                    bExit,
                    aExit,
                    ResolveOptionalItemName(bExit.RequiredItemId, names),
                    ResolveOptionalItemName(aExit.RequiredItemId, names)));
            }
        }
    }

    private static List<LocationExitEntry> FilterExits(
        IReadOnlyList<LocationExitEntry> exits,
        TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. exits];
        }

        var result = new List<LocationExitEntry>();
        foreach (var e in exits)
        {
            if (e.RequiredItemId is { } id && filter.Contains(id))
            {
                result.Add(e);
            }
        }

        return result;
    }

    private static List<(LocationExitEntry Exit, int Count)> CountExitMultiset(
        List<LocationExitEntry> exits,
        List<LocationExitEntry> distinctAccumulator)
    {
        var counts = new List<(LocationExitEntry Exit, int Count)>();
        foreach (var raw in exits)
        {
            var canonical = CanonicalizeExit(raw);
            var idx = counts.FindIndex(x => ExitsSemanticallyEqual(x.Exit, canonical));
            if (idx >= 0)
            {
                counts[idx] = (counts[idx].Exit, counts[idx].Count + 1);
            }
            else
            {
                counts.Add((canonical, 1));
                if (!distinctAccumulator.Any(d => ExitsSemanticallyEqual(d, canonical)))
                {
                    distinctAccumulator.Add(canonical);
                }
            }
        }

        return counts;
    }

    private static int GetExitCount(List<(LocationExitEntry Exit, int Count)> counts, LocationExitEntry target)
    {
        foreach (var (exit, count) in counts)
        {
            if (ExitsSemanticallyEqual(exit, target))
            {
                return count;
            }
        }

        return 0;
    }

    private static LocationExitEntry CanonicalizeExit(LocationExitEntry e) =>
        e with
        {
            Side = LocationReader.NormalizeBlankToNull(e.Side),
            SptName = LocationReader.NormalizeBlankToNull(e.SptName),
            Chance = LoaderJsonHelpers.RoundCanonical(e.Chance),
            ChancePvE = LocationReader.RoundNullableCanonical(e.ChancePvE),
            MinTime = LoaderJsonHelpers.RoundCanonical(e.MinTime),
            MinTimePvE = LocationReader.RoundNullableCanonical(e.MinTimePvE),
            MaxTime = LoaderJsonHelpers.RoundCanonical(e.MaxTime),
            MaxTimePvE = LocationReader.RoundNullableCanonical(e.MaxTimePvE),
            ExfiltrationTime = LoaderJsonHelpers.RoundCanonical(e.ExfiltrationTime),
            ExfiltrationTimePvE = LocationReader.RoundNullableCanonical(e.ExfiltrationTimePvE),
            RequiredSlot = LocationReader.NormalizeBlankToNull(e.RequiredSlot),
        };

    private static bool ExitsSemanticallyEqual(LocationExitEntry a, LocationExitEntry b) =>
        string.Equals(a.Name, b.Name, StringComparison.Ordinal)
        && string.Equals(a.Side, b.Side, StringComparison.Ordinal)
        && string.Equals(a.SptName, b.SptName, StringComparison.Ordinal)
        && string.Equals(a.EntryPoints, b.EntryPoints, StringComparison.Ordinal)
        && NumericDiffMath.FloatsEqual(a.Chance, b.Chance)
        && NumericDiffMath.NullableFloatsEqual(a.ChancePvE, b.ChancePvE)
        && NumericDiffMath.FloatsEqual(a.MinTime, b.MinTime)
        && NumericDiffMath.NullableFloatsEqual(a.MinTimePvE, b.MinTimePvE)
        && NumericDiffMath.FloatsEqual(a.MaxTime, b.MaxTime)
        && NumericDiffMath.NullableFloatsEqual(a.MaxTimePvE, b.MaxTimePvE)
        && a.PlayersCount == b.PlayersCount
        && a.PlayersCountPvE == b.PlayersCountPvE
        && NumericDiffMath.FloatsEqual(a.ExfiltrationTime, b.ExfiltrationTime)
        && NumericDiffMath.NullableFloatsEqual(a.ExfiltrationTimePvE, b.ExfiltrationTimePvE)
        && string.Equals(a.ExfiltrationType, b.ExfiltrationType, StringComparison.Ordinal)
        && string.Equals(a.PassageRequirement, b.PassageRequirement, StringComparison.Ordinal)
        && string.Equals(a.RequirementTip, b.RequirementTip, StringComparison.Ordinal)
        && a.RequiredItemId == b.RequiredItemId
        && a.Count == b.Count
        && a.CountPvE == b.CountPvE
        && string.Equals(a.RequiredSlot, b.RequiredSlot, StringComparison.Ordinal)
        && a.EventAvailable == b.EventAvailable;

    private static SecretExitListDiff DiffSecretExitList(
        IReadOnlyList<SecretExitEntry> beforeList,
        IReadOnlyList<SecretExitEntry> afterList,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        var bFiltered = FilterSecretExits(beforeList, filter);
        var aFiltered = FilterSecretExits(afterList, filter);

        var distinct = new List<SecretExitEntry>();
        var bCounts = CountSecretExitMultiset(bFiltered, distinct);
        var aCounts = CountSecretExitMultiset(aFiltered, distinct);
        distinct.Sort(SecretExitEntryComparer.Instance);

        var unmatchedBefore = new List<SecretExitEntry>();
        var unmatchedAfter = new List<SecretExitEntry>();

        foreach (var exit in distinct)
        {
            var bCnt = GetSecretExitCount(bCounts, exit);
            var aCnt = GetSecretExitCount(aCounts, exit);
            if (bCnt > aCnt)
            {
                for (var i = 0; i < bCnt - aCnt; i++)
                {
                    unmatchedBefore.Add(exit);
                }
            }
            else if (aCnt > bCnt)
            {
                for (var i = 0; i < aCnt - bCnt; i++)
                {
                    unmatchedAfter.Add(exit);
                }
            }
        }

        var beforeByName = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            var name = unmatchedBefore[bi].Name;
            if (!beforeByName.TryGetValue(name, out var list))
            {
                list = [];
                beforeByName[name] = list;
            }

            list.Add(bi);
        }

        var afterByName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            var name = unmatchedAfter[ai].Name;
            if (!afterByName.TryGetValue(name, out var list))
            {
                list = [];
                afterByName[name] = list;
            }

            list.Add(ai);
        }

        var pairedBefore = new bool[unmatchedBefore.Count];
        var pairedAfter = new bool[unmatchedAfter.Count];
        var modified = new List<SecretExitModification>();

        foreach (var (name, bIndices) in beforeByName)
        {
            if (bIndices.Count == 1
                && afterByName.TryGetValue(name, out var aIndices)
                && aIndices.Count == 1)
            {
                var bi = bIndices[0];
                var ai = aIndices[0];
                pairedBefore[bi] = true;
                pairedAfter[ai] = true;
                var bSec = unmatchedBefore[bi];
                var aSec = unmatchedAfter[ai];
                modified.Add(new SecretExitModification(
                    bSec,
                    aSec,
                    ResolveOptionalItemName(bSec.ItemId, names),
                    ResolveOptionalItemName(aSec.ItemId, names)));
            }
        }

        var removed = new List<SecretExitDiffEntry>();
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            if (!pairedBefore[bi])
            {
                var s = unmatchedBefore[bi];
                removed.Add(new SecretExitDiffEntry(s, ResolveOptionalItemName(s.ItemId, names)));
            }
        }

        var added = new List<SecretExitDiffEntry>();
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            if (!pairedAfter[ai])
            {
                var s = unmatchedAfter[ai];
                added.Add(new SecretExitDiffEntry(s, ResolveOptionalItemName(s.ItemId, names)));
            }
        }

        return new SecretExitListDiff(added, removed, modified);
    }

    private static List<SecretExitEntry> FilterSecretExits(
        IReadOnlyList<SecretExitEntry> exits,
        TemplateSubtreeFilter filter)
    {
        if (!filter.IsActive)
        {
            return [.. exits];
        }

        var result = new List<SecretExitEntry>();
        foreach (var s in exits)
        {
            if (s.ItemId is { } id && filter.Contains(id))
            {
                result.Add(s);
            }
        }

        return result;
    }

    private static List<(SecretExitEntry Exit, int Count)> CountSecretExitMultiset(
        List<SecretExitEntry> exits,
        List<SecretExitEntry> distinctAccumulator)
    {
        var counts = new List<(SecretExitEntry Exit, int Count)>();
        foreach (var raw in exits)
        {
            var canonical = raw with
            {
                ExfiltrationTime = LoaderJsonHelpers.RoundCanonical(raw.ExfiltrationTime),
                ExfiltrationTimePvE = LocationReader.RoundNullableCanonical(raw.ExfiltrationTimePvE),
            };
            var idx = counts.FindIndex(x => SecretExitsSemanticallyEqual(x.Exit, canonical));
            if (idx >= 0)
            {
                counts[idx] = (counts[idx].Exit, counts[idx].Count + 1);
            }
            else
            {
                counts.Add((canonical, 1));
                if (!distinctAccumulator.Any(d => SecretExitsSemanticallyEqual(d, canonical)))
                {
                    distinctAccumulator.Add(canonical);
                }
            }
        }

        return counts;
    }

    private static int GetSecretExitCount(List<(SecretExitEntry Exit, int Count)> counts, SecretExitEntry target)
    {
        foreach (var (exit, count) in counts)
        {
            if (SecretExitsSemanticallyEqual(exit, target))
            {
                return count;
            }
        }

        return 0;
    }

    private static bool SecretExitsSemanticallyEqual(SecretExitEntry a, SecretExitEntry b) =>
        string.Equals(a.Name, b.Name, StringComparison.Ordinal)
        && a.ItemId == b.ItemId
        && a.EligibleForPmc == b.EligibleForPmc
        && a.EligibleForScav == b.EligibleForScav
        && NumericDiffMath.FloatsEqual(a.ExfiltrationTime, b.ExfiltrationTime)
        && NumericDiffMath.NullableFloatsEqual(a.ExfiltrationTimePvE, b.ExfiltrationTimePvE)
        && a.EventAvailable == b.EventAvailable;

    private static string? ResolveOptionalItemName(MongoId? itemId, DiffNameResolver names) =>
        itemId is { } id ? names.GetItemName(id) : null;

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

        foreach (var modeItems in loc.Base.AccessRequirements.Values)
        {
            if (modeItems.Keys.Any(filter.Contains))
            {
                return true;
            }
        }

        if (loc.Extracts.Exits.Any(e => e.RequiredItemId is { } id && filter.Contains(id))
            || loc.Extracts.SecretExits.Any(s => s.ItemId is { } id && filter.Contains(id))
            || loc.Extracts.AllExtracts.Any(e => e.RequiredItemId is { } id && filter.Contains(id)))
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

    private static string? FormatNullableInt(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture);

    private static string? FormatNullableDouble(double? value) =>
        value?.ToString("G", CultureInfo.InvariantCulture);
}
