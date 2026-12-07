using System.Buffers;
using System.Text.Json;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class ConfigsDiffEngine
{
    private const int MaxItemTreeDepth = 32;
    private static readonly JsonElement EmptyObject = ParseStatic("{}");

    public static ConfigsDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);

        var fileNames = new SortedSet<string>(before.Configs.Keys, StringComparer.Ordinal);
        foreach (var f in after.Configs.Keys)
        {
            fileNames.Add(f);
        }

        var addedFiles = new List<string>();
        var removedFiles = new List<string>();
        var modifiedFiles = new List<ConfigFileDiff>();

        foreach (var fileName in fileNames)
        {
            var inB = before.Configs.TryGetValue(fileName, out var rawB);
            var inA = after.Configs.TryGetValue(fileName, out var rawA);

            if (!inB && inA)
            {
                var canonA = CanonicalizeConfig(fileName, rawA);
                if (!filter.IsActive || TrySliceConfigElement(canonA, path: string.Empty, parentProp: string.Empty, filter, out _))
                {
                    addedFiles.Add(fileName);
                }

                continue;
            }

            if (inB && !inA)
            {
                var canonB = CanonicalizeConfig(fileName, rawB);
                if (!filter.IsActive || TrySliceConfigElement(canonB, path: string.Empty, parentProp: string.Empty, filter, out _))
                {
                    removedFiles.Add(fileName);
                }

                continue;
            }

            var canonicalBefore = CanonicalizeConfig(fileName, rawB);
            var canonicalAfter = CanonicalizeConfig(fileName, rawA);

            JsonElement effectiveBefore;
            JsonElement effectiveAfter;
            if (filter.IsActive)
            {
                var hasB = TrySliceConfigElement(canonicalBefore, path: string.Empty, parentProp: string.Empty, filter, out var slicedB);
                var hasA = TrySliceConfigElement(canonicalAfter, path: string.Empty, parentProp: string.Empty, filter, out var slicedA);
                if (!hasB && !hasA)
                {
                    continue;
                }

                effectiveBefore = hasB ? slicedB : EmptyObject;
                effectiveAfter = hasA ? slicedA : EmptyObject;
            }
            else
            {
                effectiveBefore = canonicalBefore;
                effectiveAfter = canonicalAfter;
            }

            var changes = JsonElementDiffer.DiffConfigElements(effectiveBefore, effectiveAfter);
            if (changes.Count > 0)
            {
                modifiedFiles.Add(new ConfigFileDiff(fileName, changes));
            }
        }

        return new ConfigsDiffSection(addedFiles, removedFiles, modifiedFiles);
    }

    internal static JsonElement CanonicalizeConfig(string fileName, JsonElement root)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalConfigElement(writer, fileName, path: string.Empty, parentProp: string.Empty, root);
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static void WriteCanonicalConfigElement(
        Utf8JsonWriter writer,
        string fileName,
        string path,
        string parentProp,
        JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                // Special: item.json customItemGlobalPresets[*] object
                if (string.Equals(fileName, "item.json", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(parentProp, "customItemGlobalPresets[]", StringComparison.Ordinal))
                {
                    WriteCanonicalPresetObject(writer, element);
                    return;
                }

                writer.WriteStartObject();
                var props = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    props[prop.Name] = prop.Value;
                }

                foreach (var (name, val) in props)
                {
                    writer.WritePropertyName(name);
                    var childPath = path.Length == 0 ? name : $"{path}.{name}";
                    WriteCanonicalConfigElement(writer, fileName, childPath, name, val);
                }

                writer.WriteEndObject();
                break;
            }

            case JsonValueKind.Array:
            {
                // 1. hideout.json: cultistCircle.directRewards[*].{requiredItems,reward} -> sorted multiset
                if ((string.Equals(parentProp, "requiredItems", StringComparison.Ordinal)
                        || string.Equals(parentProp, "reward", StringComparison.Ordinal))
                    && path.Contains("cultistCircle.directRewards", StringComparison.Ordinal)
                    && TryCollectSortedMongoIdMultiset(element, out var multiset))
                {
                    writer.WriteStartArray();
                    foreach (var id in multiset)
                    {
                        writer.WriteStringValue(id.Value);
                    }

                    writer.WriteEndArray();
                    return;
                }

                // 2. item.json: customItemGlobalPresets array -> canonicalize elements
                if (string.Equals(fileName, "item.json", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(parentProp, "customItemGlobalPresets", StringComparison.Ordinal))
                {
                    writer.WriteStartArray();
                    foreach (var item in element.EnumerateArray())
                    {
                        WriteCanonicalConfigElement(writer, fileName, $"{path}[]", "customItemGlobalPresets[]", item);
                    }

                    writer.WriteEndArray();
                    return;
                }

                // 3. gifts.json: gifts.<id>.items -> canonicalize EFT flat item-tree array
                if (string.Equals(fileName, "gifts.json", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(parentProp, "items", StringComparison.Ordinal)
                    && path.StartsWith("gifts.", StringComparison.Ordinal))
                {
                    WriteCanonicalFlatItemTrees(writer, element, presetRootId: null);
                    return;
                }

                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalConfigElement(writer, fileName, $"{path}[]", string.Empty, item);
                }

                writer.WriteEndArray();
                break;
            }

            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static void WriteCanonicalPresetObject(Utf8JsonWriter writer, JsonElement presetObj)
    {
        var presetParentId = NormalizeInstanceId(LoaderJsonHelpers.ReadOptionalString(presetObj, "_parent"));
        HashSet<string>? itemIdsInPreset = null;
        if (presetObj.TryGetProperty("_items", out var itemsArr) && itemsArr.ValueKind == JsonValueKind.Array)
        {
            itemIdsInPreset = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in itemsArr.EnumerateArray())
            {
                var id = NormalizeInstanceId(LoaderJsonHelpers.ReadOptionalString(item, "_id"));
                if (id is not null)
                {
                    itemIdsInPreset.Add(id);
                }
            }
        }

        // Strip ephemeral _parent when it references an instance _id inside _items
        var stripEphemeralParent = presetParentId is not null
            && itemIdsInPreset is not null
            && itemIdsInPreset.Contains(presetParentId);

        var props = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var prop in presetObj.EnumerateObject())
        {
            if (stripEphemeralParent && string.Equals(prop.Name, "_parent", StringComparison.Ordinal))
            {
                continue;
            }

            props[prop.Name] = prop.Value;
        }

        writer.WriteStartObject();
        foreach (var (name, val) in props)
        {
            writer.WritePropertyName(name);
            if (string.Equals(name, "_items", StringComparison.Ordinal) && val.ValueKind == JsonValueKind.Array)
            {
                WriteCanonicalFlatItemTrees(writer, val, presetParentId);
            }
            else
            {
                LoaderJsonHelpers.WriteCanonicalElement(writer, val);
            }
        }

        writer.WriteEndObject();
    }

    internal static string? NormalizeInstanceId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        return MongoId.TryParse(trimmed, out var mongoId) ? mongoId.Value : trimmed;
    }

    internal static JsonElement CanonicalizeFlatItemTrees(JsonElement itemsArr, string? presetRootId)
    {
        if (itemsArr.ValueKind != JsonValueKind.Array)
        {
            return GlobalsSection.EmptyJsonArray;
        }

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalFlatItemTrees(writer, itemsArr, presetRootId);
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return HideoutReader.CanonicalizeElement(doc.RootElement, stripIdProperty: false);
    }

    private static void WriteCanonicalFlatItemTrees(
        Utf8JsonWriter writer,
        JsonElement itemsArr,
        string? presetRootId)
    {
        var normalizedPresetRootId = NormalizeInstanceId(presetRootId);
        var rawList = new List<(string Id, string Tpl, string? ParentId, string? SlotId, JsonElement Original)>();
        var idsPresent = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in itemsArr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = NormalizeInstanceId(LoaderJsonHelpers.ReadOptionalString(item, "_id")) ?? string.Empty;
            var tpl = LoaderJsonHelpers.ReadOptionalString(item, "_tpl") ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(tpl) && MongoId.TryParse(tpl.AsSpan().Trim(), out var normTpl))
            {
                tpl = normTpl.Value;
            }

            var parentId = NormalizeInstanceId(LoaderJsonHelpers.ReadOptionalString(item, "parentId"));
            var slotId = LoaderJsonHelpers.ReadOptionalString(item, "slotId");
            rawList.Add((id, tpl, parentId, slotId, item));
            if (!string.IsNullOrEmpty(id))
            {
                idsPresent.Add(id);
            }
        }

        var roots = new List<(string Id, string Tpl, string? ParentId, string? SlotId, JsonElement Original)>();
        var childrenByParent = new Dictionary<string, List<(string Id, string Tpl, string? ParentId, string? SlotId, JsonElement Original)>>(StringComparer.Ordinal);

        foreach (var entry in rawList)
        {
            if (string.IsNullOrEmpty(entry.ParentId) || !idsPresent.Contains(entry.ParentId))
            {
                roots.Add(entry);
            }
            else
            {
                if (!childrenByParent.TryGetValue(entry.ParentId, out var list))
                {
                    list = [];
                    childrenByParent[entry.ParentId] = list;
                }

                list.Add(entry);
            }
        }

        var serializedRoots = roots
            .Select(r => BuildCanonicalTreeNodeElement(
                r,
                childrenByParent,
                markPresetRoot: roots.Count > 1 && normalizedPresetRootId is not null && string.Equals(r.Id, normalizedPresetRootId, StringComparison.Ordinal),
                depth: 0))
            .OrderBy(static r => r.SortKey, StringComparer.Ordinal)
            .ToArray();

        writer.WriteStartArray();
        foreach (var node in serializedRoots)
        {
            node.Element.WriteTo(writer);
        }

        writer.WriteEndArray();
    }

    private static (JsonElement Element, string SortKey) BuildCanonicalTreeNodeElement(
        (string Id, string Tpl, string? ParentId, string? SlotId, JsonElement Original) node,
        Dictionary<string, List<(string Id, string Tpl, string? ParentId, string? SlotId, JsonElement Original)>> childrenByParent,
        bool markPresetRoot,
        int depth)
    {
        var childElements = new List<(JsonElement Element, string SortKey)>();
        if (depth < MaxItemTreeDepth
            && !string.IsNullOrEmpty(node.Id)
            && childrenByParent.TryGetValue(node.Id, out var children))
        {
            foreach (var child in children)
            {
                if (!string.Equals(child.Id, node.Id, StringComparison.Ordinal))
                {
                    childElements.Add(BuildCanonicalTreeNodeElement(child, childrenByParent, markPresetRoot: false, depth + 1));
                }
            }

            childElements.Sort(static (a, b) => string.CompareOrdinal(a.SortKey, b.SortKey));
        }

        var extraProps = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var prop in node.Original.EnumerateObject())
        {
            if (prop.Name is "_id" or "_tpl" or "parentId" or "slotId")
            {
                continue;
            }

            extraProps[prop.Name] = prop.Value;
        }

        var buf = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buf))
        {
            writer.WriteStartObject();
            writer.WriteString("_tpl", node.Tpl);
            if (!string.IsNullOrEmpty(node.SlotId))
            {
                writer.WriteString("slotId", node.SlotId);
            }

            if (markPresetRoot)
            {
                writer.WriteBoolean("isPresetRoot", true);
            }

            foreach (var (name, val) in extraProps)
            {
                writer.WritePropertyName(name);
                LoaderJsonHelpers.WriteCanonicalElement(writer, val);
            }

            if (childElements.Count > 0)
            {
                writer.WritePropertyName("children");
                writer.WriteStartArray();
                foreach (var ch in childElements)
                {
                    ch.Element.WriteTo(writer);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buf.WrittenMemory);
        var cloned = doc.RootElement.Clone();
        var sortKey = $"{node.SlotId ?? string.Empty}|{node.Tpl}|{JsonElementDiffer.SemanticSignature(cloned)}";
        return (cloned, sortKey);
    }

    private static bool TryCollectSortedMongoIdMultiset(JsonElement arr, out List<MongoId> sorted)
    {
        sorted = new List<MongoId>(arr.GetArrayLength());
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

        sorted.Sort();
        return true;
    }

    internal static bool TrySliceConfigElement(
        JsonElement element,
        string path,
        string parentProp,
        TemplateSubtreeFilter filter,
        out JsonElement sliced)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
            {
                var raw = element.GetString();
                if (!string.IsNullOrWhiteSpace(raw) && MongoId.TryParse(raw.AsSpan().Trim(), out var id) && filter.Contains(id))
                {
                    sliced = element.Clone();
                    return true;
                }

                sliced = default;
                return false;
            }

            case JsonValueKind.Array:
            {
                // Atomic object arrays: cultistCircle.directRewards, customItemGlobalPresets, gifts.*.items
                if (string.Equals(path, "cultistCircle.directRewards", StringComparison.Ordinal)
                    || path.EndsWith(".cultistCircle.directRewards", StringComparison.Ordinal)
                    || string.Equals(parentProp, "customItemGlobalPresets", StringComparison.Ordinal)
                    || (string.Equals(parentProp, "items", StringComparison.Ordinal) && path.StartsWith("gifts.", StringComparison.Ordinal)))
                {
                    var keptObjects = new List<JsonElement>();
                    foreach (var item in element.EnumerateArray())
                    {
                        if (ContainsAnyAllowedId(item, filter))
                        {
                            keptObjects.Add(item);
                        }
                    }

                    if (keptObjects.Count == 0)
                    {
                        sliced = default;
                        return false;
                    }

                    sliced = WriteArray(keptObjects);
                    return true;
                }

                var kept = new List<JsonElement>();
                foreach (var item in element.EnumerateArray())
                {
                    if (TrySliceConfigElement(item, $"{path}[]", string.Empty, filter, out var slicedItem))
                    {
                        kept.Add(slicedItem);
                    }
                }

                if (kept.Count == 0)
                {
                    sliced = default;
                    return false;
                }

                sliced = WriteArray(kept);
                return true;
            }

            case JsonValueKind.Object:
            {
                // Check if this object directly identifies an entity in AllowedIds via a direct scalar property (e.g. _tpl, tpl, itemTpl, parentId)
                var isDirectEntityRecord = HasDirectAllowedScalarProperty(element, filter);
                if (isDirectEntityRecord)
                {
                    sliced = element.Clone();
                    return true;
                }

                var keptProps = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    var childPath = path.Length == 0 ? prop.Name : $"{path}.{prop.Name}";
                    if (prop.Name.Length == MongoId.HexLength
                        && MongoId.TryParse(prop.Name, out var keyId)
                        && filter.Contains(keyId))
                    {
                        keptProps[prop.Name] = prop.Value;
                        continue;
                    }

                    if (TrySliceConfigElement(prop.Value, childPath, prop.Name, filter, out var slicedChild))
                    {
                        keptProps[prop.Name] = slicedChild;
                    }
                }

                if (keptProps.Count == 0)
                {
                    sliced = default;
                    return false;
                }

                // Preserve identity key properties (_id, id, name, traderId) on matched keyed objects (e.g. repeatableQuests / traderWhitelist / updateTime)
                foreach (var idPropName in IdentityKeyProperties)
                {
                    if (!keptProps.ContainsKey(idPropName)
                        && element.TryGetProperty(idPropName, out var idVal)
                        && idVal.ValueKind == JsonValueKind.String)
                    {
                        keptProps[idPropName] = idVal;
                    }
                }

                sliced = WriteObject(keptProps);
                return true;
            }

            default:
                sliced = default;
                return false;
        }
    }

    private static readonly string[] IdentityKeyProperties = ["_id", "id", "name", "traderId", "TemplateId"];

    private static readonly HashSet<string> EntityIdentityValueProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "_tpl",
        "tpl",
        "itemTpl",
        "templateId",
        "_id",
        "id",
        "parentId",
        "_parent",
        "_encyclopedia",
        "target",
    };

    private static bool HasDirectAllowedScalarProperty(JsonElement obj, TemplateSubtreeFilter filter)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (EntityIdentityValueProperties.Contains(prop.Name) && prop.Value.ValueKind == JsonValueKind.String)
            {
                var raw = prop.Value.GetString();
                if (!string.IsNullOrWhiteSpace(raw)
                    && MongoId.TryParse(raw.AsSpan().Trim(), out var id)
                    && filter.Contains(id))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool ContainsAnyAllowedId(JsonElement element, TemplateSubtreeFilter filter)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
            {
                var raw = element.GetString();
                return !string.IsNullOrWhiteSpace(raw)
                    && MongoId.TryParse(raw.AsSpan().Trim(), out var id)
                    && filter.Contains(id);
            }

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    if (ContainsAnyAllowedId(child, filter))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name.Length == MongoId.HexLength
                        && MongoId.TryParse(prop.Name, out var keyId)
                        && filter.Contains(keyId))
                    {
                        return true;
                    }

                    if (ContainsAnyAllowedId(prop.Value, filter))
                    {
                        return true;
                    }
                }

                return false;

            default:
                return false;
        }
    }

    private static JsonElement WriteArray(List<JsonElement> elements)
    {
        var buf = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buf))
        {
            writer.WriteStartArray();
            foreach (var el in elements)
            {
                el.WriteTo(writer);
            }

            writer.WriteEndArray();
        }

        using var doc = JsonDocument.Parse(buf.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static JsonElement WriteObject(SortedDictionary<string, JsonElement> properties)
    {
        var buf = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buf))
        {
            writer.WriteStartObject();
            foreach (var (name, val) in properties)
            {
                writer.WritePropertyName(name);
                val.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buf.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static JsonElement ParseStatic(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
