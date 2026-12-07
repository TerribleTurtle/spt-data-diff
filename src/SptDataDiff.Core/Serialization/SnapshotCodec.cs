using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Serialization;

public static class SnapshotCodec
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static void Save(SptSnapshot snapshot, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(outputPath);

        var fullPath = Path.GetFullPath(outputPath);
        var parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        using var fs = File.Create(fullPath);
        Save(snapshot, fs);
    }

    public static void Save(SptSnapshot snapshot, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(destination);

        if (snapshot.SchemaVersion != SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported snapshot schemaVersion '{snapshot.SchemaVersion}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        using var gz = new GZipStream(destination, CompressionLevel.Optimal, leaveOpen: true);
        JsonSerializer.Serialize(gz, snapshot, SerializerOptions);
    }

    public static SptSnapshot Load(string snapshotPath)
    {
        ArgumentNullException.ThrowIfNull(snapshotPath);
        var fullPath = Path.GetFullPath(snapshotPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Snapshot file not found: '{fullPath}'.", fullPath);
        }

        using var fs = File.OpenRead(fullPath);
        return Load(fs);
    }

    public static SptSnapshot Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var gz = new GZipStream(source, CompressionMode.Decompress, leaveOpen: true);
        using var doc = JsonDocument.Parse(gz);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Snapshot JSON root must be an object.");
        }

        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "schemaVersion", out var verEl)
            || verEl.ValueKind != JsonValueKind.Number
            || !verEl.TryGetInt32(out var version))
        {
            var actual = verEl.ValueKind == JsonValueKind.Undefined ? "missing" : verEl.GetRawText();
            throw new InvalidDataException(
                $"Unsupported snapshot schemaVersion '{actual}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        if (version == 1)
        {
            throw new InvalidDataException(
                $"Snapshot uses legacy schemaVersion '1', which lacks hideout, globals, and bots sections required by schemaVersion '{SchemaConstants.CurrentSchemaVersion}'. Re-run 'spt-data-diff snapshot <spt-data-dir> <out.json.gz>' to regenerate the snapshot.");
        }

        if (version != SchemaConstants.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported snapshot schemaVersion '{version}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
        }

        var raw = root.Deserialize<SptSnapshot>(SerializerOptions)
            ?? throw new InvalidDataException("Snapshot deserialized to null.");

        return NormalizeSnapshot(raw);
    }

    private static T Require<T>(T? value, string fieldPath)
        where T : class =>
        value ?? throw new InvalidDataException($"Snapshot is missing required field '{fieldPath}'.");

    private static SptSnapshot NormalizeSnapshot(SptSnapshot raw)
    {
        var rawLocales = Require(raw.Locales, "locales");
        var locales = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in rawLocales)
        {
            locales[k] = Require(v, $"locales['{k}']");
        }

        var rawItems = Require(raw.Items, "items");
        var items = new SortedDictionary<MongoId, ItemTemplate>();
        foreach (var (id, item) in rawItems)
        {
            var validItem = Require(item, $"items['{id}']");
            _ = Require(validItem.Grids, $"items['{id}'].grids");
            items[id] = validItem with { Props = LoaderJsonHelpers.CanonicalizeJsonElement(validItem.Props) };
        }

        var rawEconomy = Require(raw.Economy, "economy");
        var hbCats = new SortedDictionary<MongoId, HandbookCategory>(
            Require(rawEconomy.HandbookCategories, "economy.handbookCategories").ToDictionary());
        var hbItems = new SortedDictionary<MongoId, HandbookItem>(
            Require(rawEconomy.HandbookItems, "economy.handbookItems").ToDictionary());
        var fleaPrices = new SortedDictionary<MongoId, double>(
            Require(rawEconomy.FleaPrices, "economy.fleaPrices").ToDictionary());

        var rawConfigs = Require(raw.Configs, "configs");
        var configs = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, cfg) in rawConfigs)
        {
            configs[name] = LoaderJsonHelpers.CanonicalizeJsonElement(cfg);
        }

        var rawLocations = Require(raw.Locations, "locations");
        var locations = new SortedDictionary<string, LocationData>(StringComparer.Ordinal);
        foreach (var (mapKey, loc) in rawLocations)
        {
            var validLoc = Require(loc, $"locations['{mapKey}']");
            var validBase = Require(validLoc.Base, $"locations['{mapKey}'].base");
            var rawAccessKeys = Require(validBase.AccessKeys, $"locations['{mapKey}'].base.accessKeys");
            var rawAccessKeysPvE = Require(validBase.AccessKeysPvE, $"locations['{mapKey}'].base.accessKeysPvE");
            var rawAccessReqs = Require(validBase.AccessRequirements, $"locations['{mapKey}'].base.accessRequirements");

            var accessRequirements = new SortedDictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.Ordinal);
            foreach (var (modeKey, modeItems) in rawAccessReqs)
            {
                if (string.IsNullOrWhiteSpace(modeKey))
                {
                    continue;
                }

                var validModeItems = Require(modeItems, $"locations['{mapKey}'].base.accessRequirements['{modeKey}']");
                var sortedModeItems = new SortedDictionary<MongoId, int>();
                foreach (var (itemId, cnt) in validModeItems)
                {
                    if (cnt > 0)
                    {
                        sortedModeItems[itemId] = cnt;
                    }
                }

                if (sortedModeItems.Count > 0)
                {
                    accessRequirements[modeKey.Trim()] = sortedModeItems;
                }
            }

            var normalizedBase = validBase with
            {
                BaseId = Require(validBase.BaseId, $"locations['{mapKey}'].base.baseId"),
                Id = Require(validBase.Id, $"locations['{mapKey}'].base.id"),
                RawName = Require(validBase.RawName, $"locations['{mapKey}'].base.rawName"),
                HighLevelLocationId = LocationReader.NormalizeBlankToNull(validBase.HighLevelLocationId),
                GlobalLootChanceModifier = LocationReader.RoundNullableCanonical(validBase.GlobalLootChanceModifier),
                GlobalLootChanceModifierPvE = LocationReader.RoundNullableCanonical(validBase.GlobalLootChanceModifierPvE),
                GlobalContainerChanceModifier = LocationReader.RoundNullableCanonical(validBase.GlobalContainerChanceModifier),
                AccessKeys = [.. new SortedSet<MongoId>(rawAccessKeys)],
                AccessKeysPvE = [.. new SortedSet<MongoId>(rawAccessKeysPvE)],
                AccessRequirements = accessRequirements,
            };

            var rawBossSpawns = Require(validLoc.BossSpawns, $"locations['{mapKey}'].bossSpawns");
            var bossSpawns = new List<BossSpawnEntry>(rawBossSpawns.Count);
            for (var bi = 0; bi < rawBossSpawns.Count; bi++)
            {
                var validBoss = Require(rawBossSpawns[bi], $"locations['{mapKey}'].bossSpawns[{bi}]");
                var rawSpawnModes = Require(validBoss.SpawnModes, $"locations['{mapKey}'].bossSpawns[{bi}].spawnModes");
                var rawSupports = Require(validBoss.Supports, $"locations['{mapKey}'].bossSpawns[{bi}].supports");

                var sortedModes = new SortedSet<string>(StringComparer.Ordinal);
                for (var mi = 0; mi < rawSpawnModes.Count; mi++)
                {
                    var m = Require(rawSpawnModes[mi], $"locations['{mapKey}'].bossSpawns[{bi}].spawnModes[{mi}]").Trim();
                    if (m.Length > 0)
                    {
                        sortedModes.Add(m);
                    }
                }

                var supports = new List<BossSupportEntry>(rawSupports.Count);
                for (var si = 0; si < rawSupports.Count; si++)
                {
                    var validSup = Require(rawSupports[si], $"locations['{mapKey}'].bossSpawns[{bi}].supports[{si}]");
                    var rawDiffs = Require(
                        validSup.BossEscortDifficult,
                        $"locations['{mapKey}'].bossSpawns[{bi}].supports[{si}].bossEscortDifficult");
                    var sortedDiffs = new List<string>(rawDiffs.Count);
                    for (var di = 0; di < rawDiffs.Count; di++)
                    {
                        var d = Require(
                            rawDiffs[di],
                            $"locations['{mapKey}'].bossSpawns[{bi}].supports[{si}].bossEscortDifficult[{di}]").Trim();
                        if (d.Length > 0)
                        {
                            sortedDiffs.Add(d);
                        }
                    }

                    sortedDiffs.Sort(StringComparer.Ordinal);
                    supports.Add(new BossSupportEntry(
                        BossEscortType: Require(validSup.BossEscortType, $"locations['{mapKey}'].bossSpawns[{bi}].supports[{si}].bossEscortType"),
                        BossEscortDifficult: sortedDiffs,
                        BossEscortAmount: Require(validSup.BossEscortAmount, $"locations['{mapKey}'].bossSpawns[{bi}].supports[{si}].bossEscortAmount")));
                }

                supports.Sort(BossSupportEntryComparer.Instance);
                bossSpawns.Add(validBoss with
                {
                    BossName = Require(validBoss.BossName, $"locations['{mapKey}'].bossSpawns[{bi}].bossName"),
                    BossChance = LoaderJsonHelpers.RoundCanonical(validBoss.BossChance),
                    BossDifficult = Require(validBoss.BossDifficult, $"locations['{mapKey}'].bossSpawns[{bi}].bossDifficult"),
                    BossEscortType = Require(validBoss.BossEscortType, $"locations['{mapKey}'].bossSpawns[{bi}].bossEscortType"),
                    BossEscortDifficult = Require(validBoss.BossEscortDifficult, $"locations['{mapKey}'].bossSpawns[{bi}].bossEscortDifficult"),
                    BossEscortAmount = Require(validBoss.BossEscortAmount, $"locations['{mapKey}'].bossSpawns[{bi}].bossEscortAmount"),
                    BossZone = Require(validBoss.BossZone, $"locations['{mapKey}'].bossSpawns[{bi}].bossZone"),
                    Time = LoaderJsonHelpers.RoundCanonical(validBoss.Time),
                    Delay = LoaderJsonHelpers.RoundCanonical(validBoss.Delay),
                    TriggerId = Require(validBoss.TriggerId, $"locations['{mapKey}'].bossSpawns[{bi}].triggerId"),
                    TriggerName = Require(validBoss.TriggerName, $"locations['{mapKey}'].bossSpawns[{bi}].triggerName"),
                    SpawnModes = [.. sortedModes],
                    Supports = supports,
                });
            }

            bossSpawns.Sort(BossSpawnEntryComparer.Instance);

            var rawExtracts = Require(validLoc.Extracts, $"locations['{mapKey}'].extracts");
            var normalizedExits = NormalizeExitList(
                Require(rawExtracts.Exits, $"locations['{mapKey}'].extracts.exits"),
                $"locations['{mapKey}'].extracts.exits");
            var normalizedSecretExits = NormalizeSecretExitList(
                Require(rawExtracts.SecretExits, $"locations['{mapKey}'].extracts.secretExits"),
                $"locations['{mapKey}'].extracts.secretExits");
            var normalizedAllExtracts = NormalizeExitList(
                Require(rawExtracts.AllExtracts, $"locations['{mapKey}'].extracts.allExtracts"),
                $"locations['{mapKey}'].extracts.allExtracts");

            var rawStaticLoot = Require(validLoc.StaticLoot, $"locations['{mapKey}'].staticLoot");
            var staticLoot = new SortedDictionary<MongoId, StaticContainerPool>();
            foreach (var (cid, pool) in rawStaticLoot)
            {
                var validPool = Require(pool, $"locations['{mapKey}'].staticLoot['{cid}']");
                _ = Require(validPool.ItemCountDistribution, $"locations['{mapKey}'].staticLoot['{cid}'].itemCountDistribution");
                var rawPoolItems = Require(validPool.ItemsByTpl, $"locations['{mapKey}'].staticLoot['{cid}'].itemsByTpl");
                staticLoot[cid] = validPool with
                {
                    ItemsByTpl = new SortedDictionary<MongoId, StaticPoolItem>(rawPoolItems.ToDictionary()),
                };
            }

            var rawStaticAmmo = Require(validLoc.StaticAmmo, $"locations['{mapKey}'].staticAmmo");
            var staticAmmo = new SortedDictionary<string, IReadOnlyDictionary<MongoId, StaticPoolItem>>(StringComparer.Ordinal);
            foreach (var (caliber, ammoPool) in rawStaticAmmo)
            {
                var validAmmoPool = Require(ammoPool, $"locations['{mapKey}'].staticAmmo['{caliber}']");
                staticAmmo[caliber] = new SortedDictionary<MongoId, StaticPoolItem>(validAmmoPool.ToDictionary());
            }

            var rawLooseLoot = Require(validLoc.LooseLoot, $"locations['{mapKey}'].looseLoot");
            var looseSp = new SortedDictionary<MongoId, LooseSpawnSummary>(
                Require(rawLooseLoot.Spawnpoints, $"locations['{mapKey}'].looseLoot.spawnpoints").ToDictionary());
            var looseForced = new SortedDictionary<MongoId, ForcedSpawnSummary>(
                Require(rawLooseLoot.SpawnpointsForced, $"locations['{mapKey}'].looseLoot.spawnpointsForced").ToDictionary());

            var rawStaticContainers = Require(validLoc.StaticContainers, $"locations['{mapKey}'].staticContainers");
            _ = Require(rawStaticContainers.StaticWeapons, $"locations['{mapKey}'].staticContainers.staticWeapons");
            _ = Require(rawStaticContainers.StaticForced, $"locations['{mapKey}'].staticContainers.staticForced");
            var containersByTpl = new SortedDictionary<MongoId, StaticContainerTplSummary>(
                Require(rawStaticContainers.ContainersByTpl, $"locations['{mapKey}'].staticContainers.containersByTpl").ToDictionary());

            locations[mapKey] = validLoc with
            {
                Base = normalizedBase,
                StaticLoot = staticLoot,
                StaticAmmo = staticAmmo,
                LooseLoot = new LooseLootSummary(looseSp, looseForced),
                StaticContainers = rawStaticContainers with { ContainersByTpl = containersByTpl },
                BossSpawns = bossSpawns,
                Extracts = new LocationExtractsSummary(normalizedExits, normalizedSecretExits, normalizedAllExtracts),
            };
        }

        var rawQuests = Require(raw.Quests, "quests");
        var quests = new SortedDictionary<MongoId, QuestEntry>();
        foreach (var (qid, q) in rawQuests)
        {
            var validQuest = Require(q, $"quests['{qid}']");
            _ = Require(validQuest.GameModes, $"quests['{qid}'].gameModes");
            var validConditions = Require(validQuest.Conditions, $"quests['{qid}'].conditions");
            _ = Require(validConditions.AvailableForStart, $"quests['{qid}'].conditions.availableForStart");
            _ = Require(validConditions.AvailableForFinish, $"quests['{qid}'].conditions.availableForFinish");
            _ = Require(validConditions.Fail, $"quests['{qid}'].conditions.fail");
            _ = Require(validConditions.AutoStart, $"quests['{qid}'].conditions.autoStart");
            var validRewards = Require(validQuest.Rewards, $"quests['{qid}'].rewards");
            _ = Require(validRewards.Started, $"quests['{qid}'].rewards.started");
            _ = Require(validRewards.Success, $"quests['{qid}'].rewards.success");
            _ = Require(validRewards.Fail, $"quests['{qid}'].rewards.fail");
            quests[qid] = validQuest;
        }

        var rawTraders = Require(raw.Traders, "traders");
        var traders = new SortedDictionary<MongoId, TraderEntry>();
        foreach (var (tid, t) in rawTraders)
        {
            var validTrader = Require(t, $"traders['{tid}']");
            _ = Require(validTrader.Base, $"traders['{tid}'].base");
            _ = Require(validTrader.Offers, $"traders['{tid}'].offers");
            _ = Require(validTrader.Suits, $"traders['{tid}'].suits");
            var rawServices = Require(validTrader.Services, $"traders['{tid}'].services");

            var services = rawServices
                .Select((s, idx) =>
                {
                    var validService = Require(s, $"traders['{tid}'].services[{idx}]");
                    var rawItemsToPay = Require(validService.ItemsToPay, $"traders['{tid}'].services[{idx}].itemsToPay");
                    _ = Require(validService.ItemsToReceive, $"traders['{tid}'].services[{idx}].itemsToReceive");
                    return validService with
                    {
                        ItemsToPay = new SortedDictionary<MongoId, double>(rawItemsToPay.ToDictionary()),
                        Requirements = LoaderJsonHelpers.CanonicalizeJsonElement(validService.Requirements),
                    };
                })
                .ToArray();

            traders[tid] = validTrader with { Services = services };
        }

        var hideout = Require(raw.Hideout, "hideout");
        var globals = Require(raw.Globals, "globals");
        var bots = Require(raw.Bots, "bots");

        return new SptSnapshot(
            SchemaVersion: raw.SchemaVersion,
            Locales: locales,
            Items: items,
            Economy: new EconomySection(hbCats, hbItems, fleaPrices),
            Configs: configs,
            Locations: locations,
            Quests: quests,
            Traders: traders,
            Hideout: hideout,
            Globals: globals,
            Bots: bots);
    }

    private static List<LocationExitEntry> NormalizeExitList(IReadOnlyList<LocationExitEntry> rawList, string fieldPath)
    {
        var list = new List<LocationExitEntry>(rawList.Count);
        for (var i = 0; i < rawList.Count; i++)
        {
            var e = Require(rawList[i], $"{fieldPath}[{i}]");
            list.Add(e with
            {
                Name = Require(e.Name, $"{fieldPath}[{i}].name"),
                Side = LocationReader.NormalizeBlankToNull(e.Side),
                SptName = LocationReader.NormalizeBlankToNull(e.SptName),
                EntryPoints = Require(e.EntryPoints, $"{fieldPath}[{i}].entryPoints"),
                Chance = LoaderJsonHelpers.RoundCanonical(e.Chance),
                ChancePvE = LocationReader.RoundNullableCanonical(e.ChancePvE),
                MinTime = LoaderJsonHelpers.RoundCanonical(e.MinTime),
                MinTimePvE = LocationReader.RoundNullableCanonical(e.MinTimePvE),
                MaxTime = LoaderJsonHelpers.RoundCanonical(e.MaxTime),
                MaxTimePvE = LocationReader.RoundNullableCanonical(e.MaxTimePvE),
                ExfiltrationTime = LoaderJsonHelpers.RoundCanonical(e.ExfiltrationTime),
                ExfiltrationTimePvE = LocationReader.RoundNullableCanonical(e.ExfiltrationTimePvE),
                ExfiltrationType = Require(e.ExfiltrationType, $"{fieldPath}[{i}].exfiltrationType"),
                PassageRequirement = Require(e.PassageRequirement, $"{fieldPath}[{i}].passageRequirement"),
                RequirementTip = Require(e.RequirementTip, $"{fieldPath}[{i}].requirementTip"),
                RequiredSlot = LocationReader.NormalizeBlankToNull(e.RequiredSlot),
            });
        }

        list.Sort(LocationExitEntryComparer.Instance);
        return list;
    }

    private static List<SecretExitEntry> NormalizeSecretExitList(IReadOnlyList<SecretExitEntry> rawList, string fieldPath)
    {
        var list = new List<SecretExitEntry>(rawList.Count);
        for (var i = 0; i < rawList.Count; i++)
        {
            var s = Require(rawList[i], $"{fieldPath}[{i}]");
            list.Add(s with
            {
                Name = Require(s.Name, $"{fieldPath}[{i}].name"),
                ExfiltrationTime = LoaderJsonHelpers.RoundCanonical(s.ExfiltrationTime),
                ExfiltrationTimePvE = LocationReader.RoundNullableCanonical(s.ExfiltrationTimePvE),
            });
        }

        list.Sort(SecretExitEntryComparer.Instance);
        return list;
    }
}
