using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Diffing;

public static class JsonElementDiffer
{
    private static readonly FrozenSet<string> ItemPropsSetArrayNames = new[]
    {
        "Filter",
        "ExcludedFilter",
        "ConflictingItems",
        "KeyIds",
        "TargetItemFilter",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ItemPropsNamedObjectArrayNames = new[]
    {
        "Grids",
        "Slots",
        "Chambers",
        "Cartridges",
        "StackSlots",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool NumbersEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != JsonValueKind.Number || right.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        if (left.TryGetDecimal(out var decLeft) && right.TryGetDecimal(out var decRight))
        {
            return decLeft == decRight;
        }

        if (left.TryGetDouble(out var dblLeft) && right.TryGetDouble(out var dblRight))
        {
            return NumericDiffMath.FloatsEqual(dblLeft, dblRight);
        }

        return string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal);
    }

    public static bool DeepEqualsNumericAware(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        switch (left.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Undefined:
                return true;

            case JsonValueKind.Number:
                return NumbersEqual(left, right);

            case JsonValueKind.String:
                return string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal);

            case JsonValueKind.Array:
            {
                var len = left.GetArrayLength();
                if (len != right.GetArrayLength())
                {
                    return false;
                }

                using var enumL = left.EnumerateArray();
                using var enumR = right.EnumerateArray();
                while (enumL.MoveNext() && enumR.MoveNext())
                {
                    if (!DeepEqualsNumericAware(enumL.Current, enumR.Current))
                    {
                        return false;
                    }
                }

                return true;
            }

            case JsonValueKind.Object:
            {
                var propsL = ReadObjectMap(left);
                var propsR = ReadObjectMap(right);
                if (propsL.Count != propsR.Count)
                {
                    return false;
                }

                foreach (var (name, valL) in propsL)
                {
                    if (!propsR.TryGetValue(name, out var valR) || !DeepEqualsNumericAware(valL, valR))
                    {
                        return false;
                    }
                }

                return true;
            }

            default:
                return false;
        }
    }

    public static IReadOnlyList<JsonValueChange> DiffItemProps(
        JsonElement before,
        JsonElement after,
        IReadOnlySet<string>? skippedRootProperties = null)
    {
        var changes = new List<JsonValueChange>();
        DiffRecursive(
            before,
            after,
            path: string.Empty,
            parentPropertyName: string.Empty,
            isConfigMode: false,
            skippedRootProperties,
            changes);
        return changes;
    }

    public static IReadOnlyList<JsonValueChange> DiffConfigElements(
        JsonElement before,
        JsonElement after)
    {
        var changes = new List<JsonValueChange>();
        DiffRecursive(
            before,
            after,
            path: string.Empty,
            parentPropertyName: string.Empty,
            isConfigMode: true,
            skippedRootProperties: null,
            changes);
        return changes;
    }

    public static IReadOnlyList<JsonValueChange> DiffCanonicalItemTrees(
        JsonElement before,
        JsonElement after)
    {
        var changes = new List<JsonValueChange>();
        if (before.ValueKind == JsonValueKind.Array && after.ValueKind == JsonValueKind.Array)
        {
            if (before.GetArrayLength() == 0 && after.GetArrayLength() == 0)
            {
                return changes;
            }

            if (AreAllObjectsWithProperty(before, after, "_tpl"))
            {
                DiffCanonicalItemTreesArray(before, after, path: string.Empty, changes);
                return changes;
            }
        }

        DiffRecursive(
            before,
            after,
            path: string.Empty,
            parentPropertyName: string.Empty,
            isConfigMode: true,
            skippedRootProperties: null,
            changes);
        return changes;
    }

    internal static string SemanticSignature(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteSemanticSignature(writer, element);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteSemanticSignature(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                writer.WriteStartObject();
                var sorted = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    sorted[prop.Name] = prop.Value;
                }

                foreach (var (name, val) in sorted)
                {
                    writer.WritePropertyName(name);
                    WriteSemanticSignature(writer, val);
                }

                writer.WriteEndObject();
                break;
            }

            case JsonValueKind.Array:
            {
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteSemanticSignature(writer, item);
                }

                writer.WriteEndArray();
                break;
            }

            case JsonValueKind.Number:
            {
                if (element.TryGetDecimal(out var dec))
                {
                    // Normalize trailing decimal zeros and collapse -0m -> 0m (e.g., 3600.0m -> "3600")
                    var normalized = dec == 0m ? 0m : dec / 1.000000000000000000000000000000000m;
                    writer.WriteRawValue(normalized.ToString(CultureInfo.InvariantCulture));
                }
                else if (element.TryGetDouble(out var dbl))
                {
                    var rounded = LoaderJsonHelpers.RoundCanonical(dbl);
                    writer.WriteNumberValue(rounded);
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

    private static void DiffRecursive(
        JsonElement before,
        JsonElement after,
        string path,
        string parentPropertyName,
        bool isConfigMode,
        IReadOnlySet<string>? skippedRootProperties,
        List<JsonValueChange> changes)
    {
        if (before.ValueKind != after.ValueKind)
        {
            changes.Add(new JsonValueChange(path, JsonChangeKind.Modified, BeforeValue: before.Clone(), AfterValue: after.Clone()));
            return;
        }

        switch (before.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Undefined:
                return;

            case JsonValueKind.Number:
                if (!NumbersEqual(before, after))
                {
                    changes.Add(new JsonValueChange(path, JsonChangeKind.Modified, BeforeValue: before.Clone(), AfterValue: after.Clone()));
                }

                return;

            case JsonValueKind.String:
                if (!string.Equals(before.GetString(), after.GetString(), StringComparison.Ordinal))
                {
                    changes.Add(new JsonValueChange(path, JsonChangeKind.Modified, BeforeValue: before.Clone(), AfterValue: after.Clone()));
                }

                return;

            case JsonValueKind.Object:
                DiffObjects(before, after, path, isConfigMode, skippedRootProperties, changes);
                return;

            case JsonValueKind.Array:
                DiffArrays(before, after, path, parentPropertyName, isConfigMode, changes);
                return;
        }
    }

    private static void DiffObjects(
        JsonElement before,
        JsonElement after,
        string path,
        bool isConfigMode,
        IReadOnlySet<string>? skippedRootProperties,
        List<JsonValueChange> changes)
    {
        var beforeProps = ReadObjectMap(before);
        var afterProps = ReadObjectMap(after);

        var allKeys = new SortedSet<string>(beforeProps.Keys, StringComparer.Ordinal);
        foreach (var k in afterProps.Keys)
        {
            allKeys.Add(k);
        }

        var isRoot = path.Length == 0;
        foreach (var key in allKeys)
        {
            if (isRoot && skippedRootProperties is not null && skippedRootProperties.Contains(key))
            {
                continue;
            }

            var childPath = isRoot ? key : $"{path}.{key}";
            var inBefore = beforeProps.TryGetValue(key, out var bVal);
            var inAfter = afterProps.TryGetValue(key, out var aVal);

            if (!inBefore && inAfter)
            {
                changes.Add(new JsonValueChange(childPath, JsonChangeKind.Added, AfterValue: aVal.Clone()));
            }
            else if (inBefore && !inAfter)
            {
                changes.Add(new JsonValueChange(childPath, JsonChangeKind.Removed, BeforeValue: bVal.Clone()));
            }
            else
            {
                DiffRecursive(bVal, aVal, childPath, key, isConfigMode, skippedRootProperties: null, changes);
            }
        }
    }

    private static void DiffArrays(
        JsonElement before,
        JsonElement after,
        string path,
        string parentPropertyName,
        bool isConfigMode,
        List<JsonValueChange> changes)
    {
        // 1. Config-specific multiset arrays: cultistCircle.directRewards and its requiredItems / reward arrays
        if (isConfigMode)
        {
            if (IsCultistDirectRewardsArrayPath(path))
            {
                DiffCultistDirectRewards(before, after, path, changes);
                return;
            }

            if (IsCultistDirectRewardMultisetField(path, parentPropertyName)
                && TryReadMongoIdMultiset(before, out var bMulti)
                && TryReadMongoIdMultiset(after, out var aMulti))
            {
                DiffMongoIdMultisets(bMulti, aMulti, path, changes);
                return;
            }

            // Canonicalized item-tree arrays (_items in customItemGlobalPresets, items in gifts.*, nested children)
            if ((string.Equals(parentPropertyName, "_items", StringComparison.Ordinal)
                    || string.Equals(parentPropertyName, "children", StringComparison.Ordinal)
                    || (string.Equals(parentPropertyName, "items", StringComparison.Ordinal)
                        && path.StartsWith("gifts.", StringComparison.Ordinal)))
                && AreAllObjectsWithProperty(before, after, "_tpl"))
            {
                DiffCanonicalItemTreesArray(before, after, path, changes);
                return;
            }

            // Keyed object arrays in configs
            var configIdentityKey = ResolveConfigObjectArrayKey(path, parentPropertyName, before, after);
            if (configIdentityKey is not null
                && TryIndexByObjectKey(before, configIdentityKey, out var bKeyed)
                && TryIndexByObjectKey(after, configIdentityKey, out var aKeyed))
            {
                DiffKeyedObjectMaps(bKeyed, aKeyed, path, isConfigMode: true, changes);
                return;
            }

            // Non-multiset 24-hex MongoId arrays across configs/*.json -> diff as unordered sets
            if ((before.GetArrayLength() > 0 || after.GetArrayLength() > 0)
                && TryReadMongoIdSet(before, out var bCfgSet)
                && TryReadMongoIdSet(after, out var aCfgSet))
            {
                EmitSetChangesIfAny(bCfgSet, aCfgSet, path, changes);
                return;
            }
        }
        else
        {
            // Item _props unordered 24-hex arrays
            if (ItemPropsSetArrayNames.Contains(parentPropertyName)
                && TryReadMongoIdSet(before, out var bPropSet)
                && TryReadMongoIdSet(after, out var aPropSet))
            {
                EmitSetChangesIfAny(bPropSet, aPropSet, path, changes);
                return;
            }

            // Item _props named object arrays (Grids, Slots, Chambers, Cartridges, StackSlots)
            if (ItemPropsNamedObjectArrayNames.Contains(parentPropertyName)
                && TryIndexByObjectKey(before, "_name", out var bNamed)
                && TryIndexByObjectKey(after, "_name", out var aNamed))
            {
                DiffKeyedObjectMaps(bNamed, aNamed, path, isConfigMode: false, changes);
                return;
            }
        }

        // Default positional array comparison
        var bLen = before.GetArrayLength();
        var aLen = after.GetArrayLength();
        var minLen = Math.Min(bLen, aLen);

        var bItems = before.EnumerateArray().ToArray();
        var aItems = after.EnumerateArray().ToArray();

        for (var i = 0; i < minLen; i++)
        {
            DiffRecursive(bItems[i], aItems[i], $"{path}[{i}]", string.Empty, isConfigMode, skippedRootProperties: null, changes);
        }

        for (var i = minLen; i < aLen; i++)
        {
            changes.Add(new JsonValueChange($"{path}[{i}]", JsonChangeKind.Added, AfterValue: aItems[i].Clone()));
        }

        for (var i = minLen; i < bLen; i++)
        {
            changes.Add(new JsonValueChange($"{path}[{i}]", JsonChangeKind.Removed, BeforeValue: bItems[i].Clone()));
        }
    }

    private static bool IsCultistDirectRewardsArrayPath(string path) =>
        string.Equals(path, "cultistCircle.directRewards", StringComparison.Ordinal)
        || path.EndsWith(".cultistCircle.directRewards", StringComparison.Ordinal);

    private static bool IsCultistDirectRewardMultisetField(string path, string parentPropertyName) =>
        (string.Equals(parentPropertyName, "requiredItems", StringComparison.Ordinal)
            || string.Equals(parentPropertyName, "reward", StringComparison.Ordinal))
        && path.Contains("cultistCircle.directRewards[", StringComparison.Ordinal);

    private static void DiffCultistDirectRewards(
        JsonElement beforeArr,
        JsonElement afterArr,
        string path,
        List<JsonValueChange> changes)
    {
        var beforeRecipes = beforeArr.EnumerateArray().Select(static el => (Element: el, Sig: SemanticSignature(el))).ToList();
        var afterRecipes = afterArr.EnumerateArray().Select(static el => (Element: el, Sig: SemanticSignature(el))).ToList();

        // 1. Cancel out exact multiset matches
        var unmatchedAfter = new List<(JsonElement Element, string Sig)>(afterRecipes);
        var unmatchedBefore = new List<(JsonElement Element, string Sig)>();

        foreach (var bItem in beforeRecipes)
        {
            var idx = unmatchedAfter.FindIndex(a => string.Equals(a.Sig, bItem.Sig, StringComparison.Ordinal));
            if (idx >= 0)
            {
                unmatchedAfter.RemoveAt(idx);
            }
            else
            {
                unmatchedBefore.Add(bItem);
            }
        }

        if (unmatchedBefore.Count == 0 && unmatchedAfter.Count == 0)
        {
            return;
        }

        // 2. Pair strict symmetric 1-to-1 modifications (isolated edges in the before<->after match graph)
        var pairedBefore = new bool[unmatchedBefore.Count];
        var pairedAfter = new bool[unmatchedAfter.Count];

        var beforeFields = unmatchedBefore
            .Select(static x => (ReqSig: ExtractFieldSig(x.Element, "requiredItems"), RewSig: ExtractFieldSig(x.Element, "reward")))
            .ToArray();
        var afterFields = unmatchedAfter
            .Select(static x => (ReqSig: ExtractFieldSig(x.Element, "requiredItems"), RewSig: ExtractFieldSig(x.Element, "reward")))
            .ToArray();

        var afterMatchesForBefore = new List<int>[unmatchedBefore.Count];
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            afterMatchesForBefore[bi] = [];
        }

        var beforeMatchesForAfter = new List<int>[unmatchedAfter.Count];
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            beforeMatchesForAfter[ai] = [];
        }

        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            var (bReqSig, bRewSig) = beforeFields[bi];
            for (var ai = 0; ai < unmatchedAfter.Count; ai++)
            {
                var (aReqSig, aRewSig) = afterFields[ai];
                var sameRew = !string.IsNullOrEmpty(bRewSig) && string.Equals(bRewSig, aRewSig, StringComparison.Ordinal);
                var sameReq = !string.IsNullOrEmpty(bReqSig) && string.Equals(bReqSig, aReqSig, StringComparison.Ordinal);
                if (sameRew || sameReq)
                {
                    afterMatchesForBefore[bi].Add(ai);
                    beforeMatchesForAfter[ai].Add(bi);
                }
            }
        }

        var symmetricPairs = new List<(int Bi, int Ai, string Label)>();
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            if (afterMatchesForBefore[bi].Count == 1)
            {
                var ai = afterMatchesForBefore[bi][0];
                if (beforeMatchesForAfter[ai].Count == 1)
                {
                    pairedBefore[bi] = true;
                    pairedAfter[ai] = true;
                    symmetricPairs.Add((bi, ai, BuildRecipeLabel(unmatchedBefore[bi].Element, bi)));
                }
            }
        }

        foreach (var (bi, ai, label) in symmetricPairs
            .OrderBy(static p => p.Label, StringComparer.Ordinal)
            .ThenBy(p => unmatchedBefore[p.Bi].Sig, StringComparer.Ordinal))
        {
            DiffRecursive(
                unmatchedBefore[bi].Element,
                unmatchedAfter[ai].Element,
                $"{path}[{label}]",
                string.Empty,
                isConfigMode: true,
                skippedRootProperties: null,
                changes);
        }

        var remainingBefore = new List<(JsonElement Element, string Sig)>();
        for (var i = 0; i < unmatchedBefore.Count; i++)
        {
            if (!pairedBefore[i])
            {
                remainingBefore.Add(unmatchedBefore[i]);
            }
        }

        var remainingAfter = new List<(JsonElement Element, string Sig)>();
        for (var i = 0; i < unmatchedAfter.Count; i++)
        {
            if (!pairedAfter[i])
            {
                remainingAfter.Add(unmatchedAfter[i]);
            }
        }

        // If exactly 1 recipe remained on each side (e.g. both requiredItems and reward changed on a single recipe), diff them directly
        if (remainingBefore.Count == 1 && remainingAfter.Count == 1)
        {
            var label = BuildRecipeLabel(remainingBefore[0].Element, 0);
            DiffRecursive(
                remainingBefore[0].Element,
                remainingAfter[0].Element,
                $"{path}[{label}]",
                string.Empty,
                isConfigMode: true,
                skippedRootProperties: null,
                changes);
            return;
        }

        foreach (var rem in remainingBefore.OrderBy(static x => x.Sig, StringComparer.Ordinal))
        {
            changes.Add(new JsonValueChange($"{path}[-]", JsonChangeKind.Removed, BeforeValue: rem.Element.Clone()));
        }

        foreach (var add in remainingAfter.OrderBy(static x => x.Sig, StringComparer.Ordinal))
        {
            changes.Add(new JsonValueChange($"{path}[+]", JsonChangeKind.Added, AfterValue: add.Element.Clone()));
        }
    }

    private static string ExtractFieldSig(JsonElement obj, string propName) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(propName, out var val)
            ? SemanticSignature(val)
            : string.Empty;

    private static string BuildRecipeLabel(JsonElement recipe, int fallbackIndex)
    {
        if (recipe.ValueKind == JsonValueKind.Object
            && recipe.TryGetProperty("reward", out var rew)
            && rew.ValueKind == JsonValueKind.Array
            && rew.GetArrayLength() > 0)
        {
            var first = rew[0].ValueKind == JsonValueKind.String ? rew[0].GetString() : null;
            if (!string.IsNullOrEmpty(first))
            {
                return rew.GetArrayLength() == 1 ? $"reward={first}" : $"reward={first}+{rew.GetArrayLength() - 1}";
            }
        }

        return fallbackIndex.ToString(CultureInfo.InvariantCulture);
    }

    private static void DiffCanonicalItemTreesArray(
        JsonElement beforeArr,
        JsonElement afterArr,
        string path,
        List<JsonValueChange> changes)
    {
        var beforeNodes = beforeArr.EnumerateArray().Select(static el => (Element: el, Sig: SemanticSignature(el))).ToList();
        var afterNodes = afterArr.EnumerateArray().Select(static el => (Element: el, Sig: SemanticSignature(el))).ToList();

        var unmatchedAfter = new List<(JsonElement Element, string Sig)>(afterNodes);
        var unmatchedBefore = new List<(JsonElement Element, string Sig)>();

        foreach (var bNode in beforeNodes)
        {
            var idx = unmatchedAfter.FindIndex(a => string.Equals(a.Sig, bNode.Sig, StringComparison.Ordinal));
            if (idx >= 0)
            {
                unmatchedAfter.RemoveAt(idx);
            }
            else
            {
                unmatchedBefore.Add(bNode);
            }
        }

        if (unmatchedBefore.Count == 0 && unmatchedAfter.Count == 0)
        {
            return;
        }

        // 1. Pair strict symmetric 1-to-1 unique non-empty slotId nodes first
        var pairedBefore = new bool[unmatchedBefore.Count];
        var pairedAfter = new bool[unmatchedAfter.Count];

        var beforeBySlot = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            var bSlot = LoaderJsonHelpers.ReadOptionalString(unmatchedBefore[bi].Element, "slotId");
            if (string.IsNullOrEmpty(bSlot))
            {
                continue;
            }

            if (!beforeBySlot.TryGetValue(bSlot, out var list))
            {
                list = [];
                beforeBySlot[bSlot] = list;
            }

            list.Add(bi);
        }

        var afterBySlot = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            var aSlot = LoaderJsonHelpers.ReadOptionalString(unmatchedAfter[ai].Element, "slotId");
            if (string.IsNullOrEmpty(aSlot))
            {
                continue;
            }

            if (!afterBySlot.TryGetValue(aSlot, out var list))
            {
                list = [];
                afterBySlot[aSlot] = list;
            }

            list.Add(ai);
        }

        foreach (var (slotId, bIndices) in beforeBySlot)
        {
            if (bIndices.Count != 1
                || !afterBySlot.TryGetValue(slotId, out var aIndices)
                || aIndices.Count != 1)
            {
                continue;
            }

            var bi = bIndices[0];
            var ai = aIndices[0];
            pairedBefore[bi] = true;
            pairedAfter[ai] = true;
            DiffRecursive(
                unmatchedBefore[bi].Element,
                unmatchedAfter[ai].Element,
                FormatBracketPath(path, slotId),
                string.Empty,
                isConfigMode: true,
                skippedRootProperties: null,
                changes);
        }

        // 2. Pair remaining strict symmetric 1-to-1 unique _tpl nodes second
        var beforeByTpl = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            if (pairedBefore[bi])
            {
                continue;
            }

            var bTpl = ReadNormalizedTplKey(unmatchedBefore[bi].Element);
            if (string.IsNullOrEmpty(bTpl))
            {
                continue;
            }

            if (!beforeByTpl.TryGetValue(bTpl, out var list))
            {
                list = [];
                beforeByTpl[bTpl] = list;
            }

            list.Add(bi);
        }

        var afterByTpl = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            if (pairedAfter[ai])
            {
                continue;
            }

            var aTpl = ReadNormalizedTplKey(unmatchedAfter[ai].Element);
            if (string.IsNullOrEmpty(aTpl))
            {
                continue;
            }

            if (!afterByTpl.TryGetValue(aTpl, out var list))
            {
                list = [];
                afterByTpl[aTpl] = list;
            }

            list.Add(ai);
        }

        foreach (var (tpl, bIndices) in beforeByTpl)
        {
            if (bIndices.Count != 1
                || !afterByTpl.TryGetValue(tpl, out var aIndices)
                || aIndices.Count != 1)
            {
                continue;
            }

            var bi = bIndices[0];
            var ai = aIndices[0];
            pairedBefore[bi] = true;
            pairedAfter[ai] = true;
            DiffRecursive(
                unmatchedBefore[bi].Element,
                unmatchedAfter[ai].Element,
                FormatBracketPath(path, tpl),
                string.Empty,
                isConfigMode: true,
                skippedRootProperties: null,
                changes);
        }

        var remBefore = new List<(JsonElement Element, string Sig)>();
        for (var bi = 0; bi < unmatchedBefore.Count; bi++)
        {
            if (!pairedBefore[bi])
            {
                remBefore.Add(unmatchedBefore[bi]);
            }
        }

        var remAfter = new List<(JsonElement Element, string Sig)>();
        for (var ai = 0; ai < unmatchedAfter.Count; ai++)
        {
            if (!pairedAfter[ai])
            {
                remAfter.Add(unmatchedAfter[ai]);
            }
        }

        var removedPath = FormatBracketPath(path, "-");
        foreach (var rem in remBefore.OrderBy(static x => x.Sig, StringComparer.Ordinal))
        {
            changes.Add(new JsonValueChange(removedPath, JsonChangeKind.Removed, BeforeValue: rem.Element.Clone()));
        }

        var addedPath = FormatBracketPath(path, "+");
        foreach (var add in remAfter.OrderBy(static x => x.Sig, StringComparer.Ordinal))
        {
            changes.Add(new JsonValueChange(addedPath, JsonChangeKind.Added, AfterValue: add.Element.Clone()));
        }
    }

    private static string FormatBracketPath(string path, string key) =>
        path.Length == 0 ? $"[{key}]" : $"{path}[{key}]";

    private static string? ReadNormalizedTplKey(JsonElement obj)
    {
        var raw = LoaderJsonHelpers.ReadOptionalString(obj, "_tpl");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return raw;
        }

        var trimmed = raw.Trim();
        return MongoId.TryParse(trimmed, out var mongoId) ? mongoId.Value : trimmed;
    }

    private static string? ResolveConfigObjectArrayKey(
        string path,
        string parentPropertyName,
        JsonElement before,
        JsonElement after)
    {
        if (string.Equals(parentPropertyName, "updateTime", StringComparison.Ordinal)
            || string.Equals(parentPropertyName, "traderWhitelist", StringComparison.Ordinal))
        {
            return "traderId";
        }

        if (string.Equals(parentPropertyName, "customItemGlobalPresets", StringComparison.Ordinal))
        {
            return "_id";
        }

        if (string.Equals(parentPropertyName, "RestrictionsInRaid", StringComparison.Ordinal)
            && AreAllObjectsWithProperty(before, after, "TemplateId"))
        {
            return "TemplateId";
        }

        if (string.Equals(parentPropertyName, "repeatableQuests", StringComparison.Ordinal))
        {
            return AreAllObjectsWithProperty(before, after, "id") ? "id" : "name";
        }

        if (path.EndsWith("events", StringComparison.Ordinal) && AreAllObjectsWithProperty(before, after, "name"))
        {
            return "name";
        }

        return null;
    }

    private static bool AreAllObjectsWithProperty(JsonElement before, JsonElement after, string propName)
    {
        if (before.GetArrayLength() == 0 && after.GetArrayLength() == 0)
        {
            return false;
        }

        foreach (var el in before.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(LoaderJsonHelpers.ReadOptionalString(el, propName)))
            {
                return false;
            }
        }

        foreach (var el in after.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(LoaderJsonHelpers.ReadOptionalString(el, propName)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryIndexByObjectKey(
        JsonElement arr,
        string keyProp,
        out SortedDictionary<string, JsonElement> indexed)
    {
        indexed = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var key = LoaderJsonHelpers.ReadOptionalString(item, keyProp);
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            if (MongoId.TryParse(key, out var mongoKey))
            {
                key = mongoKey.Value;
            }

            if (!indexed.TryAdd(key, item))
            {
                // Duplicate key in array -> fall back to non-keyed diff
                return false;
            }
        }

        return true;
    }

    private static void DiffKeyedObjectMaps(
        SortedDictionary<string, JsonElement> beforeMap,
        SortedDictionary<string, JsonElement> afterMap,
        string path,
        bool isConfigMode,
        List<JsonValueChange> changes)
    {
        var keys = new SortedSet<string>(beforeMap.Keys, StringComparer.Ordinal);
        foreach (var k in afterMap.Keys)
        {
            keys.Add(k);
        }

        foreach (var key in keys)
        {
            var elemPath = $"{path}[{key}]";
            var inB = beforeMap.TryGetValue(key, out var bVal);
            var inA = afterMap.TryGetValue(key, out var aVal);
            if (!inB && inA)
            {
                changes.Add(new JsonValueChange(elemPath, JsonChangeKind.Added, AfterValue: aVal.Clone()));
            }
            else if (inB && !inA)
            {
                changes.Add(new JsonValueChange(elemPath, JsonChangeKind.Removed, BeforeValue: bVal.Clone()));
            }
            else
            {
                DiffRecursive(bVal, aVal, elemPath, string.Empty, isConfigMode, skippedRootProperties: null, changes);
            }
        }
    }

    private static bool TryReadMongoIdSet(JsonElement arr, out SortedSet<MongoId> set)
    {
        set = [];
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

            set.Add(id);
        }

        return true;
    }

    private static void EmitSetChangesIfAny(
        SortedSet<MongoId> beforeSet,
        SortedSet<MongoId> afterSet,
        string path,
        List<JsonValueChange> changes)
    {
        var added = new List<MongoId>();
        foreach (var id in afterSet)
        {
            if (!beforeSet.Contains(id))
            {
                added.Add(id);
            }
        }

        var removed = new List<MongoId>();
        foreach (var id in beforeSet)
        {
            if (!afterSet.Contains(id))
            {
                removed.Add(id);
            }
        }

        if (added.Count > 0 || removed.Count > 0)
        {
            changes.Add(new JsonValueChange(
                Path: path,
                Kind: JsonChangeKind.SetChanged,
                SetAdded: added,
                SetRemoved: removed));
        }
    }

    private static bool TryReadMongoIdMultiset(JsonElement arr, out SortedDictionary<MongoId, int> counts)
    {
        counts = new SortedDictionary<MongoId, int>();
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

            counts[id] = counts.GetValueOrDefault(id) + 1;
        }

        return true;
    }

    private static void DiffMongoIdMultisets(
        SortedDictionary<MongoId, int> beforeCounts,
        SortedDictionary<MongoId, int> afterCounts,
        string path,
        List<JsonValueChange> changes)
    {
        var allIds = new SortedSet<MongoId>(beforeCounts.Keys);
        foreach (var id in afterCounts.Keys)
        {
            allIds.Add(id);
        }

        var deltas = new List<MultisetCountDelta>();
        foreach (var id in allIds)
        {
            var bCnt = beforeCounts.GetValueOrDefault(id);
            var aCnt = afterCounts.GetValueOrDefault(id);
            if (bCnt != aCnt)
            {
                deltas.Add(new MultisetCountDelta(id.Value, bCnt, aCnt));
            }
        }

        if (deltas.Count > 0)
        {
            changes.Add(new JsonValueChange(
                Path: path,
                Kind: JsonChangeKind.MultisetChanged,
                MultisetDeltas: deltas));
        }
    }

    private static Dictionary<string, JsonElement> ReadObjectMap(JsonElement obj)
    {
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var prop in obj.EnumerateObject())
        {
            dict[prop.Name] = prop.Value;
        }

        return dict;
    }
}
