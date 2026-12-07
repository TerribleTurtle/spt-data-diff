using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

public readonly record struct ResolvedSptDataPaths(string DataRoot, string DatabaseDir);

public static class SptDataLoader
{
    public static bool TryResolveDataPaths(string inputPath, out ResolvedSptDataPaths resolved)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            resolved = default;
            return false;
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inputPath));
        if (!Directory.Exists(fullRoot))
        {
            resolved = default;
            return false;
        }

        ReadOnlySpan<string> candidateSubpaths =
        [
            string.Empty,
            "Server",
            "SPT_Data",
            Path.Combine("SPT_Data", "Server"),
            Path.Combine("SPT_Runtime", "SPT_Data"),
            Path.Combine("SPT_Runtime", "SPT_Data", "Server"),
            Path.Combine("Aki_Data", "Server"),
            "Aki_Data",
        ];

        foreach (var sub in candidateSubpaths)
        {
            var candidateRoot = sub.Length == 0 ? fullRoot : Path.Combine(fullRoot, sub);
            var candidateDb = Path.Combine(candidateRoot, "database");
            if (Directory.Exists(candidateDb))
            {
                resolved = new ResolvedSptDataPaths(candidateRoot, candidateDb);
                return true;
            }
        }

        if (string.Equals(Path.GetFileName(fullRoot), "database", StringComparison.OrdinalIgnoreCase)
            && (Directory.Exists(Path.Combine(fullRoot, "templates"))
                || File.Exists(Path.Combine(fullRoot, "globals.json"))))
        {
            var parentDir = Path.GetDirectoryName(fullRoot);
            var dataRoot = string.IsNullOrEmpty(parentDir) ? fullRoot : parentDir;
            resolved = new ResolvedSptDataPaths(dataRoot, fullRoot);
            return true;
        }

        resolved = default;
        return false;
    }

    public static SptSnapshot LoadFromDirectory(string sptDataPath)
    {
        ArgumentNullException.ThrowIfNull(sptDataPath);

        var fullRoot = Path.GetFullPath(sptDataPath);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"SPT_Data directory not found: '{fullRoot}'.");
        }

        if (!TryResolveDataPaths(fullRoot, out var resolved))
        {
            throw new DirectoryNotFoundException(
                $"Missing 'database' directory under '{fullRoot}' (also checked SPT_Data, SPT_Data/Server, and SPT_Runtime/SPT_Data layouts). Point to an SPT install root, SPT_Data directory, or '.json.gz' snapshot.");
        }

        var databaseDir = resolved.DatabaseDir;
        var (configs, configReferencedIds) = ConfigReader.ReadConfigs(resolved.DataRoot);
        var (items, economy) = ItemEconomyReader.ReadItemsAndEconomy(databaseDir);
        var customization = ItemEconomyReader.ReadCustomization(databaseDir);
        var locations = LocationReader.ReadLocations(databaseDir);
        var traders = TraderReader.ReadTraders(databaseDir);
        var (quests, embeddedQuestNames) = QuestReader.ReadQuests(databaseDir);
        var hideout = HideoutReader.ReadHideout(databaseDir);
        var globals = GlobalsReader.ReadGlobals(databaseDir);
        var bots = BotReader.ReadBots(databaseDir);
        var locales = LocaleReader.ReadAndPruneLocales(
            databaseDir,
            items,
            customization,
            economy,
            locations,
            traders,
            quests,
            embeddedQuestNames,
            configReferencedIds,
            hideout,
            globals);

        return new SptSnapshot(
            SchemaVersion: SchemaConstants.CurrentSchemaVersion,
            Locales: locales,
            Items: items,
            Economy: economy,
            Configs: configs,
            Locations: locations,
            Quests: quests,
            Traders: traders,
            Hideout: hideout,
            Globals: globals,
            Bots: bots,
            Customization: customization);
    }
}

internal static class LoaderJsonHelpers
{
    public static readonly JsonDocumentOptions PermissiveDocOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static JsonDocument ParseFile(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Required SPT data file not found: '{path}'.", path);
        }

