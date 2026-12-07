using System.Collections.Frozen;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Resolution;

public sealed class SptNameResolver
{
    private readonly SptSnapshot _snapshot;
    private readonly FrozenDictionary<string, string> _locationNamesByMapKey;
    private readonly FrozenDictionary<string, string> _locationNamesByBaseId;

    public SptNameResolver(SptSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
        (_locationNamesByMapKey, _locationNamesByBaseId) = BuildLocationMaps(snapshot);
    }

    public string GetItemName(MongoId id)
    {
        if (TryGetLocale($"{id.Value} Name", out var enName))
        {
            return enName;
        }

        if (_snapshot.Items.TryGetValue(id, out var item) && !string.IsNullOrWhiteSpace(item.Name))
        {
            return item.Name;
        }

        return id.Value;
    }

    public string GetItemShortName(MongoId id)
    {
        if (TryGetLocale($"{id.Value} ShortName", out var shortName))
        {
            return shortName;
        }

        return GetItemName(id);
    }

    public string GetCustomizationName(MongoId id)
    {
        if (TryGetLocale($"{id.Value} Name", out var enName))
        {
            return enName;
        }

        if (TryGetLocale($"{id.Value} name", out var lowerName))
        {
            return lowerName;
        }

        if (_snapshot.Customization.TryGetValue(id, out var cust))
        {
            if (!string.IsNullOrWhiteSpace(cust.Name))
            {
                return cust.Name;
            }

            if (cust.Props.ValueKind == System.Text.Json.JsonValueKind.Object
                && Loading.LoaderJsonHelpers.ReadOptionalString(cust.Props, "Name") is { } propName
                && !string.IsNullOrWhiteSpace(propName))
            {
                return propName;
            }
        }

        return id.Value;
    }

    public string GetTraderName(MongoId id)
    {
        if (TryGetLocale($"{id.Value} Nickname", out var nickname))
        {
            return nickname;
        }

        if (_snapshot.Traders.TryGetValue(id, out var trader) && !string.IsNullOrWhiteSpace(trader.Base.Nickname))
        {
            return trader.Base.Nickname;
        }

        return id.Value;
    }

    public string GetHideoutAreaName(int areaType)
    {
        var localeKey = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"hideout_area_{areaType}_name");
        if (TryGetLocale(localeKey, out var areaName))
        {
            return areaName;
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Area {areaType}");
    }

    public string GetLocationName(string mapKey)
    {
        ArgumentNullException.ThrowIfNull(mapKey);
        if (_locationNamesByMapKey.TryGetValue(mapKey, out var byMap))
        {
            return byMap;
        }

        if (_locationNamesByBaseId.TryGetValue(mapKey, out var byBaseId))
        {
            return byBaseId;
        }

        return mapKey;
    }

    public string ResolveQuestLocation(string questLocation)
    {
        ArgumentNullException.ThrowIfNull(questLocation);
        if (string.Equals(questLocation, "any", StringComparison.OrdinalIgnoreCase))
        {
            return "Any";
        }

        if (string.Equals(questLocation, "marathon", StringComparison.OrdinalIgnoreCase))
        {
            return "Marathon";
        }

        if (_locationNamesByBaseId.TryGetValue(questLocation, out var byBaseId))
        {
            return byBaseId;
        }

        if (_locationNamesByMapKey.TryGetValue(questLocation, out var byMapKey))
        {
            return byMapKey;
        }

        if (TryGetLocale($"{questLocation} Name", out var fromLocale))
        {
            return fromLocale;
        }

        return questLocation;
    }

    public string GetQuestName(MongoId id)
    {
        if (_snapshot.Quests.TryGetValue(id, out var quest))
        {
            if (!string.IsNullOrWhiteSpace(quest.NameLocaleKey)
                && TryGetLocale(quest.NameLocaleKey, out var byLocaleKey))
            {
                return byLocaleKey;
            }

            if (TryGetLocale($"{id.Value} name", out var byLowerId))
            {
                return byLowerId;
            }

            if (TryGetLocale($"{id.Value} Name", out var byUpperId))
            {
                return byUpperId;
            }

            if (!string.IsNullOrWhiteSpace(quest.RawQuestName))
            {
                return quest.RawQuestName;
            }
        }
        else if (TryGetLocale($"{id.Value} name", out var orphanLower))
        {
            return orphanLower;
        }
        else if (TryGetLocale($"{id.Value} Name", out var orphanUpper))
        {
            return orphanUpper;
        }

        return id.Value;
    }

    public string GetHandbookCategoryName(MongoId id)
    {
        if (TryGetLocale(id.Value, out var bare))
        {
            return bare;
        }

        if (TryGetLocale($"{id.Value} Name", out var named))
        {
            return named;
        }

        return id.Value;
    }

    public string GetSuitName(MongoId suiteId)
    {
        if (TryGetLocale($"{suiteId.Value} Name", out var suitName))
        {
            return suitName;
        }

        return suiteId.Value;
    }

