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

    public static (SortedDictionary<MongoId, QuestEntry> Quests, Dictionary<MongoId, string> EmbeddedEnglishNames) ReadQuests(string databaseDir)
    {
        var questsPath = Path.Combine(databaseDir, "templates", "quests.json");
        var result = new SortedDictionary<MongoId, QuestEntry>();
        var embeddedEnglishNames = new Dictionary<MongoId, string>();
        if (!File.Exists(questsPath))
        {
            return (result, embeddedEnglishNames);
        }

        var chapterIds = ReadMainQuestChapterIds(databaseDir);
        var (noteChapterById, noteChapterByConditionId) = ReadMainQuestNotes(databaseDir, chapterIds);

        using var doc = LoaderJsonHelpers.ParseFile(questsPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return (result, embeddedEnglishNames);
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
            var isStoryQuest = LoaderJsonHelpers.ReadOptionalBool(qObj, "isStoryQuest", caseInsensitive: true) ?? false;
            var notDisplayedQuest = LoaderJsonHelpers.ReadOptionalBool(qObj, "notDisplayedQuest", caseInsensitive: true) ?? false;
            var inBufferZoneOnly = LoaderJsonHelpers.ReadOptionalBool(qObj, "inBufferZoneOnly", caseInsensitive: true) ?? false;
            var gameModes = ReadSortedStringArray(qObj, "gameModes") ?? [];

            var conditions = ReadConditionsGroup(qObj);
            var rewards = ReadRewardsGroup(qObj);
            var storyChapterId = ResolveStoryChapterId(
                questId,
                qObj,
                conditions,
                chapterIds,
                noteChapterById,
                noteChapterByConditionId);

            if (ExtractEmbeddedEnglishQuestName(questId, nameLocaleKey, isStoryQuest, conditions, qObj) is { } embeddedName)
            {
                embeddedEnglishNames[questId] = embeddedName;
            }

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
                IsStoryQuest: isStoryQuest,
                NotDisplayedQuest: notDisplayedQuest,
                InBufferZoneOnly: inBufferZoneOnly,
                StoryChapterId: storyChapterId,
                GameModes: gameModes,
                Conditions: conditions,
                Rewards: rewards);
        }

        return (result, embeddedEnglishNames);
    }

    private static HashSet<MongoId> ReadMainQuestChapterIds(string databaseDir)
    {
        var path = Path.Combine(databaseDir, "templates", "mainQuests.json");
        var chapterIds = new HashSet<MongoId>();
        if (!File.Exists(path))
        {
            return chapterIds;
        }

        using var doc = LoaderJsonHelpers.ParseFile(path);
        var root = doc.RootElement;

        JsonElement chaptersEl;
        if (root.ValueKind == JsonValueKind.Array)
        {
            chaptersEl = root;
        }
        else if (root.ValueKind == JsonValueKind.Object
                 && LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "chapters", out chaptersEl))
        {
            // Extracted below
        }
        else
        {
            return chapterIds;
        }

        if (chaptersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in chaptersEl.EnumerateArray())
            {
                TryAddChapterIdElement(el, fallbackKey: null, chapterIds);
            }
        }
        else if (chaptersEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in chaptersEl.EnumerateObject())
            {
                TryAddChapterIdElement(prop.Value, prop.Name, chapterIds);
            }
        }

        return chapterIds;
    }

    private static void TryAddChapterIdElement(JsonElement el, string? fallbackKey, HashSet<MongoId> chapterIds)
    {
        string? rawId = null;
        if (el.ValueKind == JsonValueKind.Object)
        {
            rawId = LoaderJsonHelpers.ReadOptionalString(el, "ChapterId", caseInsensitive: true)
                ?? LoaderJsonHelpers.ReadOptionalString(el, "id", caseInsensitive: true)
                ?? LoaderJsonHelpers.ReadOptionalString(el, "_id", caseInsensitive: true)
                ?? fallbackKey;
        }
        else if (el.ValueKind == JsonValueKind.String)
        {
            rawId = el.GetString();
        }

        if (!string.IsNullOrWhiteSpace(rawId) && MongoId.TryParse(rawId.AsSpan().Trim(), out var chapterId))
        {
            chapterIds.Add(chapterId);
        }
    }

    private static (Dictionary<string, MongoId> ByNoteId, Dictionary<string, MongoId> ByConditionId) ReadMainQuestNotes(
        string databaseDir,
        HashSet<MongoId> chapterIds)
    {
        var byNoteId = new Dictionary<string, MongoId>(StringComparer.Ordinal);
        var byConditionId = new Dictionary<string, MongoId>(StringComparer.Ordinal);
        var path = Path.Combine(databaseDir, "templates", "mainQuestNotes.json");
        if (!File.Exists(path))
        {
            return (byNoteId, byConditionId);
        }

        using var doc = LoaderJsonHelpers.ParseFile(path);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in root.EnumerateArray())
            {
                IndexMainQuestNoteElement(el, fallbackNoteId: null, chapterIds, byNoteId, byConditionId);
            }
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "notes", out var notesArr)
                && notesArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in notesArr.EnumerateArray())
                {
                    IndexMainQuestNoteElement(el, fallbackNoteId: null, chapterIds, byNoteId, byConditionId);
                }
            }
            else
            {
                foreach (var prop in root.EnumerateObject())
                {
                    IndexMainQuestNoteElement(prop.Value, prop.Name, chapterIds, byNoteId, byConditionId);
                }
            }
        }

        return (byNoteId, byConditionId);
    }

    private static void IndexMainQuestNoteElement(
        JsonElement noteObj,
        string? fallbackNoteId,
        HashSet<MongoId> chapterIds,
        Dictionary<string, MongoId> byNoteId,
        Dictionary<string, MongoId> byConditionId)
    {
        if (noteObj.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var chapterStr = LoaderJsonHelpers.ReadOptionalString(noteObj, "chapterId", caseInsensitive: true);
        if (string.IsNullOrWhiteSpace(chapterStr) || !MongoId.TryParse(chapterStr.AsSpan().Trim(), out var chapterId))
        {
            return;
        }

        var rawNoteId = LoaderJsonHelpers.ReadOptionalString(noteObj, "id", caseInsensitive: true)
            ?? LoaderJsonHelpers.ReadOptionalString(noteObj, "_id", caseInsensitive: true)
            ?? fallbackNoteId;
        if (!string.IsNullOrWhiteSpace(rawNoteId))
        {
            IndexNoteKey(byNoteId, rawNoteId.Trim(), chapterId, chapterIds);
        }

        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(noteObj, "conditionIds", out var condIdsEl))
        {
            return;
        }

        if (condIdsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var cEl in condIdsEl.EnumerateArray())
            {
                if (cEl.ValueKind == JsonValueKind.String)
                {
                    var cid = cEl.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(cid))
                    {
                        IndexNoteKey(byConditionId, cid, chapterId, chapterIds);
                    }
                }
            }
        }
        else if (condIdsEl.ValueKind == JsonValueKind.String)
        {
            var cid = condIdsEl.GetString()?.Trim();
            if (!string.IsNullOrEmpty(cid))
            {
                IndexNoteKey(byConditionId, cid, chapterId, chapterIds);
            }
        }
    }

    private static void IndexNoteKey(
        Dictionary<string, MongoId> map,
        string key,
        MongoId chapterId,
        HashSet<MongoId> knownChapters)
    {
        AddOrPickPreferredChapter(map, key, chapterId, knownChapters);
        if (MongoId.TryParse(key, out var normalized))
        {
            AddOrPickPreferredChapter(map, normalized.Value, chapterId, knownChapters);
        }
    }

    private static void AddOrPickPreferredChapter(
        Dictionary<string, MongoId> map,
        string key,
        MongoId candidate,
        HashSet<MongoId> knownChapters)
    {
        if (!map.TryGetValue(key, out var existing))
        {
            map[key] = candidate;
            return;
        }

        map[key] = PickPreferredChapter(existing, candidate, knownChapters);
    }

    private static MongoId PickPreferredChapter(MongoId a, MongoId b, HashSet<MongoId> knownChapters)
    {
        if (a == b)
        {
            return a;
        }

        var aKnown = knownChapters.Count > 0 && knownChapters.Contains(a);
        var bKnown = knownChapters.Count > 0 && knownChapters.Contains(b);
        if (aKnown != bKnown)
        {
            return aKnown ? a : b;
        }

        return a.CompareTo(b) <= 0 ? a : b;
    }

    private static MongoId? ResolveStoryChapterId(
        MongoId questId,
        JsonElement questObj,
        QuestConditions conditions,
        HashSet<MongoId> chapterIds,
        Dictionary<string, MongoId> noteChapterById,
        Dictionary<string, MongoId> noteChapterByConditionId)
    {
        // (1) questId itself in chapterIds -> questId
        if (chapterIds.Contains(questId))
        {
            return questId;
        }

        // (2) quest.notes.{Started,Success,Fail} (string or string[]/object[]) -> note.chapterId
        if (TryResolveChapterFromQuestNotes(questObj, noteChapterById, chapterIds) is { } fromNotes)
        {
            return fromNotes;
        }

        // (3) condition IDs across AvailableForStart/AvailableForFinish/Fail/AutoStart (including counter/visibility) in mainQuestNotes.conditionIds -> note.chapterId
        if (noteChapterByConditionId.Count > 0)
        {
            if (TryResolveChapterFromConditionIds(conditions.AvailableForStart, noteChapterByConditionId) is { } cStart)
            {
                return cStart;
            }

            if (TryResolveChapterFromConditionIds(conditions.AvailableForFinish, noteChapterByConditionId) is { } cFinish)
            {
                return cFinish;
            }

            if (TryResolveChapterFromConditionIds(conditions.Fail, noteChapterByConditionId) is { } cFail)
            {
                return cFail;
            }

            if (TryResolveChapterFromConditionIds(conditions.AutoStart, noteChapterByConditionId) is { } cAuto)
            {
                return cAuto;
            }
        }

        // (4) Quest-condition target in chapterIds -> target
        if (chapterIds.Count > 0)
        {
            if (TryResolveChapterFromQuestTargets(conditions.AvailableForStart, chapterIds) is { } tStart)
            {
                return tStart;
            }

            if (TryResolveChapterFromQuestTargets(conditions.AvailableForFinish, chapterIds) is { } tFinish)
            {
                return tFinish;
            }

            if (TryResolveChapterFromQuestTargets(conditions.Fail, chapterIds) is { } tFail)
            {
                return tFail;
            }

            if (TryResolveChapterFromQuestTargets(conditions.AutoStart, chapterIds) is { } tAuto)
            {
                return tAuto;
            }
        }

        return null;
    }

    private static MongoId? TryResolveChapterFromQuestNotes(
        JsonElement questObj,
        Dictionary<string, MongoId> noteChapterById,
        HashSet<MongoId> chapterIds)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(questObj, "notes", out var notesEl))
        {
            return null;
        }

        if (notesEl.ValueKind == JsonValueKind.Object)
        {
            ReadOnlySpan<string> stages = ["Started", "Success", "Fail"];
            foreach (var stage in stages)
            {
                if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(notesEl, stage, out var stageVal)
                    && TryResolveChapterFromNoteStageElement(stageVal, noteChapterById, chapterIds) is { } resolved)
                {
                    return resolved;
                }
            }

            return null;
        }

        return TryResolveChapterFromNoteStageElement(notesEl, noteChapterById, chapterIds);
    }

    private static MongoId? TryResolveChapterFromNoteStageElement(
        JsonElement stageVal,
        Dictionary<string, MongoId> noteChapterById,
        HashSet<MongoId> chapterIds)
    {
        switch (stageVal.ValueKind)
        {
            case JsonValueKind.String:
                return TryLookupNoteKey(stageVal.GetString(), noteChapterById, out var direct) ? direct : null;

            case JsonValueKind.Object:
                return TryResolveChapterFromSingleNoteObject(stageVal, noteChapterById);

            case JsonValueKind.Array:
            {
                MongoId? best = null;
                foreach (var item in stageVal.EnumerateArray())
                {
                    var candidate = item.ValueKind switch
                    {
                        JsonValueKind.String => TryLookupNoteKey(item.GetString(), noteChapterById, out var sCh) ? sCh : (MongoId?)null,
                        JsonValueKind.Object => TryResolveChapterFromSingleNoteObject(item, noteChapterById),
                        _ => null,
                    };

                    if (candidate is { } cid)
                    {
                        best = best is { } cur ? PickPreferredChapter(cur, cid, chapterIds) : cid;
                    }
                }

                return best;
            }

            default:
                return null;
        }
    }

    private static MongoId? TryResolveChapterFromSingleNoteObject(
        JsonElement noteRefObj,
        Dictionary<string, MongoId> noteChapterById)
    {
        var refId = LoaderJsonHelpers.ReadOptionalString(noteRefObj, "id", caseInsensitive: true)
            ?? LoaderJsonHelpers.ReadOptionalString(noteRefObj, "_id", caseInsensitive: true)
            ?? LoaderJsonHelpers.ReadOptionalString(noteRefObj, "noteId", caseInsensitive: true)
            ?? LoaderJsonHelpers.ReadOptionalString(noteRefObj, "target", caseInsensitive: true);
        if (TryLookupNoteKey(refId, noteChapterById, out var mapped))
        {
            return mapped;
        }

        var inlineChapter = LoaderJsonHelpers.ReadOptionalString(noteRefObj, "chapterId", caseInsensitive: true);
        return !string.IsNullOrWhiteSpace(inlineChapter) && MongoId.TryParse(inlineChapter.AsSpan().Trim(), out var parsed)
            ? parsed
            : null;
    }

    private static bool TryLookupNoteKey(
        string? rawKey,
        Dictionary<string, MongoId> map,
        out MongoId chapterId)
    {
        if (!string.IsNullOrWhiteSpace(rawKey))
        {
            var trimmed = rawKey.Trim();
            if (map.TryGetValue(trimmed, out chapterId))
            {
                return true;
            }

            if (MongoId.TryParse(trimmed, out var mid) && map.TryGetValue(mid.Value, out chapterId))
            {
                return true;
            }
        }

        chapterId = default;
        return false;
    }

    private static MongoId? TryResolveChapterFromConditionIds(
        IReadOnlyList<QuestCondition> conditions,
        Dictionary<string, MongoId> noteChapterByConditionId)
    {
        foreach (var cond in conditions)
        {
            if (TryLookupNoteKey(cond.Id, noteChapterByConditionId, out var direct))
            {
                return direct;
            }

            if (TryResolveChapterFromConditionIds(cond.CounterConditions, noteChapterByConditionId) is { } fromCounter)
            {
                return fromCounter;
            }

            if (TryResolveChapterFromConditionIds(cond.VisibilityConditions, noteChapterByConditionId) is { } fromVis)
            {
                return fromVis;
            }
        }

        return null;
    }

    private static MongoId? TryResolveChapterFromQuestTargets(
        IReadOnlyList<QuestCondition> conditions,
        HashSet<MongoId> chapterIds)
    {
        foreach (var cond in conditions)
        {
            if (string.Equals(cond.ConditionType, "Quest", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var target in cond.Targets)
                {
                    if (MongoId.TryParse(target, out var targetId) && chapterIds.Contains(targetId))
                    {
                        return targetId;
                    }
                }
            }

            if (TryResolveChapterFromQuestTargets(cond.CounterConditions, chapterIds) is { } fromCounter)
            {
                return fromCounter;
            }

            if (TryResolveChapterFromQuestTargets(cond.VisibilityConditions, chapterIds) is { } fromVis)
            {
                return fromVis;
            }
        }

        return null;
    }

    private static string? ExtractEmbeddedEnglishQuestName(
        MongoId questId,
        string nameLocaleKey,
        bool isStoryQuest,
        QuestConditions conditions,
        JsonElement questObj)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(questObj, "localization", out var locObj)
            || locObj.ValueKind != JsonValueKind.Object
            || !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(locObj, "en", out var enObj)
            || enObj.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var enStrings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in enObj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                enStrings[prop.Name] = prop.Value.GetString() ?? string.Empty;
            }
        }

        if (enStrings.Count == 0)
        {
            return null;
        }

        // (1) non-empty localization.en["<questId> name"] (or NameLocaleKey)
        if (enStrings.TryGetValue($"{questId.Value} name", out var byIdLower) && !string.IsNullOrWhiteSpace(byIdLower))
        {
            return byIdLower;
        }

        if (!string.IsNullOrWhiteSpace(nameLocaleKey)
            && enStrings.TryGetValue(nameLocaleKey, out var byLocaleKey)
            && !string.IsNullOrWhiteSpace(byLocaleKey))
        {
            return byLocaleKey;
        }

        if (enStrings.TryGetValue($"{questId.Value} Name", out var byIdUpper) && !string.IsNullOrWhiteSpace(byIdUpper))
        {
            return byIdUpper;
        }

        // (2) when isStoryQuest == true, first non-empty bare-24-hex objective label in localization.en
        //     matching sorted AvailableForFinish/AvailableForStart/AutoStart condition IDs,
        //     or fallback to Ordinal-sorted bare-24-hex keys in localization.en
        if (!isStoryQuest)
        {
            return null;
        }

        if (TryFindObjectiveLabelInStage(conditions.AvailableForFinish, enStrings, out var finishLabel))
        {
            return finishLabel;
        }

        if (TryFindObjectiveLabelInStage(conditions.AvailableForStart, enStrings, out var startLabel))
        {
            return startLabel;
        }

        if (TryFindObjectiveLabelInStage(conditions.AutoStart, enStrings, out var autoStartLabel))
        {
            return autoStartLabel;
        }

        foreach (var key in enStrings.Keys.Order(StringComparer.Ordinal))
        {
            if (IsBare24Hex(key) && !string.IsNullOrWhiteSpace(enStrings[key]))
            {
                return enStrings[key];
            }
        }

        return null;
    }

    private static bool TryFindObjectiveLabelInStage(
        IReadOnlyList<QuestCondition> stage,
        Dictionary<string, string> enStrings,
        out string label)
    {
        foreach (var cond in stage)
        {
            if (TryLookupBareHexObjectiveLabel(cond.Id, enStrings, out label))
            {
                return true;
            }
        }

        var nestedIds = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var cond in stage)
        {
            CollectNestedBareHexConditionIds(cond.CounterConditions, nestedIds);
            CollectNestedBareHexConditionIds(cond.VisibilityConditions, nestedIds);
        }

        foreach (var nestedId in nestedIds)
        {
            if (TryLookupBareHexObjectiveLabel(nestedId, enStrings, out label))
            {
                return true;
            }
        }

        label = string.Empty;
        return false;
    }

    private static void CollectNestedBareHexConditionIds(IReadOnlyList<QuestCondition> conditions, SortedSet<string> ids)
    {
        foreach (var cond in conditions)
        {
            if (IsBare24Hex(cond.Id))
            {
                ids.Add(cond.Id);
            }

            CollectNestedBareHexConditionIds(cond.CounterConditions, ids);
            CollectNestedBareHexConditionIds(cond.VisibilityConditions, ids);
        }
    }

    private static bool TryLookupBareHexObjectiveLabel(
        string condId,
        Dictionary<string, string> enStrings,
        out string label)
    {
        if (condId.Length == MongoId.HexLength && MongoId.TryParse(condId, out var parsed))
        {
            if (enStrings.TryGetValue(condId, out var raw) && !string.IsNullOrWhiteSpace(raw))
            {
                label = raw;
                return true;
            }

            if (!string.Equals(condId, parsed.Value, StringComparison.Ordinal)
                && enStrings.TryGetValue(parsed.Value, out var lower)
                && !string.IsNullOrWhiteSpace(lower))
            {
                label = lower;
                return true;
            }
        }

        label = string.Empty;
        return false;
    }

    private static bool IsBare24Hex(string key) =>
        key.Length == MongoId.HexLength && MongoId.TryParse(key, out _);

    private static QuestConditions ReadConditionsGroup(JsonElement questObj)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(questObj, "conditions", out var condObj)
            || condObj.ValueKind != JsonValueKind.Object)
        {
            return new QuestConditions([], [], [], []);
        }

        return new QuestConditions(
            AvailableForStart: ReadConditionList(condObj, "AvailableForStart", depth: 0),
            AvailableForFinish: ReadConditionList(condObj, "AvailableForFinish", depth: 0),
            Fail: ReadConditionList(condObj, "Fail", depth: 0),
            AutoStart: ReadConditionList(condObj, "AutoStart", depth: 0));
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
