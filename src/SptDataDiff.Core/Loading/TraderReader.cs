using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal static class TraderReader
{
    private const int MaxOfferTreeDepth = 32;
    private static readonly JsonElement EmptyObjectElement = CreateEmptyObject();

    public static SortedDictionary<MongoId, TraderEntry> ReadTraders(string databaseDir)
    {
        var tradersRoot = Path.Combine(databaseDir, "traders");
        var result = new SortedDictionary<MongoId, TraderEntry>();
        if (!Directory.Exists(tradersRoot))
        {
            return result;
        }

        var traderDirs = Directory.EnumerateDirectories(tradersRoot)
            .OrderBy(static d => Path.GetFileName(d), StringComparer.Ordinal);

        foreach (var traderDir in traderDirs)
        {
            var basePath = Path.Combine(traderDir, "base.json");
            if (!File.Exists(basePath))
            {
                continue;
            }

            if (!TryReadBase(basePath, Path.GetFileName(traderDir), out var traderId, out var baseInfo))
            {
                continue;
            }

            var offers = ReadOffers(
                Path.Combine(traderDir, "assort.json"),
                Path.Combine(traderDir, "questassort.json"));
            var suits = ReadSuits(Path.Combine(traderDir, "suits.json"));
            var services = ReadServices(Path.Combine(traderDir, "services.json"));

            result[traderId] = new TraderEntry(
                Id: traderId,
                Base: baseInfo,
                Offers: offers,
                Suits: suits,
                Services: services);
        }

        return result;
    }

    private static bool TryReadBase(string basePath, string folderName, out MongoId traderId, out TraderBaseInfo baseInfo)
    {
        using var doc = LoaderJsonHelpers.ParseFile(basePath);
        var root = doc.RootElement;

        var idRaw = LoaderJsonHelpers.ReadOptionalString(root, "_id", caseInsensitive: true) ?? folderName;
        if (!MongoId.TryParse(idRaw, out traderId))
        {
            baseInfo = null!;
            return false;
        }

        var nickname = LoaderJsonHelpers.ReadOptionalString(root, "nickname", caseInsensitive: true) ?? string.Empty;
        var currency = LoaderJsonHelpers.ReadOptionalString(root, "currency", caseInsensitive: true) ?? string.Empty;
        var availableInRaid = LoaderJsonHelpers.ReadOptionalBool(root, "availableInRaid", caseInsensitive: true) ?? false;
        var isAvailableInPvE = LoaderJsonHelpers.ReadOptionalBool(root, "isAvailableInPVE", caseInsensitive: true) ?? false;
        var unlockedByDefault = LoaderJsonHelpers.ReadOptionalBool(root, "unlockedByDefault", caseInsensitive: true) ?? false;

        var itemsBuy = ReadItemFilter(root, "items_buy");
        var itemsBuyProhibited = ReadItemFilter(root, "items_buy_prohibited");
        var loyaltyLevels = ReadLoyaltyLevels(root);
        var insurance = ReadInsurance(root);
        var repair = ReadRepair(root);

        baseInfo = new TraderBaseInfo(
            Nickname: nickname,
            Currency: currency,
            AvailableInRaid: availableInRaid,
            IsAvailableInPvE: isAvailableInPvE,
            UnlockedByDefault: unlockedByDefault,
            ItemsBuy: itemsBuy,
            ItemsBuyProhibited: itemsBuyProhibited,
            LoyaltyLevels: loyaltyLevels,
            Insurance: insurance,
            Repair: repair);
        return true;
    }

    private static TraderItemFilter ReadItemFilter(JsonElement root, string propName)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, propName, out var filterObj)
            || filterObj.ValueKind != JsonValueKind.Object)
        {
            return new TraderItemFilter([], []);
        }

        return new TraderItemFilter(
            Category: LoaderJsonHelpers.ReadSortedMongoIdSet(filterObj, "category", caseInsensitive: true),
            IdList: LoaderJsonHelpers.ReadSortedMongoIdSet(filterObj, "id_list", caseInsensitive: true));
    }

    private static List<TraderLoyaltyLevel> ReadLoyaltyLevels(JsonElement root)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "loyaltyLevels", out var arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var levels = new List<TraderLoyaltyLevel>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            levels.Add(new TraderLoyaltyLevel(
                MinLevel: LoaderJsonHelpers.ReadIntAllowString(el, "minLevel", 0, caseInsensitive: true),
                MinSalesSum: LoaderJsonHelpers.ReadDoubleAllowString(el, "minSalesSum", 0.0, caseInsensitive: true),
                MinStanding: LoaderJsonHelpers.ReadDoubleAllowString(el, "minStanding", 0.0, caseInsensitive: true),
                BuyPriceCoef: LoaderJsonHelpers.ReadDoubleAllowString(el, "buy_price_coef", 0.0, caseInsensitive: true),
                ExchangePriceCoef: LoaderJsonHelpers.ReadDoubleAllowString(el, "exchange_price_coef", 0.0, caseInsensitive: true),
                HealPriceCoef: LoaderJsonHelpers.ReadDoubleAllowString(el, "heal_price_coef", 0.0, caseInsensitive: true),
                InsurancePriceCoef: LoaderJsonHelpers.ReadDoubleAllowString(el, "insurance_price_coef", 0.0, caseInsensitive: true),
                RepairPriceCoef: LoaderJsonHelpers.ReadDoubleAllowString(el, "repair_price_coef", 0.0, caseInsensitive: true)));
        }

        return levels;
    }

    private static TraderInsuranceInfo? ReadInsurance(JsonElement root)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "insurance", out var ins)
            || ins.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new TraderInsuranceInfo(
            Availability: LoaderJsonHelpers.ReadOptionalBool(ins, "availability", caseInsensitive: true) ?? false,
            MinPayment: LoaderJsonHelpers.ReadIntAllowString(ins, "min_payment", 0, caseInsensitive: true),
            MinReturnHour: LoaderJsonHelpers.ReadIntAllowString(ins, "min_return_hour", 0, caseInsensitive: true),
            MaxReturnHour: LoaderJsonHelpers.ReadIntAllowString(ins, "max_return_hour", 0, caseInsensitive: true),
            MaxStorageTime: LoaderJsonHelpers.ReadIntAllowString(ins, "max_storage_time", 0, caseInsensitive: true),
            ExcludedCategory: LoaderJsonHelpers.ReadSortedMongoIdSet(ins, "excluded_category", caseInsensitive: true));
    }

    private static TraderRepairInfo? ReadRepair(JsonElement root)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "repair", out var rep)
            || rep.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return new TraderRepairInfo(
            Availability: LoaderJsonHelpers.ReadOptionalBool(rep, "availability", caseInsensitive: true) ?? false,
            Currency: LoaderJsonHelpers.ReadOptionalString(rep, "currency", caseInsensitive: true),
            CurrencyCoefficient: LoaderJsonHelpers.ReadDoubleAllowString(rep, "currency_coefficient", 0.0, caseInsensitive: true),
            Quality: LoaderJsonHelpers.ReadDoubleAllowString(rep, "quality", 0.0, caseInsensitive: true),
            PriceRate: LoaderJsonHelpers.ReadIntAllowString(rep, "price_rate", 0, caseInsensitive: true),
            ExcludedCategory: LoaderJsonHelpers.ReadSortedMongoIdSet(rep, "excluded_category", caseInsensitive: true),
            ExcludedIdList: LoaderJsonHelpers.ReadSortedMongoIdSet(rep, "excluded_id_list", caseInsensitive: true));
    }

    private static List<TraderOffer> ReadOffers(string assortPath, string questAssortPath)
    {
        if (!File.Exists(assortPath))
        {
            return [];
        }

        using var assortDoc = LoaderJsonHelpers.ParseFile(assortPath);
        var assortRoot = assortDoc.RootElement;
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(assortRoot, "items", out var itemsArr)
            || itemsArr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var itemsById = new Dictionary<string, RawAssortItem>(StringComparer.Ordinal);
        var roots = new List<RawAssortItem>();
        var childrenByParent = new Dictionary<string, List<RawAssortItem>>(StringComparer.Ordinal);

        foreach (var itemEl in itemsArr.EnumerateArray())
        {
            if (itemEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = LoaderJsonHelpers.ReadOptionalString(itemEl, "_id", caseInsensitive: true);
            var tplStr = LoaderJsonHelpers.ReadOptionalString(itemEl, "_tpl", caseInsensitive: true);
            if (string.IsNullOrEmpty(id) || string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var tpl))
            {
                continue;
            }

            var parentId = LoaderJsonHelpers.ReadOptionalString(itemEl, "parentId", caseInsensitive: true);
            var slotId = LoaderJsonHelpers.ReadOptionalString(itemEl, "slotId", caseInsensitive: true) ?? string.Empty;
            JsonElement? upd = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(itemEl, "upd", out var updEl)
                && updEl.ValueKind == JsonValueKind.Object
                ? updEl
                : null;

            var rawItem = new RawAssortItem(id, tpl, parentId, slotId, upd);
            itemsById[id] = rawItem;

            if (string.IsNullOrEmpty(parentId)
                || string.Equals(parentId, "hideout", StringComparison.OrdinalIgnoreCase))
            {
                roots.Add(rawItem);
            }
            else
            {
                if (!childrenByParent.TryGetValue(parentId, out var siblings))
                {
                    siblings = [];
                    childrenByParent[parentId] = siblings;
                }

                siblings.Add(rawItem);
            }
        }

        // Ignore orphaned loyal_level_items keys absent from assort.items
        var loyalLevels = new Dictionary<string, int>(StringComparer.Ordinal);
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(assortRoot, "loyal_level_items", out var loyalObj)
            && loyalObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in loyalObj.EnumerateObject())
            {
                if (itemsById.ContainsKey(prop.Name) && prop.Value.ValueKind != JsonValueKind.Null)
                {
                    loyalLevels[prop.Name] = LoaderJsonHelpers.ParseWholeIntElement(prop.Value, prop.Name);
                }
            }
        }

        // Parse barter_scheme
        var barterByItemId = new Dictionary<string, IReadOnlyList<IReadOnlyList<TraderBarterRequirement>>>(StringComparer.Ordinal);
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(assortRoot, "barter_scheme", out var barterObj)
            && barterObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in barterObj.EnumerateObject())
            {
                if (itemsById.ContainsKey(prop.Name) && prop.Value.ValueKind == JsonValueKind.Array)
                {
                    barterByItemId[prop.Name] = ParseBarterGroups(prop.Value);
                }
            }
        }

        // Parse optional questassort.json (tolerating missing file, e.g. Lightkeeper)
        var questUnlocksByItemId = ReadQuestUnlocks(questAssortPath, itemsById);

        var offers = new List<TraderOffer>(roots.Count);
        foreach (var root in roots)
        {
            var loyaltyLevel = loyalLevels.GetValueOrDefault(root.Id, 1);
            var upd = ParseOfferUpd(root.Upd);
            var children = BuildCanonicalOfferChildren(root.Id, parentPath: string.Empty, childrenByParent, loyalLevels, depth: 1);
            var barterGroups = barterByItemId.GetValueOrDefault(root.Id) ?? [];
            var questUnlocks = questUnlocksByItemId.TryGetValue(root.Id, out var unlocks) ? unlocks : [];

            offers.Add(new TraderOffer(
                RootTpl: root.Tpl,
                LoyaltyLevel: loyaltyLevel,
                Upd: upd,
                Children: children,
                BarterGroups: barterGroups,
                QuestUnlocks: questUnlocks));
        }

        offers.Sort(TraderOfferComparer.Instance);
        return offers;
    }

    private static TraderOfferUpd ParseOfferUpd(JsonElement? updEl)
    {
        if (updEl is not { ValueKind: JsonValueKind.Object } upd)
        {
            return new TraderOfferUpd(null, null, null, null, null, null, null);
        }

        // Ignore runtime BuyRestrictionCurrent
        var buyMax = LoaderJsonHelpers.ReadOptionalIntAllowString(upd, "BuyRestrictionMax", caseInsensitive: true);
        var stack = LoaderJsonHelpers.ParseOptionalStackObjectsCount(upd);
        var unlimited = LoaderJsonHelpers.ReadOptionalBool(upd, "UnlimitedCount", caseInsensitive: true);
        var (dur, maxDur) = LoaderJsonHelpers.ExtractRepairable(upd);
        var fireMode = LoaderJsonHelpers.ExtractFireMode(upd);
        var folded = LoaderJsonHelpers.ExtractFolded(upd);

        return new TraderOfferUpd(buyMax, stack, unlimited, dur, maxDur, fireMode, folded);
    }

    private static List<TraderOfferChild> BuildCanonicalOfferChildren(
        string parentId,
        string parentPath,
        Dictionary<string, List<RawAssortItem>> childrenByParent,
        Dictionary<string, int> loyalLevels,
        int depth)
    {
        if (depth > MaxOfferTreeDepth || !childrenByParent.TryGetValue(parentId, out var rawChildren))
        {
            return [];
        }

        var branches = new List<List<TraderOfferChild>>(rawChildren.Count);
        foreach (var child in rawChildren)
        {
            var slotPath = string.IsNullOrEmpty(parentPath)
                ? child.SlotId
                : $"{parentPath}/{child.SlotId}";

            var stack = LoaderJsonHelpers.ParseStackObjectsCountOrDefault(child.Upd, defaultValue: 1);
            var folded = LoaderJsonHelpers.ExtractFolded(child.Upd);
            int? loyalOverride = loyalLevels.TryGetValue(child.Id, out var lvl) ? lvl : null;

            var node = new TraderOfferChild(slotPath, child.Tpl, stack, folded, loyalOverride);
            var subChildren = !string.Equals(child.Id, parentId, StringComparison.Ordinal)
                ? BuildCanonicalOfferChildren(child.Id, slotPath, childrenByParent, loyalLevels, depth + 1)
                : [];

            var branch = new List<TraderOfferChild>(1 + subChildren.Count) { node };
            branch.AddRange(subChildren);
            branches.Add(branch);
        }

        branches.Sort(static (a, b) => TraderOfferComparer.CompareChildSequences(a, b));

        var flattened = new List<TraderOfferChild>();
        foreach (var branch in branches)
        {
            flattened.AddRange(branch);
        }

        return flattened;
    }

    private static List<IReadOnlyList<TraderBarterRequirement>> ParseBarterGroups(JsonElement outerArr)
    {
        var groups = new List<IReadOnlyList<TraderBarterRequirement>>();
        foreach (var grpEl in outerArr.EnumerateArray())
        {
            if (grpEl.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var reqs = new List<TraderBarterRequirement>();
            foreach (var reqEl in grpEl.EnumerateArray())
            {
                if (reqEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var tplStr = LoaderJsonHelpers.ReadOptionalString(reqEl, "_tpl", caseInsensitive: true);
                if (string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var tpl))
                {
                    continue;
                }

                var count = LoaderJsonHelpers.ReadDoubleAllowString(reqEl, "count", 0.0, caseInsensitive: true);
                var level = LoaderJsonHelpers.ReadOptionalIntAllowString(reqEl, "level", caseInsensitive: true);
                var side = LoaderJsonHelpers.ReadOptionalString(reqEl, "side", caseInsensitive: true);
                var onlyFunc = LoaderJsonHelpers.ReadOptionalBool(reqEl, "onlyFunctional", caseInsensitive: true);

                reqs.Add(new TraderBarterRequirement(tpl, count, level, side, onlyFunc));
            }

            reqs.Sort(TraderOfferComparer.CompareBarterRequirement);
            groups.Add(reqs);
        }

        groups.Sort(TraderOfferComparer.CompareBarterGroup);
        return groups;
    }

    private static Dictionary<string, IReadOnlyList<TraderQuestUnlock>> ReadQuestUnlocks(
        string questAssortPath,
        Dictionary<string, RawAssortItem> itemsById)
    {
        var map = new Dictionary<string, List<TraderQuestUnlock>>(StringComparer.Ordinal);
        if (!File.Exists(questAssortPath))
        {
            return [];
        }

        using var doc = LoaderJsonHelpers.ParseFile(questAssortPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        foreach (var stageProp in doc.RootElement.EnumerateObject())
        {
            if (stageProp.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var stage = stageProp.Name.ToLowerInvariant();
            foreach (var mapping in stageProp.Value.EnumerateObject())
            {
                if (!itemsById.ContainsKey(mapping.Name))
                {
                    continue;
                }

                var questIdStr = mapping.Value.ValueKind == JsonValueKind.String ? mapping.Value.GetString() : null;
                if (string.IsNullOrWhiteSpace(questIdStr) || !MongoId.TryParse(questIdStr, out var questId))
                {
                    continue;
                }

                if (!map.TryGetValue(mapping.Name, out var list))
                {
                    list = [];
                    map[mapping.Name] = list;
                }

                var entry = new TraderQuestUnlock(stage, questId);
                if (!list.Contains(entry))
                {
                    list.Add(entry);
                }
            }
        }

        var result = new Dictionary<string, IReadOnlyList<TraderQuestUnlock>>(map.Count, StringComparer.Ordinal);
        foreach (var (itemId, unlocks) in map)
        {
            unlocks.Sort(TraderOfferComparer.CompareQuestUnlock);
            result[itemId] = unlocks;
        }

        return result;
    }

    private static List<TraderSuit> ReadSuits(string suitsPath)
    {
        // Only suits.json is read; bearsuits.json and usecsuits.json are intentionally skipped
        if (!File.Exists(suitsPath))
        {
            return [];
        }

        using var doc = LoaderJsonHelpers.ParseFile(suitsPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var suits = new List<TraderSuit>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = LoaderJsonHelpers.ReadOptionalString(el, "_id", caseInsensitive: true) ?? string.Empty;
            var suiteStr = LoaderJsonHelpers.ReadOptionalString(el, "suiteId", caseInsensitive: true);
            if (string.IsNullOrWhiteSpace(suiteStr) || !MongoId.TryParse(suiteStr, out var suiteId))
            {
                continue;
            }

            var isActive = LoaderJsonHelpers.ReadOptionalBool(el, "isActive", caseInsensitive: true) ?? false;
            var isHiddenInPvE = LoaderJsonHelpers.ReadOptionalBool(el, "isHiddenInPVE", caseInsensitive: true);
            var externalObtain = LoaderJsonHelpers.ReadOptionalBool(el, "externalObtain", caseInsensitive: true);
            var internalObtain = LoaderJsonHelpers.ReadOptionalBool(el, "internalObtain", caseInsensitive: true);
            var reqs = ReadSuitRequirements(el);

            suits.Add(new TraderSuit(id, suiteId, isActive, isHiddenInPvE, externalObtain, internalObtain, reqs));
        }

        suits.Sort(static (a, b) =>
        {
            var c = a.SuiteId.CompareTo(b.SuiteId);
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        });

        return suits;
    }

    private static TraderSuitRequirements ReadSuitRequirements(JsonElement suitObj)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(suitObj, "requirements", out var req)
            || req.ValueKind != JsonValueKind.Object)
        {
            return new TraderSuitRequirements(0, 0, 0.0, null, null, [], [], [], []);
        }

        var loyalty = LoaderJsonHelpers.ReadIntAllowString(req, "loyaltyLevel", 0, caseInsensitive: true);
        var profileLvl = LoaderJsonHelpers.ReadIntAllowString(req, "profileLevel", 0, caseInsensitive: true);
        var standing = LoaderJsonHelpers.ReadDoubleAllowString(req, "standing", 0.0, caseInsensitive: true);
        var reqTidStr = LoaderJsonHelpers.ReadOptionalString(req, "requiredTid", caseInsensitive: true);
        MongoId? reqTid = !string.IsNullOrWhiteSpace(reqTidStr) && MongoId.TryParse(reqTidStr, out var tid) ? tid : null;
        var prestige = LoaderJsonHelpers.ReadOptionalIntAllowString(req, "prestigeLevel", caseInsensitive: true);

        var questReqs = LoaderJsonHelpers.ReadSortedMongoIdSet(req, "questRequirements", caseInsensitive: true);
        var achReqs = LoaderJsonHelpers.ReadSortedMongoIdSet(req, "achievementRequirements", caseInsensitive: true);

        var itemReqs = new List<SuitItemRequirement>();
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(req, "itemRequirements", out var irArr)
            && irArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var ir in irArr.EnumerateArray())
            {
                var tplStr = LoaderJsonHelpers.ReadOptionalString(ir, "_tpl", caseInsensitive: true);
                if (string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var tpl))
                {
                    continue;
                }

                var count = LoaderJsonHelpers.ReadDoubleAllowString(ir, "count", 0.0, caseInsensitive: true);
                var onlyFunc = LoaderJsonHelpers.ReadOptionalBool(ir, "onlyFunctional", caseInsensitive: true);
                itemReqs.Add(new SuitItemRequirement(tpl, count, onlyFunc));
            }

            itemReqs.Sort(static (a, b) =>
            {
                var c = a.Tpl.CompareTo(b.Tpl);
                if (c != 0)
                {
                    return c;
                }

                c = a.Count.CompareTo(b.Count);
                return c != 0 ? c : Nullable.Compare(a.OnlyFunctional, b.OnlyFunctional);
            });
        }

        var skillReqs = new List<JsonElement>();
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(req, "skillRequirements", out var srArr)
            && srArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var sr in srArr.EnumerateArray())
            {
                skillReqs.Add(LoaderJsonHelpers.CanonicalizeJsonElement(sr));
            }

            skillReqs.Sort(static (a, b) =>
                string.CompareOrdinal(
                    LoaderJsonHelpers.CanonicalJsonText(a),
                    LoaderJsonHelpers.CanonicalJsonText(b)));
        }

        return new TraderSuitRequirements(
            loyalty,
            profileLvl,
            standing,
            reqTid,
            prestige,
            questReqs,
            achReqs,
            itemReqs,
            skillReqs);
    }

    private static List<TraderService> ReadServices(string servicesPath)
    {
        if (!File.Exists(servicesPath))
        {
            return [];
        }

        using var doc = LoaderJsonHelpers.ParseFile(servicesPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var services = new List<TraderService>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var serviceType = LoaderJsonHelpers.ReadOptionalString(el, "serviceType", caseInsensitive: true) ?? string.Empty;
            var itemsToPay = new SortedDictionary<MongoId, double>();
            if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(el, "itemsToPay", out var payObj)
                && payObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in payObj.EnumerateObject())
                {
                    if (MongoId.TryParse(prop.Name, out var itemId) && prop.Value.ValueKind != JsonValueKind.Null)
                    {
                        itemsToPay[itemId] = LoaderJsonHelpers.ParseDoubleElement(prop.Value, prop.Name);
                    }
                }
            }

            var itemsToReceive = LoaderJsonHelpers.ReadSortedMongoIdSet(el, "itemsToReceive", caseInsensitive: true);
            var reqs = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(el, "requirements", out var reqEl)
                && reqEl.ValueKind == JsonValueKind.Object
                ? LoaderJsonHelpers.CanonicalizeJsonElement(reqEl)
                : EmptyObjectElement;

            services.Add(new TraderService(serviceType, itemsToPay, itemsToReceive, reqs));
        }

        services.Sort(static (a, b) => string.CompareOrdinal(a.ServiceType, b.ServiceType));
        return services;
    }

    private static JsonElement CreateEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }

    private readonly record struct RawAssortItem(
        string Id,
        MongoId Tpl,
        string? ParentId,
        string SlotId,
        JsonElement? Upd);
}