    public string GetRewardTargetName(string rewardType, string target)
    {
        ArgumentNullException.ThrowIfNull(rewardType);
        ArgumentNullException.ThrowIfNull(target);

        if (string.IsNullOrWhiteSpace(target))
        {
            return target;
        }

        if (string.Equals(rewardType, "Achievement", StringComparison.Ordinal))
        {
            if (TryGetLocale($"{target} name", out var achLower))
            {
                return achLower;
            }

            if (TryGetLocale($"{target} Name", out var achUpper))
            {
                return achUpper;
            }

            return target;
        }

        if (string.Equals(rewardType, "CustomizationDirect", StringComparison.Ordinal))
        {
            if (TryGetLocale($"{target} Name", out var custUpper))
            {
                return custUpper;
            }

            if (TryGetLocale($"{target} name", out var custLower))
            {
                return custLower;
            }

            if (MongoId.TryParse(target, out var custId) && _snapshot.Customization.ContainsKey(custId))
            {
                return GetCustomizationName(custId);
            }

            return target;
        }

        if (string.Equals(rewardType, "LocationUnlock", StringComparison.Ordinal))
        {
            return ResolveQuestLocation(target);
        }

        if (rewardType is "TraderStanding" or "TraderStandingRestore" or "TraderUnlock" or "TraderDialogueUnlock"
            && MongoId.TryParse(target, out var traderId))
        {
            return GetTraderName(traderId);
        }

        if (TryGetLocale($"{target} Name", out var genericUpper))
        {
            return genericUpper;
        }

        if (TryGetLocale($"{target} name", out var genericLower))
        {
            return genericLower;
        }

        if (TryGetLocale(target, out var genericBare))
        {
            return genericBare;
        }

        if (MongoId.TryParse(target, out var itemId) && _snapshot.Items.ContainsKey(itemId))
        {
            return GetItemName(itemId);
        }

        return target;
    }

    public string GetConditionTargetName(string conditionType, string target)
    {
        ArgumentNullException.ThrowIfNull(conditionType);
        ArgumentNullException.ThrowIfNull(target);

        if (string.IsNullOrWhiteSpace(target))
        {
            return target;
        }

        if (conditionType is "CompletableItem" or "HandoverItem" or "FindItem" or "LeaveItemAtLocation" or "WeaponAssembly"
            && MongoId.TryParse(target, out var condItemId))
        {
            return GetItemName(condItemId);
        }

        if (string.Equals(conditionType, "Quest", StringComparison.Ordinal)
            && MongoId.TryParse(target, out var condQuestId))
        {
            return GetQuestName(condQuestId);
        }

        if (conditionType is "TraderLoyalty" or "TraderStanding"
            && MongoId.TryParse(target, out var condTraderId))
        {
            return GetTraderName(condTraderId);
        }

        if (string.Equals(conditionType, "Location", StringComparison.Ordinal))
        {
            return ResolveQuestLocation(target);
        }

        if (MongoId.TryParse(target, out var parsedId))
        {
            if (_snapshot.Items.ContainsKey(parsedId))
            {
                return GetItemName(parsedId);
            }

            if (_snapshot.Customization.ContainsKey(parsedId))
            {
                return GetCustomizationName(parsedId);
            }

            if (_snapshot.Quests.ContainsKey(parsedId))
            {
                return GetQuestName(parsedId);
            }

            if (_snapshot.Traders.ContainsKey(parsedId))
            {
                return GetTraderName(parsedId);
            }

            if (_locationNamesByBaseId.TryGetValue(parsedId.Value, out var locById))
            {
                return locById;
            }

            if (TryGetLocale($"{parsedId.Value} Name", out var idUpper))
            {
                return idUpper;
            }

            if (TryGetLocale($"{parsedId.Value} name", out var idLower))
            {
                return idLower;
            }

            if (TryGetLocale($"{parsedId.Value} Nickname", out var idNick))
            {
                return idNick;
            }
        }

        if (TryGetLocale(target, out var bare))
        {
            return bare;
        }

        return target;
    }

    private bool TryGetLocale(string key, out string value)
    {
        if (_snapshot.Locales.TryGetValue(key, out var rawVal) && !string.IsNullOrWhiteSpace(rawVal))
        {
            value = rawVal;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private (FrozenDictionary<string, string> ByMapKey, FrozenDictionary<string, string> ByBaseId) BuildLocationMaps(
        SptSnapshot snapshot)
    {
        var orderedKeys = snapshot.Locations.Keys.Order(StringComparer.Ordinal).ToArray();
        var rawDisplayByMapKey = new Dictionary<string, string>(orderedKeys.Length, StringComparer.Ordinal);
        var nameFrequency = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var mapKey in orderedKeys)
        {
            var locBase = snapshot.Locations[mapKey].Base;
            string rawDisplay;
            if (!string.IsNullOrWhiteSpace(locBase.BaseId)
                && TryGetLocale($"{locBase.BaseId} Name", out var localeName))
            {
                rawDisplay = localeName;
            }
            else if (!string.IsNullOrWhiteSpace(locBase.RawName))
            {
                rawDisplay = locBase.RawName;
            }
            else if (!string.IsNullOrWhiteSpace(locBase.Id))
            {
                rawDisplay = locBase.Id;
            }
            else
            {
                rawDisplay = mapKey;
            }

            rawDisplayByMapKey[mapKey] = rawDisplay;
            nameFrequency[rawDisplay] = nameFrequency.GetValueOrDefault(rawDisplay) + 1;
        }

        var byMapKey = new Dictionary<string, string>(orderedKeys.Length, StringComparer.Ordinal);
        var byBaseId = new Dictionary<string, string>(orderedKeys.Length, StringComparer.Ordinal);

        foreach (var mapKey in orderedKeys)
        {
            var locBase = snapshot.Locations[mapKey].Base;
            var rawDisplay = rawDisplayByMapKey[mapKey];
            var resolved = nameFrequency[rawDisplay] > 1
                ? $"{rawDisplay} ({mapKey})"
                : rawDisplay;

            byMapKey[mapKey] = resolved;
            if (!string.IsNullOrWhiteSpace(locBase.BaseId))
            {
                byBaseId.TryAdd(locBase.BaseId, resolved);
            }
        }

        return (
            byMapKey.ToFrozenDictionary(StringComparer.Ordinal),
            byBaseId.ToFrozenDictionary(StringComparer.Ordinal));
    }
}
