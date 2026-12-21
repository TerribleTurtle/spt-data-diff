using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Resolution;

namespace SptDataDiff.Core.Impact;

public static partial class ImpactAnalyzer
{
    private const int MaxConditionRecursionDepth = 16;

    private static readonly string[] ItemSubSlotArrayNames =
    [
        "Slots",
        "Grids",
        "Chambers",
        "StackSlots",
        "Cartridges",
    ];

    public static bool ContainsSnapshotCatalogId(SptSnapshot snapshot, MongoId id)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return snapshot.Items.ContainsKey(id)
            || snapshot.Customization.ContainsKey(id)
            || snapshot.Quests.ContainsKey(id)
            || snapshot.Traders.ContainsKey(id)
            || snapshot.Economy.HandbookCategories.ContainsKey(id)
            || snapshot.Hideout.Areas.ContainsKey(id)
            || snapshot.Hideout.Recipes.ContainsKey(id)
            || snapshot.Hideout.ScavRecipes.ContainsKey(id)
            || snapshot.Hideout.CustomisationGlobals.ContainsKey(id)
            || snapshot.Hideout.CustomisationSlots.ContainsKey(id)
            || snapshot.Globals.ItemPresets.ContainsKey(id)
            || HasLocationBaseId(snapshot, id)
            || HasTraderSuitId(snapshot, id)
            || HasStoryChapterId(snapshot, id)
            || HasQuestConditionId(snapshot, id)
            || HasQuestVariableId(snapshot, id)
            || HasItemSlotId(snapshot, id)
            || HasItemPrototypeId(snapshot, id)
            || HasConfigCatalogId(snapshot, id);
    }

    private static Dictionary<MongoId, (string EntityKind, string DisplayName)> BuildEntityCatalog(
        SptSnapshot snapshot,
        SptNameResolver names)
    {
        var catalog = new Dictionary<MongoId, (string EntityKind, string DisplayName)>();

        // 1a. Item sub-slot _id arrays (Slots, Grids, Chambers, StackSlots, Cartridges)
        foreach (var (itemId, tpl) in snapshot.Items)
        {
            CollectItemSubSlotsIntoCatalog(itemId, tpl.Props, names, catalog);
        }

        // 1b. Quest conditions (all 4 stages + recursive counter/visibility conditions) and StoryChapterId
        foreach (var (questId, quest) in snapshot.Quests)
        {
            if (quest.StoryChapterId is { } chapterId)
            {
                catalog.TryAdd(chapterId, ("StoryChapter", names.GetQuestName(chapterId)));
            }

            var questName = names.GetQuestName(questId);
            CollectQuestConditionsIntoCatalog(quest.Conditions.AvailableForStart, questName, catalog, depth: 0);
            CollectQuestConditionsIntoCatalog(quest.Conditions.AvailableForFinish, questName, catalog, depth: 0);
            CollectQuestConditionsIntoCatalog(quest.Conditions.Fail, questName, catalog, depth: 0);
            CollectQuestConditionsIntoCatalog(quest.Conditions.AutoStart, questName, catalog, depth: 0);
            CollectQuestVariablesIntoCatalog(quest, questName, catalog);
        }

        // 1c. Item, customization, and nested slot/grid/stackslot prototypes (_proto) — overwritten below when an ID is also a top-level entity
        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.ProtoId is { } protoId)
            {
                catalog.TryAdd(protoId, ("ItemPrototype", ResolveConfigIdName(snapshot, protoId)));
            }

            CollectItemPrototypeIdsIntoCatalog(tpl.Props, snapshot, catalog);
        }

        foreach (var cust in snapshot.Customization.Values)
        {
            if (cust.ProtoId is { } protoId)
            {
                catalog.TryAdd(protoId, ("ItemPrototype", ResolveConfigIdName(snapshot, protoId)));
            }

            CollectItemPrototypeIdsIntoCatalog(cust.Props, snapshot, catalog);
        }

        // 2. Suits
        foreach (var trader in snapshot.Traders.Values)
        {
            foreach (var suit in trader.Suits)
            {
                var suitName = names.GetSuitName(suit.SuiteId);
                catalog[suit.SuiteId] = ("Suit", suitName);
                if (MongoId.TryParse(suit.Id, out var offerSuitId))
                {
                    catalog.TryAdd(offerSuitId, ("Suit", suitName));
                }
            }
        }

        // 3. Handbook categories
        foreach (var catId in snapshot.Economy.HandbookCategories.Keys)
        {
            catalog[catId] = ("HandbookCategory", names.GetHandbookCategoryName(catId));
        }

        // 4. Locations
        foreach (var loc in snapshot.Locations.Values)
        {
            if (MongoId.TryParse(loc.Base.BaseId, out var locId))
            {
                catalog[locId] = ("Location", names.GetLocationName(loc.MapKey));
            }
        }

        // 5. Traders
        foreach (var traderId in snapshot.Traders.Keys)
        {
            catalog[traderId] = ("Trader", names.GetTraderName(traderId));
        }

        // 6. Quests
        foreach (var questId in snapshot.Quests.Keys)
        {
            catalog[questId] = ("Quest", names.GetQuestName(questId));
        }

        // 6b. Hideout areas, recipes (crafting + scav case), and customisations (globals + slots)
        foreach (var (areaId, area) in snapshot.Hideout.Areas)
        {
            catalog[areaId] = ("HideoutArea", names.GetHideoutAreaName(area.Type));
        }

        foreach (var (recipeId, recipe) in snapshot.Hideout.Recipes)
        {
            catalog[recipeId] = ("HideoutRecipe", $"{names.GetItemName(recipe.EndProduct)} ({names.GetHideoutAreaName(recipe.AreaType)})");
        }

        foreach (var scavId in snapshot.Hideout.ScavRecipes.Keys)
        {
            catalog[scavId] = ("HideoutRecipe", $"Scav Case Recipe ({scavId.Value})");
        }

        foreach (var (custId, cust) in snapshot.Hideout.CustomisationGlobals)
        {
            var label = cust.ItemId is { } iid
                ? names.GetItemName(iid)
                : cust.SystemName;
            catalog[custId] = ("HideoutCustomisation", string.IsNullOrWhiteSpace(label) ? custId.Value : label);
        }

        foreach (var (slotId, slot) in snapshot.Hideout.CustomisationSlots)
        {
            var label = string.IsNullOrWhiteSpace(slot.SystemName)
                ? slotId.Value
                : $"{slot.SystemName} ({names.GetHideoutAreaName(slot.AreaTypeId)})";
            catalog[slotId] = ("HideoutCustomisation", label);
        }

        // 6c. Globals ItemPresets
        foreach (var (presetId, preset) in snapshot.Globals.ItemPresets)
        {
            var label = !string.IsNullOrWhiteSpace(preset.Name)
                ? preset.Name
                : (preset.RootTpl is { } rt ? $"{names.GetItemName(rt)} preset" : presetId.Value);
            catalog[presetId] = ("ItemPreset", label);
        }

        // 6d. Customization templates & category nodes
        foreach (var (custId, cust) in snapshot.Customization)
        {
            var kind = string.Equals(cust.Type, "Node", StringComparison.OrdinalIgnoreCase)
                ? "CustomizationNode"
                : "Customization";
            catalog[custId] = (kind, names.GetCustomizationName(custId));
        }

        // 7. Items & Nodes (highest priority)
        foreach (var (itemId, tpl) in snapshot.Items)
        {
            var kind = string.Equals(tpl.Type, "Node", StringComparison.OrdinalIgnoreCase) ? "Node" : "Item";
            catalog[itemId] = (kind, names.GetItemName(itemId));
        }

        // 8. Configs (lowest priority fallback via TryAdd so every typed entity above wins when shared; canonicalize first to strip ephemeral _items/_parent IDs)
        foreach (var (cfgName, rawCfg) in snapshot.Configs)
        {
            var canonicalCfg = ConfigsDiffEngine.CanonicalizeConfig(cfgName, rawCfg);
            CollectConfigIdsIntoCatalog(canonicalCfg, snapshot, catalog);
        }

        return catalog;
    }

    private static bool IsEntityPresentInDomain(
        SptSnapshot snapshot,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog,
        string entityKind,
        MongoId id) =>
        entityKind switch
        {
            "Item" or "Node" => snapshot.Items.ContainsKey(id),
            "Customization" or "CustomizationNode" => snapshot.Customization.ContainsKey(id),
            "ItemSlot" => HasItemSlotId(snapshot, id),
            "Quest" => snapshot.Quests.ContainsKey(id),
            "QuestCondition" => HasQuestConditionId(snapshot, id),
            "QuestVariable" => HasQuestVariableId(snapshot, id),
            "StoryChapter" => HasStoryChapterId(snapshot, id),
            "Trader" => snapshot.Traders.ContainsKey(id),
            "HandbookCategory" => snapshot.Economy.HandbookCategories.ContainsKey(id),
            "Location" => HasLocationBaseId(snapshot, id),
            "Suit" => HasTraderSuitId(snapshot, id)
                || snapshot.Customization.ContainsKey(id),
            "HideoutArea" => snapshot.Hideout.Areas.ContainsKey(id),
            "HideoutRecipe" => snapshot.Hideout.Recipes.ContainsKey(id) || snapshot.Hideout.ScavRecipes.ContainsKey(id),
            "HideoutCustomisation" => snapshot.Hideout.CustomisationGlobals.ContainsKey(id)
                || snapshot.Hideout.CustomisationSlots.ContainsKey(id),
            "ItemPreset" => snapshot.Globals.ItemPresets.ContainsKey(id),
            "ItemPrototype" => HasItemPrototypeId(snapshot, id),
            _ => catalog.ContainsKey(id),
        };

    private static void CollectConfigIdsIntoCatalog(
        JsonElement element,
        SptSnapshot snapshot,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name.Length == MongoId.HexLength && MongoId.TryParse(prop.Name, out var keyId))
                    {
                        catalog.TryAdd(keyId, ("Config", ResolveConfigIdName(snapshot, keyId)));
                    }

                    CollectConfigIdsIntoCatalog(prop.Value, snapshot, catalog);
                }

                break;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectConfigIdsIntoCatalog(child, snapshot, catalog);
                }

                break;

            case JsonValueKind.String:
            {
                var raw = element.GetString();
                if (raw is { Length: MongoId.HexLength } && MongoId.TryParse(raw, out var valId))
                {
                    catalog.TryAdd(valId, ("Config", ResolveConfigIdName(snapshot, valId)));
                }

                break;
            }
        }
    }

    private static bool HasLocationBaseId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var loc in snapshot.Locations.Values)
        {
            if (MongoId.TryParse(loc.Base.BaseId, out var locId) && locId == id)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasTraderSuitId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var trader in snapshot.Traders.Values)
        {
            foreach (var suit in trader.Suits)
            {
                if (suit.SuiteId == id || (MongoId.TryParse(suit.Id, out var offerSuitId) && offerSuitId == id))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasConfigCatalogId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var (cfgName, rawCfg) in snapshot.Configs)
        {
            var canonicalCfg = ConfigsDiffEngine.CanonicalizeConfig(cfgName, rawCfg);
            if (ElementContainsConfigCatalogId(canonicalCfg, id))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ElementContainsConfigCatalogId(JsonElement element, MongoId id)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if ((prop.Name.Length == MongoId.HexLength
                            && MongoId.TryParse(prop.Name, out var keyId)
                            && keyId == id)
                        || ElementContainsConfigCatalogId(prop.Value, id))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    if (ElementContainsConfigCatalogId(child, id))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.String:
                return element.GetString() is { Length: MongoId.HexLength } raw
                    && MongoId.TryParse(raw, out var valId)
                    && valId == id;

            default:
                return false;
        }
    }

    private static void CollectItemPrototypeIdsIntoCatalog(
        JsonElement element,
        SptSnapshot snapshot,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "_proto", StringComparison.Ordinal)
                        && prop.Value.ValueKind == JsonValueKind.String
                        && prop.Value.GetString() is { Length: MongoId.HexLength } rawProto
                        && MongoId.TryParse(rawProto, out var protoId))
                    {
                        catalog.TryAdd(protoId, ("ItemPrototype", ResolveConfigIdName(snapshot, protoId)));
                    }
                    else
                    {
                        CollectItemPrototypeIdsIntoCatalog(prop.Value, snapshot, catalog);
                    }
                }

                break;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectItemPrototypeIdsIntoCatalog(child, snapshot, catalog);
                }

                break;
        }
    }

    private static bool HasItemPrototypeId(SptSnapshot snapshot, MongoId id)
    {
        if (snapshot.Items.ContainsKey(id) || snapshot.Customization.ContainsKey(id))
        {
            return true;
        }

        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.ProtoId == id || ElementContainsPrototypeId(tpl.Props, id))
            {
                return true;
            }
        }

        foreach (var cust in snapshot.Customization.Values)
        {
            if (cust.ProtoId == id || ElementContainsPrototypeId(cust.Props, id))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectItemSubSlotsIntoCatalog(
        MongoId itemId,
        JsonElement props,
        SptNameResolver names,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        if (props.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string? itemDisplayName = null;
        foreach (var arrayName in ItemSubSlotArrayNames)
        {
            if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(props, arrayName, out var arrEl)
                || arrEl.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var slotEl in arrEl.EnumerateArray())
            {
                if (slotEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var rawId = LoaderJsonHelpers.ReadOptionalString(slotEl, "_id");
                if (rawId is not { Length: MongoId.HexLength } || !MongoId.TryParse(rawId, out var slotId))
                {
                    continue;
                }

                itemDisplayName ??= names.GetItemName(itemId);
                var rawSlotName = LoaderJsonHelpers.ReadOptionalString(slotEl, "_name");
                var slotLabel = !string.IsNullOrWhiteSpace(rawSlotName) ? rawSlotName : arrayName;
                catalog.TryAdd(slotId, ("ItemSlot", $"{itemDisplayName} ({slotLabel})"));
            }
        }
    }

    private static bool HasItemSlotId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var tpl in snapshot.Items.Values)
        {
            if (tpl.Props.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var arrayName in ItemSubSlotArrayNames)
            {
                if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(tpl.Props, arrayName, out var arrEl)
                    || arrEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var slotEl in arrEl.EnumerateArray())
                {
                    if (slotEl.ValueKind == JsonValueKind.Object
                        && LoaderJsonHelpers.ReadOptionalString(slotEl, "_id") is { Length: MongoId.HexLength } rawId
                        && MongoId.TryParse(rawId, out var slotId)
                        && slotId == id)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static void CollectQuestConditionsIntoCatalog(
        IReadOnlyList<QuestCondition> conditions,
        string questName,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog,
        int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return;
        }

        foreach (var cond in conditions)
        {
            if (cond.Id is { Length: MongoId.HexLength } && MongoId.TryParse(cond.Id, out var condId))
            {
                var label = !string.IsNullOrWhiteSpace(cond.ConditionType)
                    ? $"{questName} ({cond.ConditionType})"
                    : questName;
                catalog.TryAdd(condId, ("QuestCondition", label));
            }

            if (cond.CounterConditions.Count > 0)
            {
                CollectQuestConditionsIntoCatalog(cond.CounterConditions, questName, catalog, depth + 1);
            }

            if (cond.VisibilityConditions.Count > 0)
            {
                CollectQuestConditionsIntoCatalog(cond.VisibilityConditions, questName, catalog, depth + 1);
            }
        }
    }

    private static bool HasQuestConditionId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var quest in snapshot.Quests.Values)
        {
            if (ConditionListContainsId(quest.Conditions.AvailableForStart, id, depth: 0)
                || ConditionListContainsId(quest.Conditions.AvailableForFinish, id, depth: 0)
                || ConditionListContainsId(quest.Conditions.Fail, id, depth: 0)
                || ConditionListContainsId(quest.Conditions.AutoStart, id, depth: 0))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ConditionListContainsId(IReadOnlyList<QuestCondition> conditions, MongoId id, int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return false;
        }

        foreach (var cond in conditions)
        {
            if (cond.Id is { Length: MongoId.HexLength }
                && MongoId.TryParse(cond.Id, out var condId)
                && condId == id)
            {
                return true;
            }

            if ((cond.CounterConditions.Count > 0 && ConditionListContainsId(cond.CounterConditions, id, depth + 1))
                || (cond.VisibilityConditions.Count > 0 && ConditionListContainsId(cond.VisibilityConditions, id, depth + 1)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasStoryChapterId(SptSnapshot snapshot, MongoId id)
    {
        if (snapshot.Quests.ContainsKey(id))
        {
            return true;
        }

        foreach (var quest in snapshot.Quests.Values)
        {
            if (quest.StoryChapterId == id)
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectQuestVariablesIntoCatalog(
        QuestEntry quest,
        string questName,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        var label = $"{questName} (GlobalVariable)";
        CollectConditionQuestVariables(quest.Conditions.AvailableForStart, label, catalog, depth: 0);
        CollectConditionQuestVariables(quest.Conditions.AvailableForFinish, label, catalog, depth: 0);
        CollectConditionQuestVariables(quest.Conditions.Fail, label, catalog, depth: 0);
        CollectConditionQuestVariables(quest.Conditions.AutoStart, label, catalog, depth: 0);
        CollectRewardQuestVariables(quest.Rewards.Started, label, catalog);
        CollectRewardQuestVariables(quest.Rewards.Success, label, catalog);
        CollectRewardQuestVariables(quest.Rewards.Fail, label, catalog);
    }

    private static void CollectConditionQuestVariables(
        IReadOnlyList<QuestCondition> conditions,
        string label,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog,
        int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return;
        }

        foreach (var cond in conditions)
        {
            if (string.Equals(cond.ConditionType, "GlobalVariableValue", StringComparison.Ordinal))
            {
                foreach (var target in cond.Targets)
                {
                    if (target is { Length: MongoId.HexLength } && MongoId.TryParse(target, out var varId))
                    {
                        catalog.TryAdd(varId, ("QuestVariable", label));
                    }
                }
            }

            if (cond.CounterConditions.Count > 0)
            {
                CollectConditionQuestVariables(cond.CounterConditions, label, catalog, depth + 1);
            }

            if (cond.VisibilityConditions.Count > 0)
            {
                CollectConditionQuestVariables(cond.VisibilityConditions, label, catalog, depth + 1);
            }
        }
    }

    private static void CollectRewardQuestVariables(
        IReadOnlyList<QuestReward> rewards,
        string label,
        Dictionary<MongoId, (string EntityKind, string DisplayName)> catalog)
    {
        foreach (var reward in rewards)
        {
            if (string.Equals(reward.Type, "GlobalVariable", StringComparison.Ordinal)
                && reward.Target is { Length: MongoId.HexLength }
                && MongoId.TryParse(reward.Target, out var varId))
            {
                catalog.TryAdd(varId, ("QuestVariable", label));
            }
        }
    }

    private static bool HasQuestVariableId(SptSnapshot snapshot, MongoId id)
    {
        foreach (var quest in snapshot.Quests.Values)
        {
            if (ConditionListContainsQuestVariableId(quest.Conditions.AvailableForStart, id, depth: 0)
                || ConditionListContainsQuestVariableId(quest.Conditions.AvailableForFinish, id, depth: 0)
                || ConditionListContainsQuestVariableId(quest.Conditions.Fail, id, depth: 0)
                || ConditionListContainsQuestVariableId(quest.Conditions.AutoStart, id, depth: 0)
                || RewardListContainsQuestVariableId(quest.Rewards.Started, id)
                || RewardListContainsQuestVariableId(quest.Rewards.Success, id)
                || RewardListContainsQuestVariableId(quest.Rewards.Fail, id))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ConditionListContainsQuestVariableId(IReadOnlyList<QuestCondition> conditions, MongoId id, int depth)
    {
        if (depth > MaxConditionRecursionDepth)
        {
            return false;
        }

        foreach (var cond in conditions)
        {
            if (string.Equals(cond.ConditionType, "GlobalVariableValue", StringComparison.Ordinal))
            {
                foreach (var target in cond.Targets)
                {
                    if (target is { Length: MongoId.HexLength }
                        && MongoId.TryParse(target, out var varId)
                        && varId == id)
                    {
                        return true;
                    }
                }
            }

            if ((cond.CounterConditions.Count > 0 && ConditionListContainsQuestVariableId(cond.CounterConditions, id, depth + 1))
                || (cond.VisibilityConditions.Count > 0 && ConditionListContainsQuestVariableId(cond.VisibilityConditions, id, depth + 1)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool RewardListContainsQuestVariableId(IReadOnlyList<QuestReward> rewards, MongoId id)
    {
        foreach (var reward in rewards)
        {
            if (string.Equals(reward.Type, "GlobalVariable", StringComparison.Ordinal)
                && reward.Target is { Length: MongoId.HexLength }
                && MongoId.TryParse(reward.Target, out var varId)
                && varId == id)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ElementContainsPrototypeId(JsonElement element, MongoId id)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "_proto", StringComparison.Ordinal)
                        && prop.Value.ValueKind == JsonValueKind.String
                        && prop.Value.GetString() is { Length: MongoId.HexLength } rawProto
                        && MongoId.TryParse(rawProto, out var protoId))
                    {
                        if (protoId == id)
                        {
                            return true;
                        }
                    }
                    else if (ElementContainsPrototypeId(prop.Value, id))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    if (ElementContainsPrototypeId(child, id))
                    {
                        return true;
                    }
                }

                return false;

            default:
                return false;
        }
    }

    private static string ResolveConfigIdName(SptSnapshot snapshot, MongoId id)
    {
        if (snapshot.Locales.TryGetValue($"{id.Value} Name", out var upper) && !string.IsNullOrWhiteSpace(upper))
        {
            return upper;
        }

        if (snapshot.Locales.TryGetValue($"{id.Value} name", out var lower) && !string.IsNullOrWhiteSpace(lower))
        {
            return lower;
        }

        if (snapshot.Locales.TryGetValue(id.Value, out var bare) && !string.IsNullOrWhiteSpace(bare))
        {
            return bare;
        }

        return id.Value;
    }
}
