using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal static class LocaleReader
{
    public static SortedDictionary<string, string> ReadAndPruneLocales(
        string databaseDir,
        IReadOnlyDictionary<MongoId, ItemTemplate> items,
        EconomySection economy,
        IReadOnlyDictionary<string, LocationData> locations,
        IReadOnlyDictionary<MongoId, TraderEntry> traders,
        IReadOnlyDictionary<MongoId, QuestEntry> quests,
        IReadOnlyDictionary<MongoId, string> embeddedQuestNames,
        HashSet<string> configReferencedIds)
    {
        var retainKeys = BuildRetainKeySet(items, economy, locations, traders, quests, configReferencedIds);
        var enPath = Path.Combine(databaseDir, "locales", "global", "en.json");
        var rawOrdinal = StreamEnLocaleOrdinal(enPath);

        var pruned = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in retainKeys)
        {
            if (rawOrdinal.TryGetValue(key, out var val))
            {
                pruned[key] = val;
            }
        }

        // Seed missing trader Nickname fallback (e.g. Storyteller) from trader/base.json nickname
        foreach (var (traderId, trader) in traders)
        {
            var nickKey = $"{traderId.Value} Nickname";
            if ((!pruned.TryGetValue(nickKey, out var existing) || string.IsNullOrWhiteSpace(existing))
                && !string.IsNullOrWhiteSpace(trader.Base.Nickname))
            {
                pruned[nickKey] = trader.Base.Nickname;
            }
        }

        // Seed missing quest English fallback name from quests.json[id].localization.en ONLY when en.json
        // did not already provide a non-whitespace name for NameLocaleKey / "<questId> name" / "<questId> Name".
        foreach (var (questId, quest) in quests)
        {
            if (!embeddedQuestNames.TryGetValue(questId, out var fallbackName)
                || string.IsNullOrWhiteSpace(fallbackName))
            {
                continue;
            }

            var hasEnName =
                (!string.IsNullOrWhiteSpace(quest.NameLocaleKey)
                    && pruned.TryGetValue(quest.NameLocaleKey, out var byKey)
                    && !string.IsNullOrWhiteSpace(byKey))
                || (pruned.TryGetValue($"{questId.Value} name", out var byLower)
                    && !string.IsNullOrWhiteSpace(byLower))
                || (pruned.TryGetValue($"{questId.Value} Name", out var byUpper)
                    && !string.IsNullOrWhiteSpace(byUpper));

            if (!hasEnName)
            {
                pruned[$"{questId.Value} name"] = fallbackName;
            }
        }

        return pruned;
    }

    private static Dictionary<string, string> StreamEnLocaleOrdinal(string enPath)
    {
        if (!File.Exists(enPath))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var bytes = File.ReadAllBytes(enPath);
        ReadOnlySpan<byte> utf8Span = bytes;
        if (utf8Span.StartsWith(Encoding.UTF8.Preamble))
        {
            utf8Span = utf8Span[Encoding.UTF8.Preamble.Length..];
        }

        var reader = new Utf8JsonReader(utf8Span, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        var result = new Dictionary<string, string>(capacity: 32768, StringComparer.Ordinal);

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new InvalidDataException($"Expected JSON object root in '{enPath}'.");
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            var key = reader.GetString() ?? string.Empty;
            if (!reader.Read())
            {
                break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                // Ordinal last-write-wins without colliding on case-only variants
                result[key] = reader.GetString() ?? string.Empty;
            }
            else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }
        }

        return result;
    }

    private static HashSet<string> BuildRetainKeySet(
        IReadOnlyDictionary<MongoId, ItemTemplate> items,
        EconomySection economy,
        IReadOnlyDictionary<string, LocationData> locations,
        IReadOnlyDictionary<MongoId, TraderEntry> traders,
        IReadOnlyDictionary<MongoId, QuestEntry> quests,
        HashSet<string> configReferencedIds)
    {
        var retain = new HashSet<string>(StringComparer.Ordinal);

        foreach (var itemId in items.Keys)
        {
            retain.Add($"{itemId.Value} Name");
            retain.Add($"{itemId.Value} ShortName");
        }

        foreach (var (traderId, trader) in traders)
        {
            retain.Add($"{traderId.Value} Nickname");
            foreach (var suit in trader.Suits)
            {
                retain.Add($"{suit.SuiteId.Value} Name");
            }
        }

        foreach (var loc in locations.Values)
        {
            if (!string.IsNullOrWhiteSpace(loc.Base.BaseId))
            {
                retain.Add($"{loc.Base.BaseId} Name");
            }
        }

        foreach (var catId in economy.HandbookCategories.Keys)
        {
            retain.Add(catId.Value);
        }

        foreach (var (questId, quest) in quests)
        {
            if (!string.IsNullOrWhiteSpace(quest.NameLocaleKey))
            {
                retain.Add(quest.NameLocaleKey);
            }

            retain.Add($"{questId.Value} name");
            retain.Add($"{questId.Value} Name");

            if (quest.StoryChapterId is { } chapterId)
            {
                retain.Add($"{chapterId.Value} name");
                retain.Add($"{chapterId.Value} Name");
            }

            RetainConditionLocaleKeys(quest.Conditions.AvailableForStart, retain);
            RetainConditionLocaleKeys(quest.Conditions.AvailableForFinish, retain);
            RetainConditionLocaleKeys(quest.Conditions.Fail, retain);
            RetainConditionLocaleKeys(quest.Conditions.AutoStart, retain);

            RetainRewardLocaleKeys(quest.Rewards.Started, retain);
            RetainRewardLocaleKeys(quest.Rewards.Success, retain);
            RetainRewardLocaleKeys(quest.Rewards.Fail, retain);
        }

        foreach (var cfgId in configReferencedIds)
        {
            retain.Add(cfgId);
            retain.Add($"{cfgId} Name");
            retain.Add($"{cfgId} name");
        }

        return retain;
    }

    private static void RetainConditionLocaleKeys(IReadOnlyList<QuestCondition> conditions, HashSet<string> retain)
    {
        foreach (var cond in conditions)
        {
            if (string.Equals(cond.ConditionType, "CompletableItem", StringComparison.Ordinal))
            {
                foreach (var target in cond.Targets)
                {
                    if (!string.IsNullOrWhiteSpace(target))
                    {
                        retain.Add($"{target} Name");
                        if (MongoId.TryParse(target, out var itemId))
                        {
                            retain.Add($"{itemId.Value} Name");
                        }
                    }
                }
            }

            RetainConditionLocaleKeys(cond.CounterConditions, retain);
            RetainConditionLocaleKeys(cond.VisibilityConditions, retain);
        }
    }

    private static void RetainRewardLocaleKeys(IReadOnlyList<QuestReward> rewards, HashSet<string> retain)
    {
        foreach (var reward in rewards)
        {
            if (string.IsNullOrWhiteSpace(reward.Target))
            {
                continue;
            }

            if (reward.Type is "CustomizationDirect" or "Achievement")
            {
                retain.Add($"{reward.Target} Name");
                retain.Add($"{reward.Target} name");
            }
            else if (string.Equals(reward.Type, "LocationUnlock", StringComparison.Ordinal))
            {
                retain.Add($"{reward.Target} Name");
                if (MongoId.TryParse(reward.Target, out var locId))
                {
                    retain.Add($"{locId.Value} Name");
                }
            }
            else if (string.Equals(reward.Type, "TraderDialogueUnlock", StringComparison.Ordinal))
            {
                retain.Add($"{reward.Target} Nickname");
                if (MongoId.TryParse(reward.Target, out var tid))
                {
                    retain.Add($"{tid.Value} Nickname");
                }
            }
        }
    }
}
