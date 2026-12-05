using System.Buffers;
using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal static class QuestReader
{
    private const int MaxConditionDepth = 16;
    private const int MaxRewardItemDepth = 32;

    private static readonly HashSet<string> ExtractedConditionKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "id",
        "index",
        "conditionType",
        "target",
        "value",
        "compareMethod",
        "onlyFoundInRaid",
        "visibilityConditions",
        "counter",
    };

    private static readonly HashSet<string> UnorderedConditionArrayKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon",
        "weaponModsInclusive",
        "weaponModsExclusive",
        "enemyEquipmentInclusive",
        "enemyEquipmentExclusive",
        "equipmentInclusive",
        "equipmentExclusive",
        "containsItems",
        "hasItemFromCategory",
        "weaponCaliber",
        "savageRole",
        "bodyPart",
        "zoneIds",
        "status",
    };

    public static SortedDictionary<MongoId, QuestEntry> ReadQuests(string databaseDir)
    {
        var questsPath = Path.Combine(databaseDir, "templates", "quests.json");
        var result = new SortedDictionary<MongoId, QuestEntry>();
        if (!File.Exists(questsPath))
        {
            return result;
        }

        using var doc = LoaderJsonHelpers.ParseFile(questsPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var qObj = prop.Value;
            if (qObj.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var idStr = LoaderJsonHelpers.ReadOptionalString(qObj, "_id") ?? prop.Name;
            if (!MongoId.TryParse(idStr, out var questId))
            {
                continue;
            }

            var rawQuestName = LoaderJsonHelpers.ReadOptionalString(qObj, "QuestName") ?? string.Empty;
            var nameLocaleKey = LoaderJsonHelpers.ReadOptionalString(qObj, "name") ?? string.Empty;
            var traderIdStr = LoaderJsonHelpers.ReadOptionalString(qObj, "traderId");
            if (string.IsNullOrWhiteSpace(traderIdStr) || !MongoId.TryParse(traderIdStr, out var traderId))
            {
                continue;
            }

            var location = LoaderJsonHelpers.ReadOptionalString(qObj, "location") ?? "any";
            var type = LoaderJsonHelpers.ReadOptionalString(qObj, "type") ?? string.Empty;
            var side = LoaderJsonHelpers.ReadOptionalString(qObj, "side") ?? string.Empty;
            var restartable = LoaderJsonHelpers.ReadOptionalBool(qObj, "restartable") ?? false;
            var instantComplete = LoaderJsonHelpers.ReadOptionalBool(qObj, "instantComplete") ?? false;
            var secretQuest = LoaderJsonHelpers.ReadOptionalBool(qObj, "secretQuest") ?? false;
            var gameModes = ReadSortedStringArray(qObj, "gameModes") ?? [];

            var conditions = ReadConditionsGroup(qObj);
            var rewards = ReadRewardsGroup(qObj);

            result[questId] = new QuestEntry(
                Id: questId,
                RawQuestName: rawQuestName,
                NameLocaleKey: nameLocaleKey,
                TraderId: traderId,
                Location: location,
                Type: type,
                Side: side,
                Restartable: restartable,
                InstantComplete: instantComplete,
                SecretQuest: secretQuest,
                GameModes: gameModes,
                Conditions: conditions,
                Rewards: rewards);
        }

        return result;
    }

    private static QuestConditions ReadConditionsGroup(JsonElement questObj)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(questObj, "conditions", out var condObj)
            || condObj.ValueKind != JsonValueKind.Object)
        {
            return new QuestConditions([], [], []);
        }

        return new QuestConditions(
            AvailableForStart: ReadConditionList(condObj, "AvailableForStart", depth: 0),
            AvailableForFinish: ReadConditionList(condObj, "AvailableForFinish", depth: 0),
            Fail: ReadConditionList(condObj, "Fail", depth: 0));
    }

    private static List<QuestCondition> ReadConditionList(JsonElement parent, string propName, int depth)
    {
        if (depth > MaxConditionDepth
            || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(parent, propName, out var arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<QuestCondition>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                list.Add(ParseCondition(el, depth));
            }
        }

        list.Sort(static (a, b) =>
        {
            var c = string.CompareOrdinal(a.Id, b.Id);
            if (c != 0)
            {
                return c;
            }

            c = string.CompareOrdinal(a.ConditionType, b.ConditionType);
            return c != 0
                ? c
                : string.CompareOrdinal(
                    LoaderJsonHelpers.CanonicalJsonText(a.ExtraProps),
                    LoaderJsonHelpers.CanonicalJsonText(b.ExtraProps));
        });

        return list;
    }

    private static QuestCondition ParseCondition(JsonElement condObj, int depth)
    {
        var id = LoaderJsonHelpers.ReadOptionalString(condObj, "id") ?? string.Empty;
        var conditionType = LoaderJsonHelpers.ReadOptionalString(condObj, "conditionType") ?? string.Empty;
        var targets = ReadPolymorphicTargets(condObj);
        var val = LoaderJsonHelpers.ReadOptionalDoubleAllowString(condObj, "value");
        var compareMethod = LoaderJsonHelpers.ReadOptionalString(condObj, "compareMethod");
        var onlyFir = LoaderJsonHelpers.ReadOptionalBool(condObj, "onlyFoundInRaid");

        IReadOnlyList<QuestCondition> counterConditions = [];
        if (depth < MaxConditionDepth
            && LoaderJsonHelpers.TryGetPropertyCaseInsensitive(condObj, "counter", out var counterObj)
            && counterObj.ValueKind == JsonValueKind.Object)
        {
            counterConditions = ReadConditionList(counterObj, "conditions", depth + 1);
        }

        var visibilityConditions = depth < MaxConditionDepth
            ? ReadConditionList(condObj, "visibilityConditions", depth + 1)
            : [];

        var extraProps = BuildConditionExtraProps(condObj);

        return new QuestCondition(
            Id: id,
            ConditionType: conditionType,
            Targets: targets,
            Value: val,
            CompareMethod: compareMethod,
            OnlyFoundInRaid: onlyFir,
            CounterConditions: counterConditions,
            VisibilityConditions: visibilityConditions,
            ExtraProps: extraProps);
    }

    private static string[] ReadPolymorphicTargets(JsonElement condObj)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(condObj, "target", out var targetEl)
            || targetEl.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (targetEl.ValueKind == JsonValueKind.String)
        {
            var s = targetEl.GetString();
            return string.IsNullOrEmpty(s) ? [] : [s];
        }

        if (targetEl.ValueKind == JsonValueKind.Array)
        {
            var set = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var elem in targetEl.EnumerateArray())
            {
                if (elem.ValueKind == JsonValueKind.String)
                {
                    var s = elem.GetString();
                    if (!string.IsNullOrEmpty(s))
                    {
                        set.Add(s);
                    }
                }
            }

            return set.Count == 0 ? [] : set.ToArray();
        }

        return [];
    }

    private static JsonElement BuildConditionExtraProps(JsonElement condObj)
    {
        var sortedProps = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var prop in condObj.EnumerateObject())
        {
            if (ExtractedConditionKeys.Contains(prop.Name))
            {
                continue;
            }

            sortedProps[prop.Name] = prop.Value;
        }

        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, val) in sortedProps)
            {
                writer.WritePropertyName(name);
                if (val.ValueKind == JsonValueKind.Array && UnorderedConditionArrayKeys.Contains(name))
                {
                    WriteSortedPrimitiveSetArray(writer, val);
                }
                else
                {
                    LoaderJsonHelpers.WriteCanonicalElement(writer, val);
                }
            }

            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static void WriteSortedPrimitiveSetArray(Utf8JsonWriter writer, JsonElement arr)
    {
        var allStrings = true;
        var allInts = true;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.String)
            {
                allStrings = false;
            }

            if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt64(out _))
            {
                allInts = false;
            }
        }

        if (allStrings)
        {
            var set = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var el in arr.EnumerateArray())
            {
                var s = el.GetString();
                if (s is not null)
                {
                    set.Add(s);
                }
            }

            writer.WriteStartArray();
            foreach (var s in set)
            {
                writer.WriteStringValue(s);
            }

            writer.WriteEndArray();
            return;
        }

        if (allInts)
        {
            var set = new SortedSet<long>();
            foreach (var el in arr.EnumerateArray())
            {
                set.Add(el.GetInt64());
            }

            writer.WriteStartArray();
            foreach (var v in set)
            {
                writer.WriteNumberValue(v);
            }

            writer.WriteEndArray();
            return;
        }

        LoaderJsonHelpers.WriteCanonicalElement(writer, arr);
    }

    private static QuestRewards ReadRewardsGroup(JsonElement questObj)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(questObj, "rewards", out var rewObj)
            || rewObj.ValueKind != JsonValueKind.Object)
        {
            return new QuestRewards([], [], []);
        }

        return new QuestRewards(
            Started: ReadRewardStage(rewObj, "Started"),
            Success: ReadRewardStage(rewObj, "Success"),
            Fail: ReadRewardStage(rewObj, "Fail"));
    }

    private static List<QuestReward> ReadRewardStage(JsonElement rewObj, string stageName)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(rewObj, stageName, out var arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<QuestReward>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                list.Add(ParseReward(el));
            }
        }

        list.Sort(QuestRewardComparer.Instance);
        return list;
    }

    private static QuestReward ParseReward(JsonElement rewEl)
    {
        // Strip reward.id and reward.index; preserve all shared semantic metadata
        var type = LoaderJsonHelpers.ReadOptionalString(rewEl, "type", caseInsensitive: true) ?? string.Empty;
        var traderId = ReadPolymorphicTraderId(rewEl);
        var loyaltyLevel = LoaderJsonHelpers.ReadOptionalIntAllowString(rewEl, "loyaltyLevel", caseInsensitive: true);
        var findInRaid = LoaderJsonHelpers.ReadOptionalBool(rewEl, "findInRaid", caseInsensitive: true);
        var isEncoded = LoaderJsonHelpers.ReadOptionalBool(rewEl, "isEncoded", caseInsensitive: true);
        var val = LoaderJsonHelpers.ReadOptionalDoubleAllowString(rewEl, "value", caseInsensitive: true);
        var message = LoaderJsonHelpers.ReadOptionalString(rewEl, "message", caseInsensitive: true);
        var isHidden = LoaderJsonHelpers.ReadOptionalBool(rewEl, "isHidden", caseInsensitive: true);
        var unknown = LoaderJsonHelpers.ReadOptionalBool(rewEl, "unknown", caseInsensitive: true);
        var gameMode = ReadSortedStringArray(rewEl, "gameMode");
        var editions = ReadSortedStringArray(rewEl, "availableInGameEditions");

        JsonElement? illustrationConfig = null;
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(rewEl, "illustrationConfig", out var icEl)
            && icEl.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            illustrationConfig = LoaderJsonHelpers.CanonicalizeJsonElement(icEl);
        }

        var hasNonEmptyItems = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(rewEl, "items", out var itemsEl)
            && itemsEl.ValueKind == JsonValueKind.Array
            && itemsEl.GetArrayLength() > 0;

        if (hasNonEmptyItems)
        {
            // Strip ephemeral item _ids and target instance _id; canonicalize multi-root items[] trees
            var canonicalRoots = ParseRewardItemTrees(itemsEl);
            return new QuestReward(
                Type: type,
                Target: null,
                TraderId: traderId,
                LoyaltyLevel: loyaltyLevel,
                FindInRaid: findInRaid,
                IsEncoded: isEncoded,
                Value: val,
                Message: message,
                IsHidden: isHidden,
                Unknown: unknown,
                GameMode: gameMode,
                AvailableInGameEditions: editions,
                IllustrationConfig: illustrationConfig,
                Items: canonicalRoots);
        }

        var verbatimTarget = LoaderJsonHelpers.ReadOptionalString(rewEl, "target", caseInsensitive: true);
        return new QuestReward(
            Type: type,
            Target: verbatimTarget,
            TraderId: traderId,
            LoyaltyLevel: loyaltyLevel,
            FindInRaid: findInRaid,
            IsEncoded: isEncoded,
            Value: val,
            Message: message,
            IsHidden: isHidden,
            Unknown: unknown,
            GameMode: gameMode,
            AvailableInGameEditions: editions,
            IllustrationConfig: illustrationConfig,
            Items: []);
    }

    private static string? ReadPolymorphicTraderId(JsonElement rewEl)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(rewEl, "traderId", out var tidEl)
            || tidEl.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (tidEl.ValueKind == JsonValueKind.String)
        {
            return tidEl.GetString();
        }

        if (tidEl.ValueKind == JsonValueKind.Number)
        {
            if (tidEl.TryGetInt64(out var intId))
            {
                return intId.ToString(CultureInfo.InvariantCulture);
            }

            return tidEl.GetRawText();
        }

        return null;
    }

    private static string[]? ReadSortedStringArray(JsonElement obj, string propName)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, propName, out var arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var s = el.GetString();
                if (s is not null)
                {
                    set.Add(s);
                }
            }
        }

        return set.ToArray();
    }

    private static List<QuestRewardItemNode> ParseRewardItemTrees(JsonElement itemsArr)
    {
        var rawItems = new List<RawRewardItem>();
        var idsPresent = new HashSet<string>(StringComparer.Ordinal);

        foreach (var el in itemsArr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = LoaderJsonHelpers.ReadOptionalString(el, "_id") ?? string.Empty;
            var tplStr = LoaderJsonHelpers.ReadOptionalString(el, "_tpl");
            if (string.IsNullOrWhiteSpace(tplStr) || !MongoId.TryParse(tplStr, out var tpl))
            {
                continue;
            }

            var parentId = LoaderJsonHelpers.ReadOptionalString(el, "parentId");
            var slotId = LoaderJsonHelpers.ReadOptionalString(el, "slotId");
            JsonElement? upd = el.TryGetProperty("upd", out var updEl) && updEl.ValueKind == JsonValueKind.Object
                ? updEl
                : null;

            rawItems.Add(new RawRewardItem(id, tpl, parentId, slotId, upd));
            if (!string.IsNullOrEmpty(id))
            {
                idsPresent.Add(id);
            }
        }

        var roots = new List<RawRewardItem>();
        var childrenByParent = new Dictionary<string, List<RawRewardItem>>(StringComparer.Ordinal);

        foreach (var item in rawItems)
        {
            if (string.IsNullOrEmpty(item.ParentId) || !idsPresent.Contains(item.ParentId))
            {
                roots.Add(item);
            }
            else
            {
                if (!childrenByParent.TryGetValue(item.ParentId, out var siblings))
                {
                    siblings = [];
                    childrenByParent[item.ParentId] = siblings;
                }

                siblings.Add(item);
            }
        }

        var canonicalRoots = new List<QuestRewardItemNode>(roots.Count);
        foreach (var root in roots)
        {
            var upd = ParseRewardItemUpd(root.Upd);
            var children = !string.IsNullOrEmpty(root.Id)
                ? BuildRewardChildren(root.Id, childrenByParent, depth: 1)
                : [];
            canonicalRoots.Add(new QuestRewardItemNode(root.Tpl, SlotId: null, upd, children));
        }

        canonicalRoots.Sort(QuestRewardComparer.CompareItemNode);
        return canonicalRoots;
    }

    private static List<QuestRewardItemNode> BuildRewardChildren(
        string parentId,
        Dictionary<string, List<RawRewardItem>> childrenByParent,
        int depth)
    {
        if (depth > MaxRewardItemDepth || !childrenByParent.TryGetValue(parentId, out var rawChildren))
        {
            return [];
        }

        var nodes = new List<QuestRewardItemNode>(rawChildren.Count);
        foreach (var child in rawChildren)
        {
            var upd = ParseRewardItemUpd(child.Upd);
            var subChildren = !string.IsNullOrEmpty(child.Id) && !string.Equals(child.Id, parentId, StringComparison.Ordinal)
                ? BuildRewardChildren(child.Id, childrenByParent, depth + 1)
                : [];
            nodes.Add(new QuestRewardItemNode(child.Tpl, child.SlotId, upd, subChildren));
        }

        nodes.Sort(QuestRewardComparer.CompareItemNode);
        return nodes;
    }

    private static QuestRewardItemUpd? ParseRewardItemUpd(JsonElement? updEl)
    {
        if (updEl is not { ValueKind: JsonValueKind.Object } upd)
        {
            return null;
        }

        var stack = LoaderJsonHelpers.ParseOptionalStackObjectsCount(upd);
        var spawnedInSession = LoaderJsonHelpers.ReadOptionalBool(upd, "SpawnedInSession", caseInsensitive: true);
        var fireMode = LoaderJsonHelpers.ExtractFireMode(upd);
        var folded = LoaderJsonHelpers.ExtractFolded(upd);
        var (dur, maxDur) = LoaderJsonHelpers.ExtractRepairable(upd);

        if (stack is null
            && spawnedInSession is null
            && fireMode is null
            && folded is null
            && dur is null
            && maxDur is null)
        {
            return null;
        }

        return new QuestRewardItemUpd(stack, spawnedInSession, fireMode, folded, dur, maxDur);
    }

    private readonly record struct RawRewardItem(
        string Id,
        MongoId Tpl,
        string? ParentId,
        string? SlotId,
        JsonElement? Upd);
}

