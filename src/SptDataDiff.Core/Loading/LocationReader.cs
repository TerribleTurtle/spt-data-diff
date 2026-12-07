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
            var (locBase, bossSpawns, extracts) = ReadBaseAndMetadata(basePath, mapDir, mapKey);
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
                StaticContainers: staticContainers,
                BossSpawns: bossSpawns,
                Extracts: extracts);
        }

        return result;
    }

    private static (
        LocationBase Base,
        List<BossSpawnEntry> BossSpawns,
        LocationExtractsSummary Extracts) ReadBaseAndMetadata(
        string basePath,
        string mapDir,
        string mapKey)
    {
        using var doc = LoaderJsonHelpers.ParseFile(basePath);
        var root = doc.RootElement;

        var baseId = LoaderJsonHelpers.ReadOptionalString(root, "_Id")
            ?? LoaderJsonHelpers.ReadOptionalString(root, "_id")
            ?? string.Empty;
        var id = LoaderJsonHelpers.ReadOptionalString(root, "Id", caseInsensitive: true) ?? mapKey;
        var rawName = LoaderJsonHelpers.ReadOptionalString(root, "Name", caseInsensitive: true) ?? string.Empty;
        var enabled = LoaderJsonHelpers.ReadOptionalBool(root, "Enabled", caseInsensitive: true) ?? false;
        var lockedByQuest = LoaderJsonHelpers.ReadOptionalBool(root, "LockedByQuest", caseInsensitive: true) ?? false;
        var hiddenWhenLockedByQuest = LoaderJsonHelpers.ReadOptionalBool(root, "HiddenWhenLockedByQuest", caseInsensitive: true) ?? false;
        var highLevelLocationId = NormalizeBlankToNull(
            LoaderJsonHelpers.ReadOptionalString(root, "HighLevelLocationId", caseInsensitive: true));
        var isSecret = LoaderJsonHelpers.ReadOptionalBool(root, "IsSecret", caseInsensitive: true) ?? false;
        var locked = LoaderJsonHelpers.ReadOptionalBool(root, "Locked", caseInsensitive: true) ?? false;
        var safeLocation = LoaderJsonHelpers.ReadOptionalBool(root, "SafeLocation", caseInsensitive: true) ?? false;
        var disabledForScav = LoaderJsonHelpers.ReadOptionalBool(root, "DisabledForScav", caseInsensitive: true) ?? false;
        var insurance = LoaderJsonHelpers.ReadOptionalBool(root, "Insurance", caseInsensitive: true) ?? false;
        var enableCoop = LoaderJsonHelpers.ReadOptionalBool(root, "EnableCoop", caseInsensitive: true) ?? false;

        var escapeTimeLimit = ReadOptionalIntAllowBlankString(root, "EscapeTimeLimit");
        var escapeTimeLimitPvE = ReadOptionalIntAllowBlankString(root, "EscapeTimeLimitPvE");
        var escapeTimeLimitCoop = ReadOptionalIntAllowBlankString(root, "EscapeTimeLimitCoop");
        var botMax = ReadOptionalIntAllowBlankString(root, "BotMax");
        var botMaxPvE = ReadOptionalIntAllowBlankString(root, "BotMaxPvE");
        var reqLevelMin = ReadOptionalIntAllowBlankString(root, "RequiredPlayerLevelMin");
        var reqLevelMax = ReadOptionalIntAllowBlankString(root, "RequiredPlayerLevelMax");

        var globalMod = RoundNullableCanonical(
            LoaderJsonHelpers.ReadOptionalDoubleAllowString(root, "GlobalLootChanceModifier", caseInsensitive: true));
        var globalModPvE = RoundNullableCanonical(
            LoaderJsonHelpers.ReadOptionalDoubleAllowString(root, "GlobalLootChanceModifierPvE", caseInsensitive: true));
        var globalContainerMod = RoundNullableCanonical(
            LoaderJsonHelpers.ReadOptionalDoubleAllowString(root, "GlobalContainerChanceModifier", caseInsensitive: true));

        var forceOfflinePvE = LoaderJsonHelpers.ReadOptionalBool(root, "ForceOfflineRaidInPvE", caseInsensitive: true) ?? false;
        var forceOnlinePvE = LoaderJsonHelpers.ReadOptionalBool(root, "ForceOnlineRaidInPvE", caseInsensitive: true) ?? false;
        var savageForceOfflinePvE = LoaderJsonHelpers.ReadOptionalBool(root, "SavageForceOfflineRaidInPvE", caseInsensitive: true) ?? false;
        var savageForceOnlinePvE = LoaderJsonHelpers.ReadOptionalBool(root, "SavageForceOnlineRaidInPvE", caseInsensitive: true) ?? false;

        var accessKeys = LoaderJsonHelpers.ReadSortedMongoIdSet(root, "AccessKeys", caseInsensitive: true);
        var accessKeysPvE = LoaderJsonHelpers.ReadSortedMongoIdSet(root, "AccessKeysPvE", caseInsensitive: true);
        var accessRequirements = ReadAccessRequirements(root);

        var locBase = new LocationBase(
            BaseId: baseId,
            Id: id,
            RawName: rawName,
            Enabled: enabled,
            LockedByQuest: lockedByQuest,
            HiddenWhenLockedByQuest: hiddenWhenLockedByQuest,
            HighLevelLocationId: highLevelLocationId,
            IsSecret: isSecret,
            Locked: locked,
            SafeLocation: safeLocation,
            DisabledForScav: disabledForScav,
            Insurance: insurance,
            EnableCoop: enableCoop,
            EscapeTimeLimit: escapeTimeLimit,
            EscapeTimeLimitPvE: escapeTimeLimitPvE,
            EscapeTimeLimitCoop: escapeTimeLimitCoop,
            BotMax: botMax,
            BotMaxPvE: botMaxPvE,
            RequiredPlayerLevelMin: reqLevelMin,
            RequiredPlayerLevelMax: reqLevelMax,
            GlobalLootChanceModifier: globalMod,
            GlobalLootChanceModifierPvE: globalModPvE,
            GlobalContainerChanceModifier: globalContainerMod,
            ForceOfflineRaidInPvE: forceOfflinePvE,
            ForceOnlineRaidInPvE: forceOnlinePvE,
            SavageForceOfflineRaidInPvE: savageForceOfflinePvE,
            SavageForceOnlineRaidInPvE: savageForceOnlinePvE,
            AccessKeys: accessKeys,
            AccessKeysPvE: accessKeysPvE,
            AccessRequirements: accessRequirements);

        var bossSpawns = ReadBossSpawns(root);
        var extracts = ReadExtracts(root, mapDir);

        return (locBase, bossSpawns, extracts);
    }

    internal static string? NormalizeBlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static double? RoundNullableCanonical(double? value) =>
        value is { } v ? LoaderJsonHelpers.RoundCanonical(v) : null;

    private static int? ReadOptionalIntAllowBlankString(JsonElement obj, string name)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, name, out var el)
            || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(el.GetString()))
        {
            return null;
        }

        return LoaderJsonHelpers.ParseWholeIntElement(el, name);
    }

    private static SortedDictionary<string, IReadOnlyDictionary<MongoId, int>> ReadAccessRequirements(JsonElement root)
    {
        var result = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal);
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "access", out var accessObj)
            || accessObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var modeProp in accessObj.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(modeProp.Name) || modeProp.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var modeItems = new SortedDictionary<MongoId, int>();
            foreach (var itemProp in modeProp.Value.EnumerateObject())
            {
                if (!MongoId.TryParse(itemProp.Name.AsSpan().Trim(), out var itemId))
                {
                    continue;
                }

                int count;
                if (itemProp.Value.ValueKind == JsonValueKind.Object)
                {
                    count = ReadOptionalIntAllowBlankString(itemProp.Value, "count") ?? 1;
                }
                else if (itemProp.Value.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                {
                    if (itemProp.Value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(itemProp.Value.GetString()))
                    {
                        continue;
                    }

                    count = LoaderJsonHelpers.ParseWholeIntElement(itemProp.Value, itemProp.Name);
                }
                else
                {
                    continue;
                }

                if (count > 0)
                {
                    modeItems[itemId] = count;
                }
            }

            if (modeItems.Count > 0)
            {
                result[modeProp.Name.Trim()] = modeItems;
            }
        }

        return result;
    }

    private static List<BossSpawnEntry> ReadBossSpawns(JsonElement root)
    {
        var spawns = new List<BossSpawnEntry>();
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "BossLocationSpawn", out var arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return spawns;
        }

        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var bossName = LoaderJsonHelpers.ReadOptionalString(el, "BossName", caseInsensitive: true) ?? string.Empty;
            var bossChance = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "BossChance", 0.0, caseInsensitive: true));
            var bossDifficult = LoaderJsonHelpers.ReadOptionalString(el, "BossDifficult", caseInsensitive: true) ?? string.Empty;
            var bossEscortType = LoaderJsonHelpers.ReadOptionalString(el, "BossEscortType", caseInsensitive: true) ?? string.Empty;
            var bossEscortDifficult = ReadStringOrJoinedArray(el, "BossEscortDifficult");
            var bossEscortAmount = LoaderJsonHelpers.ReadOptionalString(el, "BossEscortAmount", caseInsensitive: true) ?? string.Empty;
            var bossZone = LoaderJsonHelpers.ReadOptionalString(el, "BossZone", caseInsensitive: true) ?? string.Empty;
            var time = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "Time", -1.0, caseInsensitive: true));
            var delay = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "Delay", 0.0, caseInsensitive: true));
            var forceSpawn = LoaderJsonHelpers.ReadOptionalBool(el, "ForceSpawn", caseInsensitive: true) ?? false;
            var ignoreMaxBots = LoaderJsonHelpers.ReadOptionalBool(el, "IgnoreMaxBots", caseInsensitive: true) ?? false;
            var randomTimeSpawn = LoaderJsonHelpers.ReadOptionalBool(el, "RandomTimeSpawn", caseInsensitive: true) ?? false;
            var dependKarma = LoaderJsonHelpers.ReadOptionalBool(el, "DependKarma", caseInsensitive: true) ?? false;
            var dependKarmaPvE = LoaderJsonHelpers.ReadOptionalBool(el, "DependKarmaPvE", caseInsensitive: true) ?? false;
            var triggerId = LoaderJsonHelpers.ReadOptionalString(el, "TriggerId", caseInsensitive: true) ?? string.Empty;
            var triggerName = LoaderJsonHelpers.ReadOptionalString(el, "TriggerName", caseInsensitive: true) ?? string.Empty;
            var spawnModes = ReadBossSpawnModes(el);
            var supports = ReadBossSupports(el);

            spawns.Add(new BossSpawnEntry(
                BossName: bossName,
                BossChance: bossChance,
                BossDifficult: bossDifficult,
                BossEscortType: bossEscortType,
                BossEscortDifficult: bossEscortDifficult,
                BossEscortAmount: bossEscortAmount,
                BossZone: bossZone,
                Time: time,
                Delay: delay,
                ForceSpawn: forceSpawn,
                IgnoreMaxBots: ignoreMaxBots,
                RandomTimeSpawn: randomTimeSpawn,
                DependKarma: dependKarma,
                DependKarmaPvE: dependKarmaPvE,
                TriggerId: triggerId,
                TriggerName: triggerName,
                SpawnModes: spawnModes,
                Supports: supports));
        }

        spawns.Sort(BossSpawnEntryComparer.Instance);
        return spawns;
    }

    private static string[] ReadBossSpawnModes(JsonElement el)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(el, "spawnMode", out var modesEl))
        {
            LoaderJsonHelpers.TryGetPropertyCaseInsensitive(el, "spawnModes", out modesEl);
        }

        if (modesEl.ValueKind == JsonValueKind.Array)
        {
            var set = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var item in modesEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(s))
                    {
                        set.Add(s);
                    }
                }
            }

            return set.Count == 0 ? [] : [.. set];
        }

        if (modesEl.ValueKind == JsonValueKind.String)
        {
            var single = modesEl.GetString()?.Trim();
            return !string.IsNullOrEmpty(single) ? [single] : [];
        }

        return [];
    }

    private static List<BossSupportEntry> ReadBossSupports(JsonElement el)
    {
        var supports = new List<BossSupportEntry>();
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(el, "Supports", out var supArr)
            || supArr.ValueKind != JsonValueKind.Array)
        {
            return supports;
        }

        foreach (var supEl in supArr.EnumerateArray())
        {
            if (supEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var escortType = LoaderJsonHelpers.ReadOptionalString(supEl, "BossEscortType", caseInsensitive: true) ?? string.Empty;
            var escortAmount = LoaderJsonHelpers.ReadOptionalString(supEl, "BossEscortAmount", caseInsensitive: true) ?? string.Empty;
            var difficultList = ReadSortedStringListAllowSingle(supEl, "BossEscortDifficult");

            supports.Add(new BossSupportEntry(escortType, difficultList, escortAmount));
        }

        supports.Sort(BossSupportEntryComparer.Instance);
        return supports;
    }

    private static string[] ReadSortedStringListAllowSingle(JsonElement obj, string propName)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, propName, out var el)
            || el.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var s = item.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(s))
                    {
                        list.Add(s);
                    }
                }
            }

            list.Sort(StringComparer.Ordinal);
            return list.Count == 0 ? [] : [.. list];
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            var single = el.GetString()?.Trim();
            return !string.IsNullOrEmpty(single) ? [single] : [];
        }

        return [];
    }

    private static string ReadStringOrJoinedArray(JsonElement obj, string propName)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, propName, out var el)
            || el.ValueKind == JsonValueKind.Null)
        {
            return string.Empty;
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                {
                    parts.Add(s);
                }
            }

            return string.Join(",", parts);
        }

        return LoaderJsonHelpers.ReadOptionalString(obj, propName, caseInsensitive: true) ?? string.Empty;
    }

    private static LocationExtractsSummary ReadExtracts(JsonElement baseRoot, string mapDir)
    {
        var exits = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(baseRoot, "exits", out var exitsArr)
            && exitsArr.ValueKind == JsonValueKind.Array
            ? ReadExitArray(exitsArr)
            : [];

        var secretExits = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(baseRoot, "secretExits", out var secretArr)
            && secretArr.ValueKind == JsonValueKind.Array
            ? ReadSecretExitArray(secretArr)
            : [];

        var allExtracts = ReadAllExtractsFile(mapDir);

        return new LocationExtractsSummary(exits, secretExits, allExtracts);
    }

    private static List<LocationExitEntry> ReadAllExtractsFile(string mapDir)
    {
        var directPath = Path.Combine(mapDir, "allExtracts.json");
        string? resolvedPath = File.Exists(directPath)
            ? directPath
            : Directory.EnumerateFiles(mapDir)
                .FirstOrDefault(static f => string.Equals(Path.GetFileName(f), "allExtracts.json", StringComparison.OrdinalIgnoreCase));

        if (resolvedPath is null)
        {
            return [];
        }

        using var doc = LoaderJsonHelpers.ParseFile(resolvedPath);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            return ReadExitArray(root);
        }

        if (root.ValueKind == JsonValueKind.Object
            && LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "exits", out var exitsArr)
            && exitsArr.ValueKind == JsonValueKind.Array)
        {
            return ReadExitArray(exitsArr);
        }

        return [];
    }

    private static List<LocationExitEntry> ReadExitArray(JsonElement arr)
    {
        var exits = new List<LocationExitEntry>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var sptName = NormalizeBlankToNull(
                LoaderJsonHelpers.ReadOptionalString(el, "SPTName", caseInsensitive: true)
                ?? LoaderJsonHelpers.ReadOptionalString(el, "_name", caseInsensitive: true));
            var name = LoaderJsonHelpers.ReadOptionalString(el, "Name", caseInsensitive: true)
                ?? sptName
                ?? string.Empty;
            var side = NormalizeBlankToNull(LoaderJsonHelpers.ReadOptionalString(el, "Side", caseInsensitive: true));
            var entryPoints = ReadStringOrJoinedArray(el, "EntryPoints");
            var chance = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "Chance", 0.0, caseInsensitive: true));
            var chancePvE = RoundNullableCanonical(
                LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "ChancePvE", caseInsensitive: true));
            var minTime = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "MinTime", 0.0, caseInsensitive: true));
            var minTimePvE = RoundNullableCanonical(
                LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "MinTimePvE", caseInsensitive: true));
            var maxTime = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "MaxTime", 0.0, caseInsensitive: true));
            var maxTimePvE = RoundNullableCanonical(
                LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "MaxTimePvE", caseInsensitive: true));
            var playersCount = ReadOptionalIntAllowBlankString(el, "PlayersCount") ?? 0;
            var playersCountPvE = ReadOptionalIntAllowBlankString(el, "PlayersCountPvE");
            var exfilTime = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "ExfiltrationTime", 0.0, caseInsensitive: true));
            var exfilTimePvE = RoundNullableCanonical(
                LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "ExfiltrationTimePvE", caseInsensitive: true));
            var exfilType = LoaderJsonHelpers.ReadOptionalString(el, "ExfiltrationType", caseInsensitive: true) ?? string.Empty;
            var passageReq = LoaderJsonHelpers.ReadOptionalString(el, "PassageRequirement", caseInsensitive: true) ?? string.Empty;
            var reqTip = LoaderJsonHelpers.ReadOptionalString(el, "RequirementTip", caseInsensitive: true) ?? string.Empty;

            var rawReqId = LoaderJsonHelpers.ReadOptionalString(el, "Id", caseInsensitive: true)
                ?? LoaderJsonHelpers.ReadOptionalString(el, "RequiredItemId", caseInsensitive: true);
            MongoId? reqItemId = !string.IsNullOrWhiteSpace(rawReqId) && MongoId.TryParse(rawReqId.AsSpan().Trim(), out var parsedId)
                ? parsedId
                : null;

            var count = ReadOptionalIntAllowBlankString(el, "Count") ?? 0;
            var countPvE = ReadOptionalIntAllowBlankString(el, "CountPvE");
            var requiredSlot = NormalizeBlankToNull(LoaderJsonHelpers.ReadOptionalString(el, "RequiredSlot", caseInsensitive: true));
            var eventAvailable = LoaderJsonHelpers.ReadOptionalBool(el, "EventAvailable", caseInsensitive: true) ?? false;

            exits.Add(new LocationExitEntry(
                Name: name,
                Side: side,
                SptName: sptName,
                EntryPoints: entryPoints,
                Chance: chance,
                ChancePvE: chancePvE,
                MinTime: minTime,
                MinTimePvE: minTimePvE,
                MaxTime: maxTime,
                MaxTimePvE: maxTimePvE,
                PlayersCount: playersCount,
                PlayersCountPvE: playersCountPvE,
                ExfiltrationTime: exfilTime,
                ExfiltrationTimePvE: exfilTimePvE,
                ExfiltrationType: exfilType,
                PassageRequirement: passageReq,
                RequirementTip: reqTip,
                RequiredItemId: reqItemId,
                Count: count,
                CountPvE: countPvE,
                RequiredSlot: requiredSlot,
                EventAvailable: eventAvailable));
        }

        exits.Sort(LocationExitEntryComparer.Instance);
        return exits;
    }

    private static List<SecretExitEntry> ReadSecretExitArray(JsonElement arr)
    {
        var secretExits = new List<SecretExitEntry>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = LoaderJsonHelpers.ReadOptionalString(el, "Name", caseInsensitive: true) ?? string.Empty;
            var rawItemId = LoaderJsonHelpers.ReadOptionalString(el, "Id", caseInsensitive: true)
                ?? LoaderJsonHelpers.ReadOptionalString(el, "ItemId", caseInsensitive: true);
            MongoId? itemId = !string.IsNullOrWhiteSpace(rawItemId) && MongoId.TryParse(rawItemId.AsSpan().Trim(), out var parsedId)
                ? parsedId
                : null;

            var eligiblePmc = LoaderJsonHelpers.ReadOptionalBool(el, "EligibleForPMC", caseInsensitive: true) ?? false;
            var eligibleScav = LoaderJsonHelpers.ReadOptionalBool(el, "EligibleForScav", caseInsensitive: true) ?? false;
            var exfilTime = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "ExfiltrationTime", 0.0, caseInsensitive: true));
            var exfilTimePvE = RoundNullableCanonical(
                LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "ExfiltrationTimePvE", caseInsensitive: true));
            var eventAvailable = LoaderJsonHelpers.ReadOptionalBool(el, "EventAvailable", caseInsensitive: true) ?? false;

            secretExits.Add(new SecretExitEntry(
                Name: name,
                ItemId: itemId,
                EligibleForPmc: eligiblePmc,
                EligibleForScav: eligibleScav,
                ExfiltrationTime: exfilTime,
                ExfiltrationTimePvE: exfilTimePvE,
                EventAvailable: eventAvailable));
        }

        secretExits.Sort(SecretExitEntryComparer.Instance);
        return secretExits;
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
                var composedKey = ReadComposedKey(itemEl);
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

            var distKey = ReadComposedKey(distEl);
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

    private static string? ReadComposedKey(JsonElement obj)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, "composedKey", out var ckEl)
            || ckEl.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (ckEl.ValueKind == JsonValueKind.Object)
        {
            return LoaderJsonHelpers.ReadOptionalString(ckEl, "key", caseInsensitive: true);
        }

        return LoaderJsonHelpers.ReadOptionalString(obj, "composedKey", caseInsensitive: true);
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

