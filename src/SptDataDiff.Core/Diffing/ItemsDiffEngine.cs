using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

internal readonly record struct PropertyChangeSignatureKey(
    string Path,
    JsonChangeKind Kind,
    string BeforeSignature,
    string AfterSignature);

public static class ItemsDiffEngine
{
    public const int BulkRollupMinItems = 100;

    public static ItemsDiffSection Diff(
        SptSnapshot before,
        SptSnapshot after,
        TemplateSubtreeFilter filter,
        DiffNameResolver names)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(names);

        var allIds = new SortedSet<MongoId>(before.Items.Keys);
        foreach (var id in after.Items.Keys)
        {
            allIds.Add(id);
        }

        var added = new List<ItemSummaryEntry>();
        var removed = new List<ItemSummaryEntry>();
        var modified = new List<ItemModification>();
        var reparentingBuckets = new Dictionary<(MongoId? BeforeParentId, MongoId? AfterParentId), List<MongoId>>();

        foreach (var id in allIds)
        {
            if (!filter.Contains(id))
            {
                continue;
            }

            var inBefore = before.Items.TryGetValue(id, out var bItem);
            var inAfter = after.Items.TryGetValue(id, out var aItem);

            if (!inBefore && inAfter)
            {
                added.Add(ToSummary(aItem!, names));
            }
            else if (inBefore && !inAfter)
            {
                removed.Add(ToSummary(bItem!, names));
            }
            else if (inBefore && inAfter)
            {
                var (spineChanges, mirroredChangedProps) = DiffSpine(bItem!, aItem!, names);
                var propsChanges = JsonElementDiffer.DiffItemProps(bItem!.Props, aItem!.Props, mirroredChangedProps);

                if (bItem.ParentId != aItem.ParentId)
                {
                    var key = (bItem.ParentId, aItem.ParentId);
                    if (!reparentingBuckets.TryGetValue(key, out var groupIds))
                    {
                        groupIds = [];
                        reparentingBuckets[key] = groupIds;
                    }

                    groupIds.Add(id);
                }

                if (spineChanges.Count > 0 || propsChanges.Count > 0)
                {
                    modified.Add(new ItemModification(
                        Id: id,
                        Name: aItem.Name,
                        DisplayName: names.GetItemName(id),
                        ShortName: names.GetItemShortName(id),
                        Type: aItem.Type,
                        SpineChanges: spineChanges,
                        PropsChanges: propsChanges));
                }
            }
        }

        var reparentings = BuildReparentingGroups(reparentingBuckets, names);
        var bulkPropertyRollups = BuildBulkPropertyRollups(modified);

