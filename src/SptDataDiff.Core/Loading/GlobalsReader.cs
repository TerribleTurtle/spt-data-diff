using System.Buffers;
using System.Globalization;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

public static class GlobalsReader
{
    public static GlobalsSection ReadGlobals(string databaseDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseDir);

        var globalsPath = Path.Combine(databaseDir, "globals.json");
        if (!File.Exists(globalsPath))
        {
            return GlobalsSection.Empty;
        }

        using var doc = LoaderJsonHelpers.ParseFile(globalsPath);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Expected JSON object root in '{globalsPath}'.");
        }

        var hasConfigObj = LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "config", out var rawConfig)
            && rawConfig.ValueKind == JsonValueKind.Object;

        var mastering = ReadMastering(root, hasConfigObj ? rawConfig : default);
        var config = hasConfigObj
            ? CanonicalizeConfigWithoutExtractedKeys(rawConfig)
            : GlobalsSection.Empty.Config;
        var itemPresets = ReadItemPresets(root);
        var botPresets = ReadBotPresets(root);
        var weaponScatterings = ReadWeaponScatterings(root, hasConfigObj ? rawConfig : default);
        var locationInfection = ReadLocationInfection(root);

        return new GlobalsSection(
            Config: config,
            Mastering: mastering,
            ItemPresets: itemPresets,
            BotPresets: botPresets,
            WeaponScatterings: weaponScatterings,
            LocationInfection: locationInfection);
    }

    private static JsonElement CanonicalizeConfigWithoutExtractedKeys(JsonElement configObj)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            var props = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var prop in configObj.EnumerateObject())
            {
                if (string.Equals(prop.Name, "Mastering", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(prop.Name, "BotWeaponScatterings", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(prop.Name, "WeaponScatterings", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                props[prop.Name] = prop.Value;
            }

            foreach (var (name, val) in props)
            {
                writer.WritePropertyName(name);
                var canonChild = HideoutReader.CanonicalizeElement(val, stripIdProperty: false);
                canonChild.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static SortedDictionary<string, WeaponMasteringEntry> ReadMastering(JsonElement root, JsonElement configObj)
    {
        var result = new SortedDictionary<string, WeaponMasteringEntry>(StringComparer.Ordinal);

        JsonElement masteringArr = default;
        var found = (configObj.ValueKind == JsonValueKind.Object
                && LoaderJsonHelpers.TryGetPropertyCaseInsensitive(configObj, "Mastering", out masteringArr)
                && masteringArr.ValueKind == JsonValueKind.Array)
            || (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "Mastering", out masteringArr)
                && masteringArr.ValueKind == JsonValueKind.Array);

        if (!found)
        {
            return result;
        }

        foreach (var el in masteringArr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = LoaderJsonHelpers.ReadOptionalString(el, "Name", caseInsensitive: true)?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var level2 = LoaderJsonHelpers.ReadIntAllowString(el, "Level2", caseInsensitive: true);
            var level3 = LoaderJsonHelpers.ReadIntAllowString(el, "Level3", caseInsensitive: true);
            var templates = LoaderJsonHelpers.ReadSortedMongoIdSet(el, "Templates", caseInsensitive: true);

            result[name] = new WeaponMasteringEntry(
                Name: name,
                Level2: level2,
                Level3: level3,
                Templates: templates);
        }

        return result;
    }

    private static SortedDictionary<MongoId, GlobalItemPresetEntry> ReadItemPresets(JsonElement root)
    {
        var result = new SortedDictionary<MongoId, GlobalItemPresetEntry>();
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "ItemPresets", out var presetsObj)
            || presetsObj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in presetsObj.EnumerateObject())
        {
            var el = prop.Value;
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var rawId = LoaderJsonHelpers.ReadOptionalString(el, "_id") ?? prop.Name;
            if (string.IsNullOrWhiteSpace(rawId) || !MongoId.TryParse(rawId.AsSpan().Trim(), out var id))
            {
                continue;
            }

            var name = LoaderJsonHelpers.ReadOptionalString(el, "_name") ?? string.Empty;
            var type = LoaderJsonHelpers.ReadOptionalString(el, "_type") ?? "Preset";
            var changeWeaponName = LoaderJsonHelpers.ReadOptionalBool(el, "_changeWeaponName") ?? false;
            var encyclopedia = ReadOptionalMongoId(el, "_encyclopedia");
            var presetParentId = ConfigsDiffEngine.NormalizeInstanceId(LoaderJsonHelpers.ReadOptionalString(el, "_parent"));

            var hasItems = el.TryGetProperty("_items", out var itemsArr) && itemsArr.ValueKind == JsonValueKind.Array;
            var rootTpl = ResolvePresetRootTpl(hasItems ? itemsArr : default, presetParentId, encyclopedia);
            var canonicalItems = hasItems
                ? ConfigsDiffEngine.CanonicalizeFlatItemTrees(itemsArr, presetParentId)
                : GlobalsSection.EmptyJsonArray;

            result[id] = new GlobalItemPresetEntry(
                Id: id,
                Name: name,
                Type: type,
                ChangeWeaponName: changeWeaponName,
                Encyclopedia: encyclopedia,
                RootTpl: rootTpl,
                CanonicalItems: canonicalItems);
        }

        return result;
    }

    private static MongoId? ResolvePresetRootTpl(JsonElement itemsArr, string? presetParentId, MongoId? encyclopedia)
    {
        if (itemsArr.ValueKind != JsonValueKind.Array)
        {
            return encyclopedia;
        }

        var normalizedPresetParent = ConfigsDiffEngine.NormalizeInstanceId(presetParentId);
        var entries = new List<(string? Id, string? ParentId, MongoId? Tpl)>();
        var idsPresent = new HashSet<string>(StringComparer.Ordinal);
        MongoId? matchedParentTpl = null;
        MongoId? minAllTpl = null;

        foreach (var item in itemsArr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var itemId = ConfigsDiffEngine.NormalizeInstanceId(LoaderJsonHelpers.ReadOptionalString(item, "_id"));
            var parentId = ConfigsDiffEngine.NormalizeInstanceId(LoaderJsonHelpers.ReadOptionalString(item, "parentId"));
            var tplOpt = ReadOptionalMongoId(item, "_tpl");

            if (itemId is not null)
            {
                idsPresent.Add(itemId);
            }

            if (tplOpt is { } tpl)
            {
                minAllTpl = MinMongoId(minAllTpl, tpl);
                if (normalizedPresetParent is not null
                    && string.Equals(itemId, normalizedPresetParent, StringComparison.Ordinal))
                {
                    matchedParentTpl = MinMongoId(matchedParentTpl, tpl);
                }
            }

            entries.Add((itemId, parentId, tplOpt));
        }

        if (matchedParentTpl is not null)
        {
            return matchedParentTpl;
        }

        if (encyclopedia is not null)
        {
            return encyclopedia;
        }

        MongoId? minRootTpl = null;
        foreach (var (_, parentId, tplOpt) in entries)
        {
            if (tplOpt is { } tpl && (parentId is null || !idsPresent.Contains(parentId)))
            {
                minRootTpl = MinMongoId(minRootTpl, tpl);
            }
        }

        return minRootTpl ?? minAllTpl;
    }

    private static MongoId? MinMongoId(MongoId? current, MongoId candidate) =>
        current is null || candidate < current.Value ? candidate : current;

    private static SortedDictionary<string, JsonElement> ReadBotPresets(JsonElement root)
    {
        var result = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        if ((!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "bot_presets", out var arr)
                && !LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "BotPresets", out arr))
            || arr.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        var normalizedEntries = new List<(string BaseKey, JsonElement Canonical, string Signature)>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var role = LoaderJsonHelpers.ReadOptionalString(el, "Role", caseInsensitive: true)?.Trim() ?? string.Empty;
            var diff = LoaderJsonHelpers.ReadOptionalString(el, "BotDifficulty", caseInsensitive: true)?.Trim() ?? string.Empty;
            if (role.Length == 0 && diff.Length == 0)
            {
                continue;
            }

            var canon = HideoutReader.CanonicalizeElement(el, stripIdProperty: false);
            var sig = HideoutReader.CanonicalElementText(canon);
            normalizedEntries.Add(($"{role}:{diff}", canon, sig));
        }

        normalizedEntries.Sort(static (a, b) =>
        {
            var keyCmp = string.CompareOrdinal(a.BaseKey, b.BaseKey);
            return keyCmp != 0 ? keyCmp : string.CompareOrdinal(a.Signature, b.Signature);
        });

        var keyCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (baseKey, canon, _) in normalizedEntries)
        {
            var nextCount = keyCounts.GetValueOrDefault(baseKey) + 1;
            keyCounts[baseKey] = nextCount;
            var finalKey = nextCount == 1
                ? baseKey
                : string.Create(CultureInfo.InvariantCulture, $"{baseKey}#{nextCount}");
            result[finalKey] = canon;
        }

        return result;
    }

    private static SortedDictionary<string, WeaponScatteringEntry> ReadWeaponScatterings(
        JsonElement root,
        JsonElement configObj)
    {
        var result = new SortedDictionary<string, WeaponScatteringEntry>(StringComparer.Ordinal);

        JsonElement arr = default;
        var found = (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "BotWeaponScatterings", out arr)
                && arr.ValueKind == JsonValueKind.Array)
            || (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "WeaponScatterings", out arr)
                && arr.ValueKind == JsonValueKind.Array)
            || (configObj.ValueKind == JsonValueKind.Object
                && LoaderJsonHelpers.TryGetPropertyCaseInsensitive(configObj, "BotWeaponScatterings", out arr)
                && arr.ValueKind == JsonValueKind.Array)
            || (configObj.ValueKind == JsonValueKind.Object
                && LoaderJsonHelpers.TryGetPropertyCaseInsensitive(configObj, "WeaponScatterings", out arr)
                && arr.ValueKind == JsonValueKind.Array);

        if (!found)
        {
            return result;
        }

        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = LoaderJsonHelpers.ReadOptionalString(el, "Name", caseInsensitive: true)?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var s1 = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "PriorityScatter1meter", caseInsensitive: true));
            var s10 = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "PriorityScatter10meter", caseInsensitive: true));
            var s100 = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "PriorityScatter100meter", caseInsensitive: true));

            result[name] = new WeaponScatteringEntry(name, s1, s10, s100);
        }

        return result;
    }

    private static SortedDictionary<string, double> ReadLocationInfection(JsonElement root)
    {
        var result = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "LocationInfection", out var obj)
            || obj.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            var val = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ParseDoubleElement(prop.Value, $"LocationInfection.{prop.Name}"));
            result[prop.Name] = val;
        }

        return result;
    }

    private static MongoId? ReadOptionalMongoId(JsonElement obj, string propName)
    {
        var raw = LoaderJsonHelpers.ReadOptionalString(obj, propName);
        return !string.IsNullOrWhiteSpace(raw) && MongoId.TryParse(raw.AsSpan().Trim(), out var id)
            ? id
            : null;
    }
}