        using var stream = File.OpenRead(path);
        return JsonDocument.Parse(stream, PermissiveDocOptions);
    }

    public static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    public static double RoundCanonical(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) < 1e-9)
        {
            return 0.0;
        }

        var rounded = Math.Round(value, 9, MidpointRounding.AwayFromZero);
        return rounded == 0.0 ? 0.0 : rounded;
    }

    public static double RoundShare(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) < 1e-12)
        {
            return 0.0;
        }

        var rounded = Math.Round(value, 12, MidpointRounding.AwayFromZero);
        return rounded == 0.0 ? 0.0 : rounded;
    }

    public static double EffectiveProbability(double probability, bool isAlwaysSpawn) =>
        (isAlwaysSpawn || probability >= 1.0) ? 1.0 : Math.Clamp(probability, 0.0, 1.0);

    public static double SumDeterministic(List<double> values)
    {
        if (values.Count == 0)
        {
            return 0.0;
        }

        if (values.Count == 1)
        {
            return NormalizeZero(values[0]);
        }

        var sorted = values.ToArray();
        Array.Sort(sorted);

        var sum = 0.0;
        var compensation = 0.0;
        for (var i = 0; i < sorted.Length; i++)
        {
            var term = sorted[i];
            var next = sum + term;
            if (Math.Abs(sum) >= Math.Abs(term))
            {
                compensation += (sum - next) + term;
            }
            else
            {
                compensation += (term - next) + sum;
            }

            sum = next;
        }

        return NormalizeZero(sum + compensation);
    }

    public static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static string? ReadOptionalString(JsonElement obj, string name, bool caseInsensitive = false)
    {
        var found = caseInsensitive
            ? TryGetPropertyCaseInsensitive(obj, name, out var el)
            : obj.TryGetProperty(name, out el);

        if (!found || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    public static bool? ReadOptionalBool(JsonElement obj, string name, bool caseInsensitive = false)
    {
        var found = caseInsensitive
            ? TryGetPropertyCaseInsensitive(obj, name, out var el)
            : obj.TryGetProperty(name, out el);

        if (!found || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(el.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }

    public static double? ReadOptionalDoubleAllowString(JsonElement obj, string name, bool caseInsensitive = false)
    {
        var found = caseInsensitive
            ? TryGetPropertyCaseInsensitive(obj, name, out var el)
            : obj.TryGetProperty(name, out el);

        if (!found || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(el.GetString()))
        {
            return null;
        }

        return ParseDoubleElement(el, name);
    }

    public static double ReadDoubleAllowString(JsonElement obj, string name, double defaultValue = 0.0, bool caseInsensitive = false) =>
        ReadOptionalDoubleAllowString(obj, name, caseInsensitive) ?? defaultValue;

    public static double ParseDoubleElement(JsonElement el, string contextName)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var num) && double.IsFinite(num))
        {
            return NormalizeZero(num);
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            var text = el.GetString()?.Trim();
            if (!string.IsNullOrEmpty(text)
                && double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed)
                && double.IsFinite(parsed))
            {
                return NormalizeZero(parsed);
            }
        }

        throw new InvalidDataException($"Expected finite numeric value for '{contextName}', got '{el.GetRawText()}'.");
    }

    public static int? ReadOptionalIntAllowString(JsonElement obj, string name, bool caseInsensitive = false)
    {
        var found = caseInsensitive
            ? TryGetPropertyCaseInsensitive(obj, name, out var el)
            : obj.TryGetProperty(name, out el);

        if (!found || el.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(el.GetString()))
        {
            return null;
        }

        return ParseWholeIntElement(el, name);
    }

    public static int ReadIntAllowString(JsonElement obj, string name, int defaultValue = 0, bool caseInsensitive = false) =>
        ReadOptionalIntAllowString(obj, name, caseInsensitive) ?? defaultValue;

    public static int ParseWholeIntElement(JsonElement el, string contextName)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt32(out var exactInt))
            {
                return exactInt;
            }

            if (el.TryGetDouble(out var dbl) && double.IsFinite(dbl))
            {
                var rounded = Math.Round(dbl, MidpointRounding.AwayFromZero);
                if (Math.Abs(dbl - rounded) < 1e-6 && rounded is >= int.MinValue and <= int.MaxValue)
                {
                    return (int)rounded;
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.String)
        {
            var text = el.GetString()?.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sInt))
                {
                    return sInt;
                }

                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var sDbl)
                    && double.IsFinite(sDbl))
                {
                    var rounded = Math.Round(sDbl, MidpointRounding.AwayFromZero);
                    if (Math.Abs(sDbl - rounded) < 1e-6 && rounded is >= int.MinValue and <= int.MaxValue)
                    {
                        return (int)rounded;
                    }
                }
            }
        }

        throw new InvalidDataException($"Expected integer/whole-float value for '{contextName}', got '{el.GetRawText()}'.");
    }

    public static int ParseStackObjectsCountOrDefault(JsonElement? updElement, int defaultValue = 1) =>
        ParseOptionalStackObjectsCount(updElement) ?? defaultValue;

    public static int? ParseOptionalStackObjectsCount(JsonElement? updElement)
    {
        if (updElement is not { ValueKind: JsonValueKind.Object } upd)
        {
            return null;
        }

        if (!TryGetPropertyCaseInsensitive(upd, "StackObjectsCount", out var stackEl)
            || stackEl.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (stackEl.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(stackEl.GetString()))
        {
            return null;
        }

        return ParseWholeIntElement(stackEl, "StackObjectsCount");
    }

    public static string? ExtractFireMode(JsonElement? updElement)
    {
        if (updElement is { ValueKind: JsonValueKind.Object } upd
            && TryGetPropertyCaseInsensitive(upd, "FireMode", out var fmObj)
            && fmObj.ValueKind == JsonValueKind.Object)
        {
            return ReadOptionalString(fmObj, "FireMode", caseInsensitive: true);
        }

        return null;
    }

    public static bool? ExtractFolded(JsonElement? updElement)
    {
        if (updElement is { ValueKind: JsonValueKind.Object } upd
            && TryGetPropertyCaseInsensitive(upd, "Foldable", out var foldObj)
            && foldObj.ValueKind == JsonValueKind.Object)
        {
            return ReadOptionalBool(foldObj, "Folded", caseInsensitive: true);
        }

        return null;
    }

    public static (double? Durability, double? MaxDurability) ExtractRepairable(JsonElement? updElement)
    {
        if (updElement is { ValueKind: JsonValueKind.Object } upd
            && TryGetPropertyCaseInsensitive(upd, "Repairable", out var repObj)
            && repObj.ValueKind == JsonValueKind.Object)
        {
            return (
                ReadOptionalDoubleAllowString(repObj, "Durability", caseInsensitive: true),
                ReadOptionalDoubleAllowString(repObj, "MaxDurability", caseInsensitive: true));
        }

        return (null, null);
    }

    public static MongoId[] ReadSortedMongoIdSet(JsonElement obj, string name, bool caseInsensitive = false)
    {
        var found = caseInsensitive
            ? TryGetPropertyCaseInsensitive(obj, name, out var arr)
            : obj.TryGetProperty(name, out arr);

        if (!found || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var set = new SortedSet<MongoId>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var raw = item.GetString();
                if (!string.IsNullOrWhiteSpace(raw) && MongoId.TryParse(raw.AsSpan().Trim(), out var id))
                {
                    set.Add(id);
                }
            }
        }

        return set.Count == 0 ? [] : set.ToArray();
    }

    public static JsonElement CanonicalizeJsonElement(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalElement(writer, element);
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    public static string CanonicalJsonText(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalElement(writer, element);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                writer.WriteStartObject();
                var props = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    props[prop.Name] = prop.Value;
                }

                foreach (var (name, val) in props)
                {
                    writer.WritePropertyName(name);
                    WriteCanonicalElement(writer, val);
                }

                writer.WriteEndObject();
                break;
            }

            case JsonValueKind.Array:
            {
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalElement(writer, item);
                }

                writer.WriteEndArray();
                break;
            }

            default:
                element.WriteTo(writer);
                break;
        }
    }
}