        return new ItemsDiffSection(added, removed, modified, reparentings, bulkPropertyRollups);
    }

    internal static PropertyChangeSignatureKey CreateSignatureKey(JsonValueChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return CreateSignatureKeyCore(
            change.Path,
            change.Kind,
            change.BeforeValue,
            change.AfterValue,
            change.SetAdded,
            change.SetRemoved,
            change.MultisetDeltas);
    }

    internal static PropertyChangeSignatureKey CreateSignatureKey(BulkPropertyRollup rollup)
    {
        ArgumentNullException.ThrowIfNull(rollup);
        return CreateSignatureKeyCore(
            rollup.Path,
            rollup.Kind,
            rollup.BeforeValue,
            rollup.AfterValue,
            rollup.SetAdded,
            rollup.SetRemoved,
            rollup.MultisetDeltas);
    }

    internal static bool TryCreateMirroredSpineSignatureKey(
        ScalarFieldChange spineChange,
        out PropertyChangeSignatureKey key)
    {
        if (TryCreateMirroredSpineChange(spineChange, out var jsonChange))
        {
            key = CreateSignatureKey(jsonChange);
            return true;
        }

        key = default;
        return false;
    }

    private static bool TryCreateMirroredSpineChange(ScalarFieldChange spineChange, out JsonValueChange change)
    {
        ArgumentNullException.ThrowIfNull(spineChange);

        string? propsPath;
        bool isStringValue;
        switch (spineChange.Field)
        {
            case "Width":
                propsPath = "Width";
                isStringValue = false;
                break;
            case "Height":
                propsPath = "Height";
                isStringValue = false;
                break;
            case "QuestItem":
                propsPath = "QuestItem";
                isStringValue = false;
                break;
            case "RarityPvE":
                propsPath = "RarityPvE";
                isStringValue = true;
                break;
            case "MaxUses":
                propsPath = "MaximumNumberOfUsage";
                isStringValue = false;
                break;
            case "CanSellOnRagfair":
                propsPath = "CanSellOnRagfair";
                isStringValue = false;
                break;
            case "CanRequireOnRagfair":
                propsPath = "CanRequireOnRagfair";
                isStringValue = false;
                break;
            default:
                change = null!;
                return false;
        }

        var beforeEl = ParseSpineScalarToJsonElement(spineChange.Before, isStringValue);
        var afterEl = ParseSpineScalarToJsonElement(spineChange.After, isStringValue);
        if (beforeEl is null && afterEl is null)
        {
            change = null!;
            return false;
        }

        var kind = beforeEl is null
            ? JsonChangeKind.Added
            : afterEl is null
                ? JsonChangeKind.Removed
                : JsonChangeKind.Modified;

        change = new JsonValueChange(
            Path: propsPath,
            Kind: kind,
            BeforeValue: beforeEl,
            AfterValue: afterEl,
            SetAdded: null,
            SetRemoved: null,
            MultisetDeltas: null);
        return true;
    }

    private static JsonElement? ParseSpineScalarToJsonElement(string? rawValue, bool isStringValue)
    {
        if (rawValue is null)
        {
            return null;
        }

        if (isStringValue)
        {
            return JsonSerializer.SerializeToElement(rawValue);
        }

        using var doc = JsonDocument.Parse(rawValue);
        return doc.RootElement.Clone();
    }

    private static List<ItemReparentingGroup> BuildReparentingGroups(
        Dictionary<(MongoId? BeforeParentId, MongoId? AfterParentId), List<MongoId>> buckets,
        DiffNameResolver names)
    {
        if (buckets.Count == 0)
        {
            return [];
        }

        return buckets
            .Select(kvp => new ItemReparentingGroup(
                BeforeParentId: kvp.Key.BeforeParentId,
                BeforeParentDisplayName: kvp.Key.BeforeParentId is { } bp ? names.GetItemName(bp) : null,
                AfterParentId: kvp.Key.AfterParentId,
                AfterParentDisplayName: kvp.Key.AfterParentId is { } ap ? names.GetItemName(ap) : null,
                ItemCount: kvp.Value.Count,
                ItemIds: kvp.Value))
            .OrderByDescending(static g => g.ItemCount)
            .ThenBy(static g => g.BeforeParentId?.Value ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(static g => g.AfterParentId?.Value ?? string.Empty, StringComparer.Ordinal)
            .ToList();
    }

    private static List<BulkPropertyRollup> BuildBulkPropertyRollups(List<ItemModification> modified)
    {
        if (modified.Count < BulkRollupMinItems)
        {
            return [];
        }

        var groups = new Dictionary<PropertyChangeSignatureKey, (JsonValueChange Sample, HashSet<MongoId> ItemIds)>();

        foreach (var item in modified)
        {
            foreach (var spineChange in item.SpineChanges)
            {
                if (!TryCreateMirroredSpineChange(spineChange, out var mirroredChange))
                {
                    continue;
                }

                var sig = CreateSignatureKey(mirroredChange);
                if (!groups.TryGetValue(sig, out var bucket))
                {
                    bucket = (mirroredChange, []);
                    groups[sig] = bucket;
                }

                bucket.ItemIds.Add(item.Id);
            }

            foreach (var change in item.PropsChanges)
            {
                var sig = CreateSignatureKey(change);
                if (!groups.TryGetValue(sig, out var bucket))
                {
                    bucket = (change, []);
                    groups[sig] = bucket;
                }

                bucket.ItemIds.Add(item.Id);
            }
        }

        var rollups = new List<(PropertyChangeSignatureKey Key, BulkPropertyRollup Rollup)>();
        foreach (var (sig, (sample, itemIds)) in groups)
        {
            if (itemIds.Count < BulkRollupMinItems)
            {
                continue;
            }

            rollups.Add((
                sig,
                new BulkPropertyRollup(
                    Path: sample.Path,
                    Kind: sample.Kind,
                    ItemCount: itemIds.Count,
                    BeforeValue: sample.BeforeValue is { } bv ? CanonicalizeNumericAwareElement(bv) : null,
                    AfterValue: sample.AfterValue is { } av ? CanonicalizeNumericAwareElement(av) : null,
                    SetAdded: sample.SetAdded is { } sa ? sa.Order().ToArray() : null,
                    SetRemoved: sample.SetRemoved is { } sr ? sr.Order().ToArray() : null,
                    MultisetDeltas: sample.MultisetDeltas is { } md
                        ? md.OrderBy(static d => d.Element, StringComparer.Ordinal).ToArray()
                        : null)));
        }

        if (rollups.Count == 0)
        {
            return [];
        }

        return rollups
            .OrderByDescending(static x => x.Rollup.ItemCount)
            .ThenBy(static x => x.Key.Path, StringComparer.Ordinal)
            .ThenBy(static x => x.Key.Kind)
            .ThenBy(static x => x.Key.BeforeSignature, StringComparer.Ordinal)
            .ThenBy(static x => x.Key.AfterSignature, StringComparer.Ordinal)
            .Select(static x => x.Rollup)
            .ToList();
    }

    private static PropertyChangeSignatureKey CreateSignatureKeyCore(
        string path,
        JsonChangeKind kind,
        JsonElement? beforeValue,
        JsonElement? afterValue,
        IReadOnlyList<MongoId>? setAdded,
        IReadOnlyList<MongoId>? setRemoved,
        IReadOnlyList<MultisetCountDelta>? multisetDeltas)
    {
        return kind switch
        {
            JsonChangeKind.Added => new PropertyChangeSignatureKey(
                path,
                kind,
                string.Empty,
                FormatCanonicalOptionalElement(afterValue)),
            JsonChangeKind.Removed => new PropertyChangeSignatureKey(
                path,
                kind,
                FormatCanonicalOptionalElement(beforeValue),
                string.Empty),
            JsonChangeKind.Modified => new PropertyChangeSignatureKey(
                path,
                kind,
                FormatCanonicalOptionalElement(beforeValue),
                FormatCanonicalOptionalElement(afterValue)),
            JsonChangeKind.SetChanged => new PropertyChangeSignatureKey(
                path,
                kind,
                FormatSortedMongoIds(setRemoved),
                FormatSortedMongoIds(setAdded)),
            JsonChangeKind.MultisetChanged => new PropertyChangeSignatureKey(
                path,
                kind,
                string.Empty,
                FormatCanonicalMultisetDeltas(multisetDeltas)),
            _ => new PropertyChangeSignatureKey(
                path,
                kind,
                FormatCanonicalOptionalElement(beforeValue),
                FormatCanonicalOptionalElement(afterValue)),
        };
    }

    private static string FormatCanonicalOptionalElement(JsonElement? element) =>
        element is { } el ? CanonicalNumericAwareJsonText(el) : "<none>";

    private static string FormatSortedMongoIds(IReadOnlyList<MongoId>? ids) =>
        ids is null || ids.Count == 0
            ? string.Empty
            : string.Join(',', ids.Order().Select(static id => id.Value));

    private static string FormatCanonicalMultisetDeltas(IReadOnlyList<MultisetCountDelta>? deltas) =>
        deltas is null || deltas.Count == 0
            ? string.Empty
            : string.Join(
                ';',
                deltas
                    .OrderBy(static d => d.Element, StringComparer.Ordinal)
                    .Select(static d => string.Create(
                        CultureInfo.InvariantCulture,
                        $"{d.Element}:{d.BeforeCount}->{d.AfterCount}")));

    private static JsonElement CanonicalizeNumericAwareElement(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalNumericAwareElement(writer, element);
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static string CanonicalNumericAwareJsonText(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonicalNumericAwareElement(writer, element);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteCanonicalNumericAwareElement(Utf8JsonWriter writer, JsonElement element)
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
                    WriteCanonicalNumericAwareElement(writer, val);
                }

                writer.WriteEndObject();
                break;
            }

            case JsonValueKind.Array:
            {
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalNumericAwareElement(writer, item);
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

                    var formatted = dec.ToString("0.#############################", CultureInfo.InvariantCulture);
                    writer.WriteRawValue(formatted, skipInputValidation: true);
                }
                else if (element.TryGetDouble(out var dbl) && double.IsFinite(dbl))
                {
                    if (dbl == 0.0)
                    {
                        dbl = 0.0;
                    }

                    writer.WriteRawValue(dbl.ToString("R", CultureInfo.InvariantCulture), skipInputValidation: true);
                }
                else
                {
                    element.WriteTo(writer);
                }

                break;
            }

            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static ItemSummaryEntry ToSummary(ItemTemplate item, DiffNameResolver names) =>
        new(
            Id: item.Id,
            Name: item.Name,
            DisplayName: names.GetItemName(item.Id),
            ShortName: names.GetItemShortName(item.Id),
            Type: item.Type,
            ParentId: item.ParentId,
            ParentDisplayName: item.ParentId is { } pid ? names.GetItemName(pid) : null);

    private static (List<ScalarFieldChange> SpineChanges, HashSet<string> MirroredPropsToSkip) DiffSpine(
        ItemTemplate before,
        ItemTemplate after,
        DiffNameResolver names)
    {
        var changes = new List<ScalarFieldChange>();
        var skipProps = new HashSet<string>(StringComparer.Ordinal);

        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            changes.Add(new ScalarFieldChange("Name", before.Name, after.Name));
        }

        if (before.ParentId != after.ParentId)
        {
            changes.Add(new ScalarFieldChange(
                "ParentId",
                FormatMongoRef(before.ParentId, names),
                FormatMongoRef(after.ParentId, names)));
        }

        if (!string.Equals(before.Type, after.Type, StringComparison.Ordinal))
        {
            changes.Add(new ScalarFieldChange("Type", before.Type, after.Type));
        }

        if (before.ProtoId != after.ProtoId)
        {
            changes.Add(new ScalarFieldChange(
                "ProtoId",
                FormatMongoRef(before.ProtoId, names),
                FormatMongoRef(after.ProtoId, names)));
        }

        if (before.Width != after.Width)
        {
            changes.Add(new ScalarFieldChange("Width", FormatNullableInt(before.Width), FormatNullableInt(after.Width)));
            skipProps.Add("Width");
        }

        if (before.Height != after.Height)
        {
            changes.Add(new ScalarFieldChange("Height", FormatNullableInt(before.Height), FormatNullableInt(after.Height)));
            skipProps.Add("Height");
        }

        if (before.QuestItem != after.QuestItem)
        {
            changes.Add(new ScalarFieldChange("QuestItem", FormatNullableBool(before.QuestItem), FormatNullableBool(after.QuestItem)));
            skipProps.Add("QuestItem");
        }

        if (!string.Equals(before.RarityPvE, after.RarityPvE, StringComparison.Ordinal))
        {
            changes.Add(new ScalarFieldChange("RarityPvE", before.RarityPvE, after.RarityPvE));
            skipProps.Add("RarityPvE");
        }

        if (before.MaxUses != after.MaxUses)
        {
            changes.Add(new ScalarFieldChange("MaxUses", FormatNullableInt(before.MaxUses), FormatNullableInt(after.MaxUses)));
            skipProps.Add("MaximumNumberOfUsage");
        }

        if (before.CanSellOnRagfair != after.CanSellOnRagfair)
        {
            changes.Add(new ScalarFieldChange(
                "CanSellOnRagfair",
                FormatNullableBool(before.CanSellOnRagfair),
                FormatNullableBool(after.CanSellOnRagfair)));
            skipProps.Add("CanSellOnRagfair");
        }

        if (before.CanRequireOnRagfair != after.CanRequireOnRagfair)
        {
            changes.Add(new ScalarFieldChange(
                "CanRequireOnRagfair",
                FormatNullableBool(before.CanRequireOnRagfair),
                FormatNullableBool(after.CanRequireOnRagfair)));
            skipProps.Add("CanRequireOnRagfair");
        }

        if (!GridsEqual(before.Grids, after.Grids))
        {
            changes.Add(new ScalarFieldChange("Grids", FormatGrids(before.Grids), FormatGrids(after.Grids)));
        }

        return (changes, skipProps);
    }

    private static bool GridsEqual(IReadOnlyList<GridSummary> left, IReadOnlyList<GridSummary> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var useNamedOrder = HasUniqueNonEmptyGridNames(left) && HasUniqueNonEmptyGridNames(right);
        var normalizedLeft = useNamedOrder ? SortGridsByName(left) : left;
        var normalizedRight = useNamedOrder ? SortGridsByName(right) : right;

        for (var i = 0; i < normalizedLeft.Count; i++)
        {
            var a = normalizedLeft[i];
            var b = normalizedRight[i];
            if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || a.CellsH != b.CellsH
                || a.CellsV != b.CellsV
                || a.MaxCount != b.MaxCount
                || !NumericDiffMath.NullableFloatsEqual(a.MaxWeight, b.MaxWeight))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasUniqueNonEmptyGridNames(IReadOnlyList<GridSummary> grids)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in grids)
        {
            if (string.IsNullOrEmpty(g.Name) || !seen.Add(g.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static GridSummary[] SortGridsByName(IReadOnlyList<GridSummary> grids) =>
        grids.OrderBy(static g => g.Name, StringComparer.Ordinal).ToArray();

    private static string FormatGrids(IReadOnlyList<GridSummary> grids)
    {
        if (grids.Count == 0)
        {
            return "[]";
        }

        var ordered = HasUniqueNonEmptyGridNames(grids) ? SortGridsByName(grids) : grids;
        var sb = new StringBuilder();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            var g = ordered[i];
            sb.Append(CultureInfo.InvariantCulture, $"{g.Name}:{g.CellsH}x{g.CellsV}");
            if (g.MaxCount is { } mc && mc > 0)
            {
                sb.Append(CultureInfo.InvariantCulture, $"(maxCount={mc})");
            }

            if (g.MaxWeight is { } mw && mw > 0.0)
            {
                sb.Append(CultureInfo.InvariantCulture, $"(maxWeight={mw:G})");
            }
        }

        return sb.ToString();
    }

    private static string? FormatMongoRef(MongoId? id, DiffNameResolver names) =>
        id is { } v ? $"{names.GetItemName(v)} ({v.Value})" : null;

    private static string? FormatNullableInt(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture);

    private static string? FormatNullableBool(bool? value) =>
        value is null ? null : (value.Value ? "true" : "false");
}