internal sealed class BossSupportEntryComparer : IComparer<BossSupportEntry>
{
    public static readonly BossSupportEntryComparer Instance = new();

    public int Compare(BossSupportEntry? x, BossSupportEntry? y)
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

        var c = string.CompareOrdinal(x.BossEscortType, y.BossEscortType);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortAmount, y.BossEscortAmount);
        if (c != 0)
        {
            return c;
        }

        return CompareStringLists(x.BossEscortDifficult, y.BossEscortDifficult);
    }

    internal static int CompareStringLists(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var min = Math.Min(left.Count, right.Count);
        for (var i = 0; i < min; i++)
        {
            var c = string.CompareOrdinal(left[i], right[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return left.Count.CompareTo(right.Count);
    }
}

internal sealed class BossSpawnEntryComparer : IComparer<BossSpawnEntry>
{
    public static readonly BossSpawnEntryComparer Instance = new();

    public int Compare(BossSpawnEntry? x, BossSpawnEntry? y)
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

        var c = string.CompareOrdinal(x.BossName, y.BossName);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossZone, y.BossZone);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.TriggerId, y.TriggerId);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.TriggerName, y.TriggerName);
        if (c != 0)
        {
            return c;
        }

        c = x.BossChance.CompareTo(y.BossChance);
        if (c != 0)
        {
            return c;
        }

        c = x.Time.CompareTo(y.Time);
        if (c != 0)
        {
            return c;
        }

        c = x.Delay.CompareTo(y.Delay);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossDifficult, y.BossDifficult);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortType, y.BossEscortType);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortDifficult, y.BossEscortDifficult);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.BossEscortAmount, y.BossEscortAmount);
        if (c != 0)
        {
            return c;
        }

        c = x.ForceSpawn.CompareTo(y.ForceSpawn);
        if (c != 0)
        {
            return c;
        }

        c = x.IgnoreMaxBots.CompareTo(y.IgnoreMaxBots);
        if (c != 0)
        {
            return c;
        }

        c = x.RandomTimeSpawn.CompareTo(y.RandomTimeSpawn);
        if (c != 0)
        {
            return c;
        }

        c = x.DependKarma.CompareTo(y.DependKarma);
        if (c != 0)
        {
            return c;
        }

        c = x.DependKarmaPvE.CompareTo(y.DependKarmaPvE);
        if (c != 0)
        {
            return c;
        }

        c = BossSupportEntryComparer.CompareStringLists(x.SpawnModes, y.SpawnModes);
        if (c != 0)
        {
            return c;
        }

        var minSup = Math.Min(x.Supports.Count, y.Supports.Count);
        for (var i = 0; i < minSup; i++)
        {
            c = BossSupportEntryComparer.Instance.Compare(x.Supports[i], y.Supports[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return x.Supports.Count.CompareTo(y.Supports.Count);
    }
}

internal sealed class LocationExitEntryComparer : IComparer<LocationExitEntry>
{
    public static readonly LocationExitEntryComparer Instance = new();

    public int Compare(LocationExitEntry? x, LocationExitEntry? y)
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

        var c = string.CompareOrdinal(x.Name, y.Name);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.Side, y.Side);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.SptName, y.SptName);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.EntryPoints, y.EntryPoints);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.PassageRequirement, y.PassageRequirement);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.ExfiltrationType, y.ExfiltrationType);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.RequiredItemId, y.RequiredItemId);
        if (c != 0)
        {
            return c;
        }

        c = x.Count.CompareTo(y.Count);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.CountPvE, y.CountPvE);
        if (c != 0)
        {
            return c;
        }

        c = x.Chance.CompareTo(y.Chance);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ChancePvE, y.ChancePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.ExfiltrationTime.CompareTo(y.ExfiltrationTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ExfiltrationTimePvE, y.ExfiltrationTimePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.MinTime.CompareTo(y.MinTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.MinTimePvE, y.MinTimePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.MaxTime.CompareTo(y.MaxTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.MaxTimePvE, y.MaxTimePvE);
        if (c != 0)
        {
            return c;
        }

        c = x.PlayersCount.CompareTo(y.PlayersCount);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.PlayersCountPvE, y.PlayersCountPvE);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.RequirementTip, y.RequirementTip);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.RequiredSlot, y.RequiredSlot);
        return c != 0 ? c : x.EventAvailable.CompareTo(y.EventAvailable);
    }
}

internal sealed class SecretExitEntryComparer : IComparer<SecretExitEntry>
{
    public static readonly SecretExitEntryComparer Instance = new();

    public int Compare(SecretExitEntry? x, SecretExitEntry? y)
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

        var c = string.CompareOrdinal(x.Name, y.Name);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ItemId, y.ItemId);
        if (c != 0)
        {
            return c;
        }

        c = x.EligibleForPmc.CompareTo(y.EligibleForPmc);
        if (c != 0)
        {
            return c;
        }

        c = x.EligibleForScav.CompareTo(y.EligibleForScav);
        if (c != 0)
        {
            return c;
        }

        c = x.ExfiltrationTime.CompareTo(y.ExfiltrationTime);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.ExfiltrationTimePvE, y.ExfiltrationTimePvE);
        return c != 0 ? c : x.EventAvailable.CompareTo(y.EventAvailable);
    }
}