internal sealed class QuestRewardComparer : IComparer<QuestReward>
{
    public static readonly QuestRewardComparer Instance = new();

    public int Compare(QuestReward? x, QuestReward? y)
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

        var c = string.CompareOrdinal(x.Type, y.Type);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.Target, y.Target);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.TraderId, y.TraderId);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.LoyaltyLevel, y.LoyaltyLevel);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.Value, y.Value);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.FindInRaid, y.FindInRaid);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.IsEncoded, y.IsEncoded);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.IsHidden, y.IsHidden);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(x.Unknown, y.Unknown);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(x.Message, y.Message);
        if (c != 0)
        {
            return c;
        }

        c = CompareStringSequences(x.GameMode, y.GameMode);
        if (c != 0)
        {
            return c;
        }

        c = CompareStringSequences(x.AvailableInGameEditions, y.AvailableInGameEditions);
        if (c != 0)
        {
            return c;
        }

        var icX = x.IllustrationConfig is { } ix ? LoaderJsonHelpers.CanonicalJsonText(ix) : null;
        var icY = y.IllustrationConfig is { } iy ? LoaderJsonHelpers.CanonicalJsonText(iy) : null;
        c = string.CompareOrdinal(icX, icY);
        return c != 0 ? c : CompareItemNodeSequences(x.Items, y.Items);
    }

    public static int CompareItemNode(QuestRewardItemNode? a, QuestRewardItemNode? b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }

        if (a is null)
        {
            return -1;
        }

        if (b is null)
        {
            return 1;
        }

        var c = a.Tpl.CompareTo(b.Tpl);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(a.SlotId, b.SlotId);
        if (c != 0)
        {
            return c;
        }

        c = CompareItemUpd(a.Upd, b.Upd);
        return c != 0 ? c : CompareItemNodeSequences(a.Children, b.Children);
    }

    private static int CompareItemUpd(QuestRewardItemUpd? a, QuestRewardItemUpd? b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }

        if (a is null)
        {
            return -1;
        }

        if (b is null)
        {
            return 1;
        }

        var c = Nullable.Compare(a.StackObjectsCount, b.StackObjectsCount);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.SpawnedInSession, b.SpawnedInSession);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(a.FireMode, b.FireMode);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.Folded, b.Folded);
        if (c != 0)
        {
            return c;
        }

        c = Nullable.Compare(a.RepairableDurability, b.RepairableDurability);
        return c != 0 ? c : Nullable.Compare(a.RepairableMaxDurability, b.RepairableMaxDurability);
    }

    private static int CompareItemNodeSequences(
        IReadOnlyList<QuestRewardItemNode> a,
        IReadOnlyList<QuestRewardItemNode> b)
    {
        var min = Math.Min(a.Count, b.Count);
        for (var i = 0; i < min; i++)
        {
            var c = CompareItemNode(a[i], b[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count);
    }

    private static int CompareStringSequences(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }

        if (a is null)
        {
            return -1;
        }

        if (b is null)
        {
            return 1;
        }

        var min = Math.Min(a.Count, b.Count);
        for (var i = 0; i < min; i++)
        {
            var c = string.CompareOrdinal(a[i], b[i]);
            if (c != 0)
            {
                return c;
            }
        }

        return a.Count.CompareTo(b.Count);
    }
}
