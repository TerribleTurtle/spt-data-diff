using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal static class ItemEconomyReader
{
    private static readonly JsonElement EmptyObjectElement = CreateEmptyObject();

    public static (SortedDictionary<MongoId, ItemTemplate> Items, EconomySection Economy) ReadItemsAndEconomy(string databaseDir)
    {
        var templatesDir = Path.Combine(databaseDir, "templates");
        var items = ReadItems(Path.Combine(templatesDir, "items.json"));
        var (categories, hbItems) = ReadHandbook(Path.Combine(templatesDir, "handbook.json"));
        var prices = ReadPrices(Path.Combine(templatesDir, "prices.json"));

        return (items, new EconomySection(categories, hbItems, prices));
    }

    public static SortedDictionary<MongoId, CustomizationTemplate> ReadCustomization(string databaseDir)
    {
        var customizationPath = Path.Combine(databaseDir, "templates", "customization.json");
        var customization = new SortedDictionary<MongoId, CustomizationTemplate>();
        if (!File.Exists(customizationPath))
        {
            return customization;
        }

        using var doc = LoaderJsonHelpers.ParseFile(customizationPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Expected JSON object root in '{customizationPath}'.");
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var entry = prop.Value;
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var idStr = LoaderJsonHelpers.ReadOptionalString(entry, "_id") ?? prop.Name;
            if (!MongoId.TryParse(idStr, out var id))
            {
                continue;
            }

            var name = LoaderJsonHelpers.ReadOptionalString(entry, "_name") ?? string.Empty;
            var parentRaw = LoaderJsonHelpers.ReadOptionalString(entry, "_parent");
            MongoId? parentId = !string.IsNullOrWhiteSpace(parentRaw) && MongoId.TryParse(parentRaw, out var pid)
                ? pid
                : null;

            var type = LoaderJsonHelpers.ReadOptionalString(entry, "_type") ?? string.Empty;
            var protoRaw = LoaderJsonHelpers.ReadOptionalString(entry, "_proto");
            MongoId? protoId = !string.IsNullOrWhiteSpace(protoRaw) && MongoId.TryParse(protoRaw, out var prid)
                ? prid
                : null;

            var canonicalProps = entry.TryGetProperty("_props", out var propsEl) && propsEl.ValueKind == JsonValueKind.Object
                ? LoaderJsonHelpers.CanonicalizeJsonElement(propsEl)
                : EmptyObjectElement;

            customization[id] = new CustomizationTemplate(
                Id: id,
                Name: name,
                ParentId: parentId,
                Type: type,
                ProtoId: protoId,
                Props: canonicalProps);
        }

        return customization;
    }

    private static SortedDictionary<MongoId, ItemTemplate> ReadItems(string itemsPath)
    {
        using var doc = LoaderJsonHelpers.ParseFile(itemsPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Expected JSON object root in '{itemsPath}'.");
        }

        var items = new SortedDictionary<MongoId, ItemTemplate>();

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var entry = prop.Value;
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var idStr = LoaderJsonHelpers.ReadOptionalString(entry, "_id") ?? prop.Name;
            if (!MongoId.TryParse(idStr, out var id))
            {
                continue;
            }

            var name = LoaderJsonHelpers.ReadOptionalString(entry, "_name") ?? string.Empty;
            var parentRaw = LoaderJsonHelpers.ReadOptionalString(entry, "_parent");
            MongoId? parentId = !string.IsNullOrWhiteSpace(parentRaw) && MongoId.TryParse(parentRaw, out var pid)
                ? pid
                : null;

            var type = LoaderJsonHelpers.ReadOptionalString(entry, "_type") ?? string.Empty;
            var protoRaw = LoaderJsonHelpers.ReadOptionalString(entry, "_proto");
            MongoId? protoId = !string.IsNullOrWhiteSpace(protoRaw) && MongoId.TryParse(protoRaw, out var prid)
                ? prid
                : null;

            int? width = null;
            int? height = null;
            bool? questItem = null;
            string? rarityPvE = null;
            int? maxUses = null;
            bool? canSellOnRagfair = null;
            bool? canRequireOnRagfair = null;
            IReadOnlyList<GridSummary> grids = [];
            var canonicalProps = EmptyObjectElement;

            if (entry.TryGetProperty("_props", out var propsEl) && propsEl.ValueKind == JsonValueKind.Object)
            {
                width = LoaderJsonHelpers.ReadOptionalIntAllowString(propsEl, "Width");
                height = LoaderJsonHelpers.ReadOptionalIntAllowString(propsEl, "Height");
                questItem = LoaderJsonHelpers.ReadOptionalBool(propsEl, "QuestItem");
                rarityPvE = LoaderJsonHelpers.ReadOptionalString(propsEl, "RarityPvE");
                maxUses = LoaderJsonHelpers.ReadOptionalIntAllowString(propsEl, "MaximumNumberOfUsage");
                canSellOnRagfair = LoaderJsonHelpers.ReadOptionalBool(propsEl, "CanSellOnRagfair");
                canRequireOnRagfair = LoaderJsonHelpers.ReadOptionalBool(propsEl, "CanRequireOnRagfair");
                grids = ReadGrids(propsEl);
                canonicalProps = LoaderJsonHelpers.CanonicalizeJsonElement(propsEl);
            }

            items[id] = new ItemTemplate(
                Id: id,
                Name: name,
                ParentId: parentId,
                Type: type,
                ProtoId: protoId,
                Width: width,
                Height: height,
                QuestItem: questItem,
                RarityPvE: rarityPvE,
                MaxUses: maxUses,
                CanSellOnRagfair: canSellOnRagfair,
                CanRequireOnRagfair: canRequireOnRagfair,
                Grids: grids,
                Props: canonicalProps);
        }

        return items;
    }

    private static List<GridSummary> ReadGrids(JsonElement propsEl)
    {
        if (!propsEl.TryGetProperty("Grids", out var gridsEl) || gridsEl.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<GridSummary>();
        foreach (var gridObj in gridsEl.EnumerateArray())
        {
            if (gridObj.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var gridName = LoaderJsonHelpers.ReadOptionalString(gridObj, "_name") ?? string.Empty;
            var cellsH = 0;
            var cellsV = 0;
            int? maxCount = null;
            double? maxWeight = null;

            if (gridObj.TryGetProperty("_props", out var gp) && gp.ValueKind == JsonValueKind.Object)
            {
                cellsH = LoaderJsonHelpers.ReadIntAllowString(gp, "cellsH", 0, caseInsensitive: true);
                cellsV = LoaderJsonHelpers.ReadIntAllowString(gp, "cellsV", 0, caseInsensitive: true);
                maxCount = LoaderJsonHelpers.ReadOptionalIntAllowString(gp, "maxCount", caseInsensitive: true);
                maxWeight = LoaderJsonHelpers.ReadOptionalDoubleAllowString(gp, "maxWeight", caseInsensitive: true);
            }

            list.Add(new GridSummary(gridName, cellsH, cellsV, maxCount, maxWeight));
        }

        return list;
    }

    private static (SortedDictionary<MongoId, HandbookCategory> Categories, SortedDictionary<MongoId, HandbookItem> Items) ReadHandbook(string handbookPath)
    {
        var categories = new SortedDictionary<MongoId, HandbookCategory>();
        var items = new SortedDictionary<MongoId, HandbookItem>();

        if (!File.Exists(handbookPath))
        {
            return (categories, items);
        }

        using var doc = LoaderJsonHelpers.ParseFile(handbookPath);
        var root = doc.RootElement;

        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "Categories", out var catsEl)
            && catsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var catObj in catsEl.EnumerateArray())
            {
                var idStr = LoaderJsonHelpers.ReadOptionalString(catObj, "Id", caseInsensitive: true);
                if (string.IsNullOrWhiteSpace(idStr) || !MongoId.TryParse(idStr, out var id))
                {
                    continue;
                }

                var parentStr = LoaderJsonHelpers.ReadOptionalString(catObj, "ParentId", caseInsensitive: true);
                MongoId? parentId = !string.IsNullOrWhiteSpace(parentStr) && MongoId.TryParse(parentStr, out var pid)
                    ? pid
                    : null;

                categories[id] = new HandbookCategory(id, parentId);
            }
        }

        if (LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "Items", out var itemsEl)
            && itemsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var itemObj in itemsEl.EnumerateArray())
            {
                var idStr = LoaderJsonHelpers.ReadOptionalString(itemObj, "Id", caseInsensitive: true);
                var parentStr = LoaderJsonHelpers.ReadOptionalString(itemObj, "ParentId", caseInsensitive: true);
                if (string.IsNullOrWhiteSpace(idStr)
                    || string.IsNullOrWhiteSpace(parentStr)
                    || !MongoId.TryParse(idStr, out var id)
                    || !MongoId.TryParse(parentStr, out var parentId))
                {
                    continue;
                }

                var price = LoaderJsonHelpers.ReadDoubleAllowString(itemObj, "Price", 0.0, caseInsensitive: true);
                items[id] = new HandbookItem(id, parentId, price);
            }
        }

        return (categories, items);
    }

    private static SortedDictionary<MongoId, double> ReadPrices(string pricesPath)
    {
        var prices = new SortedDictionary<MongoId, double>();
        if (!File.Exists(pricesPath))
        {
            return prices;
        }

        using var doc = LoaderJsonHelpers.ParseFile(pricesPath);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return prices;
        }

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (MongoId.TryParse(prop.Name, out var id) && prop.Value.ValueKind != JsonValueKind.Null)
            {
                prices[id] = LoaderJsonHelpers.ParseDoubleElement(prop.Value, prop.Name);
            }
        }

        return prices;
    }

    private static JsonElement CreateEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}