internal sealed class TraderOfferComparer : IComparer<TraderOffer>
{
    public static readonly TraderOfferComparer Instance = new();

    public int Compare(TraderOffer? x, TraderOffer? y)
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

        c = x.LoyaltyLevel.CompareTo(y.LoyaltyLevel);
        if (c != 0)
        {
            return c;
        }

        c = CompareUpd(x.Upd, y.Upd);
        if (c != 0)
        {
            return c;
        }

        c = CompareQuestUnlockSequences(x.QuestUnlocks, y.QuestUnlocks);
        if (c != 0)
        {
            return c;
        }

        c = CompareBarterGroupSequences(x.BarterGroups, y.BarterGroups);
        return c != 0 ? c : CompareChildSequences(x.Children, y.Children);
    }

    public static int CompareBarterRequirement(TraderBarterRequirement a, TraderBarterRequirement b)
    {
        var c = a.Tpl.CompareTo(b.Tpl);
        if (c != 0)
        {
            return c;
        }

        c = a.Count.CompareTo(b.Count);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.Level, b.Level);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(a.Side, b.Side);
        return c != 0 ? c : Nullable.Compare(a.OnlyFunctional, b.OnlyFunctional);
    }

    public static int CompareBarterGroup(
        IReadOnlyList<TraderBarterRequirement> a,
        IReadOnlyList<TraderBarterRequirement> b)
    {
        var min = Math.Min(a.Count, b.Count);
        for (var i = 0; i < min; i++)
        {
            var c = CompareBarterRequirement(a[i], b[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count);
    }

    public static int CompareQuestUnlock(TraderQuestUnlock a, TraderQuestUnlock b)
    {
        var c = string.CompareOrdinal(a.Stage, b.Stage);
        return c != 0 ? c : a.QuestId.CompareTo(b.QuestId);
    }

    public static int CompareChildSequences(IReadOnlyList<TraderOfferChild> a, IReadOnlyList<TraderOfferChild> b)
    {
        var min = Math.Min(a.Count, b.Count);
        for (var i = 0; i < min; i++)
        {
            var c = CompareChild(a[i], b[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count);
    }

    private static int CompareChild(TraderOfferChild a, TraderOfferChild b)
    {
        var c = string.CompareOrdinal(a.ParentSlotPath, b.ParentSlotPath);
        if (c != 0)
        {
            return c;
        }

        c = a.Tpl.CompareTo(b.Tpl);
        if (c != 0)
        {
            return c;
        }

        c = a.StackCount.CompareTo(b.StackCount);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.Folded, b.Folded);
        return c != 0 ? c : Nullable.Compare(a.LoyalLevelOverride, b.LoyalLevelOverride);
    }

    private static int CompareUpd(TraderOfferUpd a, TraderOfferUpd b)
    {
        var c = Nullable.Compare(a.BuyRestrictionMax, b.BuyRestrictionMax);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.StackObjectsCount, b.StackObjectsCount);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.UnlimitedCount, b.UnlimitedCount);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.RepairableDurability, b.RepairableDurability);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.RepairableMaxDurability, b.RepairableMaxDurability);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(a.FireMode, b.FireMode);
        return c != 0 ? c : Nullable.Compare(a.Folded, b.Folded);
    }

    private static int CompareQuestUnlockSequences(
        IReadOnlyList<TraderQuestUnlock> a,
        IReadOnlyList<TraderQuestUnlock> b)
    {
        var min = Math.Min(a.Count, b.Count);
        for (var i = 0; i < min; i++)
        {
            var c = CompareQuestUnlock(a[i], b[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count);
    }

    private static int CompareBarterGroupSequences(
        IReadOnlyList<IReadOnlyList<TraderBarterRequirement>> a,
        IReadOnlyList<IReadOnlyList<TraderBarterRequirement>> b)
    {
        var min = Math.Min(a.Count, b.Count);
        for (var i = 0; i < min; i++)
        {
            var c = CompareBarterGroup(a[i], b[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count);
    }
}
