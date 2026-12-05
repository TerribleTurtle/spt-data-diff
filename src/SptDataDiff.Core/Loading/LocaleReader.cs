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

    private static void RetainRewardLocaleKeys(IReadOnlyList<QuestReward> rewards, HashSet<string> retain)
    {
        foreach (var reward in rewards)
        {
            if (!string.IsNullOrWhiteSpace(reward.Target)
                && reward.Type is "CustomizationDirect" or "Achievement")
            {
                retain.Add($"{reward.Target} Name");
                retain.Add($"{reward.Target} name");
            }
        }
    }
}
