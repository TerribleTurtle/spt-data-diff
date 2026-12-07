using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

public static class HideoutReader
{
    public static HideoutSection ReadHideout(string databaseDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseDir);

        var hideoutDir = Path.Combine(databaseDir, "hideout");
        if (!Directory.Exists(hideoutDir))
        {
            return HideoutSection.Empty;
        }

        var settings = ReadSettings(Path.Combine(hideoutDir, "settings.json"));
        var areas = ReadAreas(Path.Combine(hideoutDir, "areas.json"));
        var (recipes, scavRecipes) = ReadProduction(
            Path.Combine(hideoutDir, "production.json"),
            Path.Combine(hideoutDir, "scavcase.json"));
        var (custGlobals, custSlots) = ReadCustomisation(Path.Combine(hideoutDir, "customisation.json"));

        return new HideoutSection(
            Settings: settings,
            Areas: areas,
            Recipes: recipes,
            ScavRecipes: scavRecipes,
            CustomisationGlobals: custGlobals,
            CustomisationSlots: custSlots);
    }

    internal static JsonElement CanonicalizeElement(JsonElement element, bool stripIdProperty)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalElement(writer, element, stripIdProperty);
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    internal static string CanonicalElementText(JsonElement element, bool stripIdProperty = false)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalElement(writer, element, stripIdProperty);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static List<JsonElement> NormalizeCanonicalElementMultiset(
        IEnumerable<JsonElement> items,
        bool stripIdProperty)
    {
        var list = new List<(JsonElement Element, string Signature)>();
        foreach (var raw in items)
        {
            var canon = CanonicalizeElement(raw, stripIdProperty);
            var sig = CanonicalElementText(canon, stripIdProperty: false);
            list.Add((canon, sig));
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Signature, b.Signature));
        return list.Select(static x => x.Element).ToList();
    }

    internal static List<HideoutBonus> SortBonuses(IEnumerable<HideoutBonus> bonuses) =>
        bonuses
            .Select(static b => (
                Bonus: b with
                {
                    Value = RoundNullableCanonical(b.Value),
                    SkillType = NormalizeBlankToNull(b.SkillType),
                    Icon = NormalizeBlankToNull(b.Icon),
                    Filter = b.Filter.Distinct().Order().ToArray(),
                },
                Key: string.Empty))
            .Select(static x => (x.Bonus, Key: FormatBonusSortKey(x.Bonus)))
            .OrderBy(static x => x.Key, StringComparer.Ordinal)
            .Select(static x => x.Bonus)
            .ToList();

    internal static List<HideoutImprovement> SortImprovements(IEnumerable<HideoutImprovement> improvements) =>
        improvements
            .Select(static imp =>
            {
                var norm = new HideoutImprovement(
                    ImprovementTime: LoaderJsonHelpers.RoundCanonical(imp.ImprovementTime),
                    Requirements: NormalizeCanonicalElementMultiset(imp.Requirements, stripIdProperty: true),
                    Bonuses: SortBonuses(imp.Bonuses));
                return (Improvement: norm, Key: FormatImprovementSortKey(norm));
            })
            .OrderBy(static x => x.Key, StringComparer.Ordinal)
            .Select(static x => x.Improvement)
            .ToList();

    internal static string FormatBonusSortKey(HideoutBonus bonus)
    {
        var valStr = bonus.Value is { } v ? v.ToString("R", CultureInfo.InvariantCulture) : "null";
        var filterStr = bonus.Filter.Count == 0 ? string.Empty : string.Join(',', bonus.Filter.Select(static f => f.Value));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{bonus.Type}|{valStr}|{bonus.Passive}|{bonus.Production}|{bonus.Visible}|{bonus.SkillType ?? string.Empty}|{bonus.Icon ?? string.Empty}|{bonus.TemplateId?.Value ?? string.Empty}|{filterStr}");
    }

    internal static string FormatImprovementSortKey(HideoutImprovement imp)
    {
        var reqPart = string.Join(';', imp.Requirements.Select(static r => CanonicalElementText(r)));
        var bonusPart = string.Join(';', imp.Bonuses.Select(FormatBonusSortKey));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{imp.ImprovementTime:R}|[{reqPart}]|[{bonusPart}]");
    }

    internal static double? RoundNullableCanonical(double? value) =>
        value is { } v ? LoaderJsonHelpers.RoundCanonical(v) : null;

    internal static string? NormalizeBlankToNull(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    private static JsonElement ReadSettings(string settingsPath)
    {
        if (!File.Exists(settingsPath))
        {
            return HideoutSection.Empty.Settings;
        }

        using var doc = LoaderJsonHelpers.ParseFile(settingsPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Expected JSON object root in '{settingsPath}'.");
        }

        return CanonicalizeElement(doc.RootElement, stripIdProperty: false);
    }

    private static SortedDictionary<MongoId, HideoutAreaEntry> ReadAreas(string areasPath)
    {
        var result = new SortedDictionary<MongoId, HideoutAreaEntry>();
        if (!File.Exists(areasPath))
        {
            return result;
        }

        using var doc = LoaderJsonHelpers.ParseFile(areasPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Expected JSON array root in '{areasPath}'.");
        }

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var rawId = LoaderJsonHelpers.ReadOptionalString(el, "_id");
            if (string.IsNullOrWhiteSpace(rawId) || !MongoId.TryParse(rawId.AsSpan().Trim(), out var id))
            {
                continue;
            }

            var areaType = LoaderJsonHelpers.ReadIntAllowString(el, "type");
            var enabled = LoaderJsonHelpers.ReadOptionalBool(el, "enabled") ?? true;
            var needsFuel = LoaderJsonHelpers.ReadOptionalBool(el, "needsFuel") ?? false;
            var takeFromSlotLocked = LoaderJsonHelpers.ReadOptionalBool(el, "takeFromSlotLocked") ?? false;
            var craftGivesExp = LoaderJsonHelpers.ReadOptionalBool(el, "craftGivesExp") ?? false;
            var displayLevel = LoaderJsonHelpers.ReadOptionalBool(el, "displayLevel") ?? false;
            var enableAreaRequirements = LoaderJsonHelpers.ReadOptionalBool(el, "enableAreaRequirements") ?? false;
            var parentArea = ReadOptionalMongoId(el, "parentArea");
            var requirements = ReadCanonicalElementList(el, "requirements", stripIdProperty: true);

            var stages = new SortedDictionary<string, HideoutStage>(StringComparer.Ordinal);
            if (el.TryGetProperty("stages", out var stagesObj) && stagesObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var stageProp in stagesObj.EnumerateObject())
                {
                    if (stageProp.Value.ValueKind == JsonValueKind.Object)
                    {
                        stages[stageProp.Name] = ParseStage(stageProp.Value);
                    }
                }
            }

            result[id] = new HideoutAreaEntry(
                Id: id,
                Type: areaType,
                Enabled: enabled,
                NeedsFuel: needsFuel,
                TakeFromSlotLocked: takeFromSlotLocked,
                CraftGivesExp: craftGivesExp,
                DisplayLevel: displayLevel,
                EnableAreaRequirements: enableAreaRequirements,
                ParentArea: parentArea,
                Requirements: requirements,
                Stages: stages);
        }

        return result;
    }

    private static HideoutStage ParseStage(JsonElement stageObj)
    {
        var constructionTime = LoaderJsonHelpers.RoundCanonical(
            LoaderJsonHelpers.ReadDoubleAllowString(stageObj, "constructionTime"));
        var slots = LoaderJsonHelpers.ReadIntAllowString(stageObj, "slots");
        var autoUpgrade = LoaderJsonHelpers.ReadOptionalBool(stageObj, "autoUpgrade") ?? false;
        var displayInterface = LoaderJsonHelpers.ReadOptionalBool(stageObj, "displayInterface") ?? false;
        var container = ReadOptionalMongoId(stageObj, "container");
        var globalCounterId = NormalizeBlankToNull(LoaderJsonHelpers.ReadOptionalString(stageObj, "globalCounterId"));
        var requirements = ReadCanonicalElementList(stageObj, "requirements", stripIdProperty: true);
        var bonuses = ReadBonuses(stageObj, "bonuses");
        var improvements = ReadImprovements(stageObj, "improvements");

        return new HideoutStage(
            ConstructionTime: constructionTime,
            Slots: slots,
            AutoUpgrade: autoUpgrade,
            DisplayInterface: displayInterface,
            Container: container,
            GlobalCounterId: globalCounterId,
            Requirements: requirements,
            Bonuses: bonuses,
            Improvements: improvements);
    }

    private static List<HideoutBonus> ReadBonuses(JsonElement parentObj, string propName)
    {
        if (!parentObj.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var rawList = new List<HideoutBonus>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // Ephemeral bonuses[].id is deliberately ignored here
            var type = LoaderJsonHelpers.ReadOptionalString(el, "type") ?? string.Empty;
            var value = RoundNullableCanonical(LoaderJsonHelpers.ReadOptionalDoubleAllowString(el, "value"));
            var passive = LoaderJsonHelpers.ReadOptionalBool(el, "passive") ?? false;
            var production = LoaderJsonHelpers.ReadOptionalBool(el, "production") ?? false;
            var visible = LoaderJsonHelpers.ReadOptionalBool(el, "visible") ?? false;
            var skillType = NormalizeBlankToNull(LoaderJsonHelpers.ReadOptionalString(el, "skillType"));
            var icon = NormalizeBlankToNull(LoaderJsonHelpers.ReadOptionalString(el, "icon"));
            var templateId = ReadOptionalMongoId(el, "templateId");
            var filter = LoaderJsonHelpers.ReadSortedMongoIdSet(el, "filter");

            rawList.Add(new HideoutBonus(
                Type: type,
                Value: value,
                Passive: passive,
                Production: production,
                Visible: visible,
                SkillType: skillType,
                Icon: icon,
                TemplateId: templateId,
                Filter: filter));
        }

        return SortBonuses(rawList);
    }

    private static List<HideoutImprovement> ReadImprovements(JsonElement parentObj, string propName)
    {
        if (!parentObj.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var rawList = new List<HideoutImprovement>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // Ephemeral improvements[].id and improvements[].bonuses[].id are deliberately ignored here
            var improvementTime = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "improvementTime"));
            var requirements = ReadCanonicalElementList(el, "requirements", stripIdProperty: true);
            var bonuses = ReadBonuses(el, "bonuses");

            rawList.Add(new HideoutImprovement(
                ImprovementTime: improvementTime,
                Requirements: requirements,
                Bonuses: bonuses));
        }

        return SortImprovements(rawList);
    }

    private static (
        SortedDictionary<MongoId, HideoutRecipeEntry> Recipes,
        SortedDictionary<MongoId, HideoutScavRecipeEntry> ScavRecipes) ReadProduction(
        string productionPath,
        string scavCaseFallbackPath)
    {
        var recipes = new SortedDictionary<MongoId, HideoutRecipeEntry>();
        var scavRecipes = new SortedDictionary<MongoId, HideoutScavRecipeEntry>();

        if (File.Exists(productionPath))
        {
            using var doc = LoaderJsonHelpers.ParseFile(productionPath);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("recipes", out var recipesArr) && recipesArr.ValueKind == JsonValueKind.Array)
                {
                    PopulateRecipes(recipesArr, recipes);
                }

                if (root.TryGetProperty("scavRecipes", out var scavArr) && scavArr.ValueKind == JsonValueKind.Array)
                {
                    PopulateScavRecipes(scavArr, scavRecipes);
                }
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                PopulateRecipes(root, recipes);
            }
            else
            {
                throw new InvalidDataException($"Expected JSON object or array root in '{productionPath}'.");
            }
        }

        if (scavRecipes.Count == 0 && File.Exists(scavCaseFallbackPath))
        {
            using var scavDoc = LoaderJsonHelpers.ParseFile(scavCaseFallbackPath);
            var scavRoot = scavDoc.RootElement;
            if (scavRoot.ValueKind == JsonValueKind.Array)
            {
                PopulateScavRecipes(scavRoot, scavRecipes);
            }
            else if (scavRoot.ValueKind == JsonValueKind.Object
                && scavRoot.TryGetProperty("scavRecipes", out var scavArr)
                && scavArr.ValueKind == JsonValueKind.Array)
            {
                PopulateScavRecipes(scavArr, scavRecipes);
            }
        }

        return (recipes, scavRecipes);
    }

    private static void PopulateRecipes(JsonElement recipesArr, SortedDictionary<MongoId, HideoutRecipeEntry> recipes)
    {
        foreach (var el in recipesArr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var idOpt = ReadOptionalMongoId(el, "_id");
            var endProductOpt = ReadOptionalMongoId(el, "endProduct");
            if (idOpt is not { } id || endProductOpt is not { } endProduct)
            {
                continue;
            }

            var areaType = LoaderJsonHelpers.ReadIntAllowString(el, "areaType");
            var count = LoaderJsonHelpers.ReadIntAllowString(el, "count", defaultValue: 1);
            var productionTime = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "productionTime"));
            var productionLimitCount = LoaderJsonHelpers.ReadIntAllowString(el, "productionLimitCount");
            var continuous = LoaderJsonHelpers.ReadOptionalBool(el, "continuous") ?? false;
            var locked = LoaderJsonHelpers.ReadOptionalBool(el, "locked") ?? false;
            var needFuel = LoaderJsonHelpers.ReadOptionalBool(el, "needFuelForAllProductionTime") ?? false;
            var isEncoded = LoaderJsonHelpers.ReadOptionalBool(el, "isEncoded") ?? false;
            var isCodeProduction = LoaderJsonHelpers.ReadOptionalBool(el, "isCodeProduction") ?? false;

            // Canonicalize requirements without assuming optional properties like questId exist on QuestComplete
            var requirements = ReadCanonicalElementList(el, "requirements", stripIdProperty: true);

            recipes[id] = new HideoutRecipeEntry(
                Id: id,
                AreaType: areaType,
                EndProduct: endProduct,
                Count: count,
                ProductionTime: productionTime,
                ProductionLimitCount: productionLimitCount,
                Continuous: continuous,
                Locked: locked,
                NeedFuelForAllProductionTime: needFuel,
                IsEncoded: isEncoded,
                IsCodeProduction: isCodeProduction,
                Requirements: requirements);
        }
    }

    private static void PopulateScavRecipes(
        JsonElement scavArr,
        SortedDictionary<MongoId, HideoutScavRecipeEntry> scavRecipes)
    {
        foreach (var el in scavArr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object || ReadOptionalMongoId(el, "_id") is not { } id)
            {
                continue;
            }

            var productionTime = LoaderJsonHelpers.RoundCanonical(
                LoaderJsonHelpers.ReadDoubleAllowString(el, "productionTime"));
            var requirements = ReadCanonicalElementList(el, "requirements", stripIdProperty: true);
            var endProducts = new SortedDictionary<string, ScavRecipeProductRange>(StringComparer.Ordinal);

            if (el.TryGetProperty("endProducts", out var epObj) && epObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in epObj.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        var min = LoaderJsonHelpers.ReadIntAllowString(prop.Value, "min");
                        var max = LoaderJsonHelpers.ReadIntAllowString(prop.Value, "max");
                        endProducts[prop.Name] = new ScavRecipeProductRange(min, max);
                    }
                }
            }

            scavRecipes[id] = new HideoutScavRecipeEntry(
                Id: id,
                ProductionTime: productionTime,
                Requirements: requirements,
                EndProducts: endProducts);
        }
    }

    private static (
        SortedDictionary<MongoId, HideoutCustomisationEntry> Globals,
        SortedDictionary<MongoId, HideoutCustomisationSlotEntry> Slots) ReadCustomisation(string customisationPath)
    {
        var globals = new SortedDictionary<MongoId, HideoutCustomisationEntry>();
        var slots = new SortedDictionary<MongoId, HideoutCustomisationSlotEntry>();
        if (!File.Exists(customisationPath))
        {
            return (globals, slots);
        }

        using var doc = LoaderJsonHelpers.ParseFile(customisationPath);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Expected JSON object root in '{customisationPath}'.");
        }

        if (root.TryGetProperty("globals", out var globalsArr) && globalsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in globalsArr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object || ReadOptionalMongoId(el, "id") is not { } id)
                {
                    continue;
                }

                var type = LoaderJsonHelpers.ReadOptionalString(el, "type") ?? string.Empty;
                var systemName = LoaderJsonHelpers.ReadOptionalString(el, "systemName") ?? string.Empty;
                var index = LoaderJsonHelpers.ReadIntAllowString(el, "index");
                var isEnabled = LoaderJsonHelpers.ReadOptionalBool(el, "isEnabled") ?? true;
                var itemId = ReadOptionalMongoId(el, "itemId");
                var conditions = ReadCanonicalElementList(el, "conditions", stripIdProperty: true);

                globals[id] = new HideoutCustomisationEntry(
                    Id: id,
                    Type: type,
                    SystemName: systemName,
                    Index: index,
                    IsEnabled: isEnabled,
                    ItemId: itemId,
                    Conditions: conditions);
            }
        }

        if (root.TryGetProperty("slots", out var slotsArr) && slotsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in slotsArr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object || ReadOptionalMongoId(el, "id") is not { } id)
                {
                    continue;
                }

                var type = LoaderJsonHelpers.ReadOptionalString(el, "type") ?? string.Empty;
                var systemName = LoaderJsonHelpers.ReadOptionalString(el, "systemName") ?? string.Empty;
                var slotId = LoaderJsonHelpers.ReadOptionalString(el, "slotId") ?? string.Empty;
                var areaTypeId = LoaderJsonHelpers.ReadIntAllowString(el, "areaTypeId");
                var index = LoaderJsonHelpers.ReadIntAllowString(el, "index");
                var isEnabled = LoaderJsonHelpers.ReadOptionalBool(el, "isEnabled") ?? true;
                var conditions = ReadCanonicalElementList(el, "conditions", stripIdProperty: true);

                slots[id] = new HideoutCustomisationSlotEntry(
                    Id: id,
                    Type: type,
                    SystemName: systemName,
                    SlotId: slotId,
                    AreaTypeId: areaTypeId,
                    Index: index,
                    IsEnabled: isEnabled,
                    Conditions: conditions);
            }
        }

        return (globals, slots);
    }

    private static List<JsonElement> ReadCanonicalElementList(JsonElement parentObj, string propName, bool stripIdProperty)
    {
        if (!parentObj.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return NormalizeCanonicalElementMultiset(arr.EnumerateArray(), stripIdProperty);
    }

    private static MongoId? ReadOptionalMongoId(JsonElement obj, string propName)
    {
        var raw = LoaderJsonHelpers.ReadOptionalString(obj, propName);
        return !string.IsNullOrWhiteSpace(raw) && MongoId.TryParse(raw.AsSpan().Trim(), out var id)
            ? id
            : null;
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement element, bool stripIdProperty)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                writer.WriteStartObject();
                var props = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    if (stripIdProperty && prop.Name is "id" or "_id")
                    {
                        continue;
                    }

                    props[prop.Name] = prop.Value;
                }

                foreach (var (name, val) in props)
                {
                    writer.WritePropertyName(name);
                    if (string.Equals(name, "gameVersions", StringComparison.Ordinal)
                        && val.ValueKind == JsonValueKind.Array
                        && TryReadSortedStrings(val, out var sortedStrings))
                    {
                        writer.WriteStartArray();
                        foreach (var s in sortedStrings)
                        {
                            writer.WriteStringValue(s);
                        }

                        writer.WriteEndArray();
                    }
                    else if (string.Equals(name, "filter", StringComparison.Ordinal)
                        && val.ValueKind == JsonValueKind.Array
                        && TryReadSortedMongoIds(val, out var sortedIds))
                    {
                        writer.WriteStartArray();
                        foreach (var id in sortedIds)
                        {
                            writer.WriteStringValue(id.Value);
                        }

                        writer.WriteEndArray();
                    }
                    else
                    {
                        WriteCanonicalElement(writer, val, stripIdProperty);
                    }
                }

                writer.WriteEndObject();
                break;
            }

            case JsonValueKind.Array:
            {
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalElement(writer, item, stripIdProperty);
                }

                writer.WriteEndArray();
                break;
            }

            case JsonValueKind.Number:
            {
                if (element.TryGetDecimal(out var dec))
                {
                    if (dec == 0m)
                    {
                        dec = 0m;
                    }

                    writer.WriteRawValue(
                        dec.ToString("0.#############################", CultureInfo.InvariantCulture),
                        skipInputValidation: true);
                }
                else
                {
                    var dbl = LoaderJsonHelpers.ParseDoubleElement(element, "hideoutNumber");
                    writer.WriteRawValue(dbl.ToString("R", CultureInfo.InvariantCulture), skipInputValidation: true);
                }

                break;
            }

            case JsonValueKind.String:
            {
                var str = element.GetString();
                if (!string.IsNullOrWhiteSpace(str)
                    && str.Length == MongoId.HexLength
                    && MongoId.TryParse(str, out var normId))
                {
                    writer.WriteStringValue(normId.Value);
                }
                else
                {
                    writer.WriteStringValue(str);
                }

                break;
            }

            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static bool TryReadSortedStrings(JsonElement arr, out List<string> sorted)
    {
        sorted = new List<string>(arr.GetArrayLength());
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } s)
            {
                return false;
            }

            sorted.Add(s);
        }

        sorted.Sort(StringComparer.Ordinal);
        return true;
    }

    private static bool TryReadSortedMongoIds(JsonElement arr, out SortedSet<MongoId> sorted)
    {
        sorted = [];
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var raw = item.GetString();
            if (string.IsNullOrWhiteSpace(raw) || !MongoId.TryParse(raw.AsSpan().Trim(), out var id))
            {
                return false;
            }

            sorted.Add(id);
        }

        return true;
    }
}
