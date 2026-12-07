using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

public static class BotReader
{
    public static BotsSection ReadBots(string databaseDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseDir);

        var botsDir = Path.Combine(databaseDir, "bots");
        if (!Directory.Exists(botsDir))
        {
            return BotsSection.Empty;
        }

        var core = ReadCore(Path.Combine(botsDir, "core.json"));
        var types = ReadBotTypes(Path.Combine(botsDir, "types"));

        return new BotsSection(Core: core, Types: types);
    }

    internal static string FormatBodyPartVariantSignature(IReadOnlyDictionary<string, BotMinMaxRange> variant)
    {
        var sb = new StringBuilder();
        foreach (var (part, range) in variant.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            if (sb.Length > 0)
            {
                sb.Append('|');
            }

            sb.Append(CultureInfo.InvariantCulture, $"{part}:{range.Min:R}..{range.Max:R}");
        }

        return sb.ToString();
    }

    internal static List<IReadOnlyDictionary<string, BotMinMaxRange>> NormalizeBodyPartVariants(
        IEnumerable<IReadOnlyDictionary<string, BotMinMaxRange>> rawVariants)
    {
        var normalized = new List<(IReadOnlyDictionary<string, BotMinMaxRange> Variant, string Signature)>();
        foreach (var raw in rawVariants)
        {
            var sorted = new SortedDictionary<string, BotMinMaxRange>(StringComparer.Ordinal);
            foreach (var (part, range) in raw)
            {
                sorted[part] = new BotMinMaxRange(
                    LoaderJsonHelpers.RoundCanonical(range.Min),
                    LoaderJsonHelpers.RoundCanonical(range.Max));
            }

            if (sorted.Count > 0)
            {
                normalized.Add((sorted, FormatBodyPartVariantSignature(sorted)));
            }
        }

        normalized.Sort(static (a, b) => string.CompareOrdinal(a.Signature, b.Signature));
        return normalized.Select(static x => x.Variant).ToList();
    }

    private static JsonElement ReadCore(string corePath)
    {
        if (!File.Exists(corePath))
        {
            return BotsSection.EmptyJsonObject;
        }

        using var doc = LoaderJsonHelpers.ParseFile(corePath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Expected JSON object root in '{corePath}'.");
        }

        return HideoutReader.CanonicalizeElement(doc.RootElement, stripIdProperty: false);
    }

    private static SortedDictionary<string, BotTypeData> ReadBotTypes(string typesDir)
    {
        var result = new SortedDictionary<string, BotTypeData>(StringComparer.Ordinal);
        if (!Directory.Exists(typesDir))
        {
            return result;
        }

        var files = Directory.GetFiles(typesDir, "*.json")
            .OrderBy(static p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase)
            .ThenBy(static p => Path.GetFileNameWithoutExtension(p), StringComparer.Ordinal)
            .ToArray();

        foreach (var filePath in files)
        {
            var botKey = Path.GetFileNameWithoutExtension(filePath).ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(botKey))
            {
                continue;
            }

            using var doc = LoaderJsonHelpers.ParseFile(filePath);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Expected JSON object root in '{filePath}'.");
            }

            // Deliberately skip procedural/ephemeral blobs: appearance, firstName, lastName,
            // weaponBuilds, equipmentBuilds, modWeights, difficulty, difficultyVariants.
            var health = ReadHealth(root);
            var experience = ReadExperience(root);
            var chances = ReadChances(root);
            var inventory = ReadInventory(root);
            var generation = ReadGeneration(root);
            var skills = ReadSkills(root);

            result[botKey] = new BotTypeData(
                BotType: botKey,
                Health: health,
                Experience: experience,
                Chances: chances,
                Inventory: inventory,
                Generation: generation,
                Skills: skills);
        }

        return result;
    }

    private static BotHealthSummary ReadHealth(JsonElement root)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "health", out var healthObj)
            || healthObj.ValueKind != JsonValueKind.Object)
        {
            return BotHealthSummary.Empty;
        }

        var hydration = ReadOptionalMinMaxRange(healthObj, "Hydration");
        var energy = ReadOptionalMinMaxRange(healthObj, "Energy");
        var temperature = ReadOptionalMinMaxRange(healthObj, "Temperature");

        var rawVariants = new List<IReadOnlyDictionary<string, BotMinMaxRange>>();
        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(healthObj, "BodyParts", out var bpArr)
            && bpArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var variantEl in bpArr.EnumerateArray())
            {
                if (variantEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var dict = new SortedDictionary<string, BotMinMaxRange>(StringComparer.Ordinal);
                foreach (var partProp in variantEl.EnumerateObject())
                {
                    if (ParseMinMaxObject(partProp.Value, $"health.BodyParts.{partProp.Name}") is { } range)
                    {
                        dict[partProp.Name] = range;
                    }
                }

                if (dict.Count > 0)
                {
                    rawVariants.Add(dict);
                }
            }
        }

        return new BotHealthSummary(
            Hydration: hydration,
            Energy: energy,
            Temperature: temperature,
            BodyPartVariants: NormalizeBodyPartVariants(rawVariants));
    }

    private static JsonElement ReadExperience(JsonElement root)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "experience", out var expObj)
            || expObj.ValueKind != JsonValueKind.Object)
        {
            return BotsSection.EmptyJsonObject;
        }

        return HideoutReader.CanonicalizeElement(expObj, stripIdProperty: false);
    }

    private static BotChancesSummary ReadChances(JsonElement root)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "chances", out var chObj)
            || chObj.ValueKind != JsonValueKind.Object)
        {
            return BotChancesSummary.Empty;
        }

        return new BotChancesSummary(
            Equipment: ReadStringDoubleMap(chObj, "equipment"),
            WeaponMods: ReadStringDoubleMap(chObj, "weaponMods"),
            EquipmentMods: ReadStringDoubleMap(chObj, "equipmentMods"));
    }

    private static BotInventorySummary ReadInventory(JsonElement root)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "inventory", out var invObj)
            || invObj.ValueKind != JsonValueKind.Object)
        {
            return BotInventorySummary.Empty;
        }

        var equipment = ReadNestedWeightedPoolMap(invObj, "equipment");
        var ammo = ReadNestedWeightedPoolMap(invObj, "Ammo");
        var items = ReadNestedWeightedPoolMap(invObj, "items");
        var mods = ReadModsMap(invObj);

        return new BotInventorySummary(
            Equipment: equipment,
            Ammo: ammo,
            Items: items,
            Mods: mods);
    }

    private static SortedDictionary<string, IReadOnlyDictionary<MongoId, double>> ReadNestedWeightedPoolMap(
        JsonElement invObj,
        string propName)
    {
        var result = new SortedDictionary<string, IReadOnlyDictionary<MongoId, double>>(StringComparer.Ordinal);
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(invObj, propName, out var outerObj)
            || outerObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var groupProp in outerObj.EnumerateObject())
        {
            var pool = ParseWeightedMongoIdPool(groupProp.Value, $"{propName}.{groupProp.Name}");
            if (pool.Count > 0)
            {
                result[groupProp.Name] = pool;
            }
        }

        return result;
    }

    private static SortedDictionary<MongoId, double> ParseWeightedMongoIdPool(JsonElement el, string context)
    {
        var pool = new SortedDictionary<MongoId, double>();
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var itemProp in el.EnumerateObject())
            {
                if (!MongoId.TryParse(itemProp.Name.AsSpan().Trim(), out var id)
                    || itemProp.Value.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                var weight = LoaderJsonHelpers.RoundCanonical(
                    LoaderJsonHelpers.ParseDoubleElement(itemProp.Value, $"{context}.{itemProp.Name}"));
                pool[id] = weight;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String
                    && item.GetString() is { } raw
                    && !string.IsNullOrWhiteSpace(raw)
                    && MongoId.TryParse(raw.AsSpan().Trim(), out var id))
                {
                    pool[id] = 1.0;
                }
            }
        }

        return pool;
    }

    private static SortedDictionary<MongoId, IReadOnlyDictionary<string, IReadOnlyList<MongoId>>> ReadModsMap(JsonElement invObj)
    {
        var result = new SortedDictionary<MongoId, IReadOnlyDictionary<string, IReadOnlyList<MongoId>>>();
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(invObj, "mods", out var modsObj)
            || modsObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var parentProp in modsObj.EnumerateObject())
        {
            if (!MongoId.TryParse(parentProp.Name.AsSpan().Trim(), out var parentId)
                || parentProp.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var slots = new SortedDictionary<string, IReadOnlyList<MongoId>>(StringComparer.Ordinal);
            foreach (var slotProp in parentProp.Value.EnumerateObject())
            {
                if (slotProp.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var modSet = new SortedSet<MongoId>();
                foreach (var modEl in slotProp.Value.EnumerateArray())
                {
                    if (modEl.ValueKind == JsonValueKind.String
                        && modEl.GetString() is { } raw
                        && !string.IsNullOrWhiteSpace(raw)
                        && MongoId.TryParse(raw.AsSpan().Trim(), out var modId))
                    {
                        modSet.Add(modId);
                    }
                }

                if (modSet.Count > 0)
                {
                    slots[slotProp.Name] = modSet.ToArray();
                }
            }

            if (slots.Count > 0)
            {
                result[parentId] = slots;
            }
        }

        return result;
    }

    private static SortedDictionary<string, BotGenerationCategory> ReadGeneration(JsonElement root)
    {
        var result = new SortedDictionary<string, BotGenerationCategory>(StringComparer.Ordinal);
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "generation", out var genObj)
            || genObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        var container = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(genObj, "items", out var itemsObj)
            && itemsObj.ValueKind == JsonValueKind.Object
            ? itemsObj
            : genObj;

        CollectGenerationCategories(container, prefix: string.Empty, depth: 0, result);
        return result;
    }

    private static void CollectGenerationCategories(
        JsonElement obj,
        string prefix,
        int depth,
        SortedDictionary<string, BotGenerationCategory> sink)
    {
        if (depth > 8 || obj.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var catPath = prefix.Length == 0 ? prop.Name : $"{prefix}.{prop.Name}";
            if (IsLeafGenerationCategory(prop.Value))
            {
                var weights = ReadStringDoubleMap(prop.Value, "weights");
                var whitelist = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(prop.Value, "whitelist", out var wlEl)
                    ? ParseWeightedMongoIdPool(wlEl, $"generation.{catPath}.whitelist")
                    : new SortedDictionary<MongoId, double>();
                var min = HideoutReader.RoundNullableCanonical(
                    LoaderJsonHelpers.ReadOptionalDoubleAllowString(prop.Value, "min", caseInsensitive: true));
                var max = HideoutReader.RoundNullableCanonical(
                    LoaderJsonHelpers.ReadOptionalDoubleAllowString(prop.Value, "max", caseInsensitive: true));

                sink[catPath] = new BotGenerationCategory(weights, whitelist, min, max);
            }
            else
            {
                CollectGenerationCategories(prop.Value, catPath, depth + 1, sink);
            }
        }
    }

    private static bool IsLeafGenerationCategory(JsonElement obj) =>
        LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, "weights", out _)
        || LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, "whitelist", out _)
        || LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, "min", out _)
        || LoaderJsonHelpers.TryGetPropertyCaseInsensitive(obj, "max", out _);

    private static SortedDictionary<string, BotMinMaxRange> ReadSkills(JsonElement root)
    {
        var result = new SortedDictionary<string, BotMinMaxRange>(StringComparer.Ordinal);
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "skills", out var skillsObj)
            || skillsObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(skillsObj, "Common", out var commonObj)
            || commonObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in commonObj.EnumerateObject())
        {
            if (ParseMinMaxObject(prop.Value, $"skills.Common.{prop.Name}") is { } range)
            {
                result[prop.Name] = range;
            }
        }

        return result;
    }

    private static SortedDictionary<string, double> ReadStringDoubleMap(JsonElement parentObj, string propName)
    {
        var result = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(parentObj, propName, out var mapObj)
            || mapObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in mapObj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            result[prop.Name] = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ParseDoubleElement(prop.Value, $"{propName}.{prop.Name}"));
        }

        return result;
    }

    private static BotMinMaxRange? ReadOptionalMinMaxRange(JsonElement parentObj, string propName) =>
        LoaderJsonHelpers.TryGetPropertyCaseInsensitive(parentObj, propName, out var el)
            ? ParseMinMaxObject(el, propName)
            : null;

    private static BotMinMaxRange? ParseMinMaxObject(JsonElement el, string context)
    {
        if (el.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var min = LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "min", caseInsensitive: true);
        var max = LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "max", caseInsensitive: true);
        if (min is null && max is null)
        {
            return null;
        }

        var effectiveMin = LoaderJsonHelpers.RoundCanonical(min ?? max ?? 0.0);
        var effectiveMax = LoaderJsonHelpers.RoundCanonical(max ?? min ?? 0.0);
        return new BotMinMaxRange(effectiveMin, effectiveMax);
    }
}
