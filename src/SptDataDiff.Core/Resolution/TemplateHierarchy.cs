using System.Collections.Frozen;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Resolution;

public sealed class TemplateHierarchy
{
    public const int MaxHierarchyHops = 32;

    private readonly MongoId[] _ids;
    private readonly FrozenDictionary<MongoId, int> _indexById;
    private readonly int[] _beforeParents;
    private readonly int[]? _afterParents;
    private readonly FrozenDictionary<string, int[]> _indicesByName;

    private TemplateHierarchy(
        MongoId[] ids,
        FrozenDictionary<MongoId, int> indexById,
        int[] beforeParents,
        int[]? afterParents,
        FrozenDictionary<string, int[]> indicesByName)
    {
        _ids = ids;
        _indexById = indexById;
        _beforeParents = beforeParents;
        _afterParents = afterParents;
        _indicesByName = indicesByName;
    }

    public static TemplateHierarchy FromSnapshot(SptSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Build(snapshot, after: null);
    }

    public static TemplateHierarchy FromSnapshots(SptSnapshot before, SptSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return Build(before, after);
    }

    public IReadOnlySet<MongoId> ResolveMatchingRoots(string idOrNodeName)
    {
        ArgumentNullException.ThrowIfNull(idOrNodeName);
        var trimmed = idOrNodeName.Trim();
        if (trimmed.Length == 0)
        {
            return FrozenSet<MongoId>.Empty;
        }

        if (MongoId.TryParse(trimmed, out var exactId))
        {
            return _indexById.ContainsKey(exactId)
                ? new[] { exactId }.ToFrozenSet()
                : FrozenSet<MongoId>.Empty;
        }

        if (!_indicesByName.TryGetValue(trimmed, out var matchedIndices))
        {
            return FrozenSet<MongoId>.Empty;
        }

        var roots = new MongoId[matchedIndices.Length];
        for (var i = 0; i < matchedIndices.Length; i++)
        {
            roots[i] = _ids[matchedIndices[i]];
        }

        return roots.ToFrozenSet();
    }

    public IReadOnlySet<MongoId> ResolveSubtree(string idOrNodeName)
    {
        ArgumentNullException.ThrowIfNull(idOrNodeName);
        return ResolveSubtree(ResolveMatchingRoots(idOrNodeName));
    }

    public IReadOnlySet<MongoId> ResolveSubtree(IReadOnlySet<MongoId> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (roots.Count == 0)
        {
            return FrozenSet<MongoId>.Empty;
        }

        var isRoot = new bool[_ids.Length];
        foreach (var root in roots)
        {
            if (_indexById.TryGetValue(root, out var rootIdx))
            {
                isRoot[rootIdx] = true;
            }
        }

        var matched = new List<MongoId>();
        for (var i = 0; i < _ids.Length; i++)
        {
            if (ReachesRootWithinCap(i, _beforeParents, isRoot)
                || (_afterParents is not null && ReachesRootWithinCap(i, _afterParents, isRoot)))
            {
                matched.Add(_ids[i]);
            }
        }

        return matched.ToFrozenSet();
    }

    private static bool ReachesRootWithinCap(int startIndex, int[] parentIndices, bool[] isRoot)
    {
        var current = startIndex;
        for (var hop = 0; hop <= MaxHierarchyHops && current >= 0; hop++)
        {
            if (isRoot[current])
            {
                return true;
            }

            current = parentIndices[current];
        }

        return false;
    }

    private static TemplateHierarchy Build(SptSnapshot before, SptSnapshot? after)
    {
        var idSet = new SortedSet<MongoId>(before.Items.Keys);
        if (after is not null)
        {
            foreach (var id in after.Items.Keys)
            {
                idSet.Add(id);
            }
        }

        var ids = idSet.ToArray();
        var indexPairs = new KeyValuePair<MongoId, int>[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            indexPairs[i] = new KeyValuePair<MongoId, int>(ids[i], i);
        }

        var indexById = indexPairs.ToFrozenDictionary();
        var beforeParents = BuildParentArray(ids, before.Items, indexById);
        var afterParents = after is null ? null : BuildParentArray(ids, after.Items, indexById);
        var isNode = BuildNodeFlags(ids, before.Items, after?.Items);

        var nameBuckets = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        IndexNames(before, indexById, nameBuckets);
        if (after is not null)
        {
            IndexNames(after, indexById, nameBuckets);
        }

        var frozenNames = nameBuckets.ToFrozenDictionary(
            static kvp => kvp.Key,
            kvp => SelectPreferredIndices(kvp.Value, isNode),
            StringComparer.OrdinalIgnoreCase);

        return new TemplateHierarchy(ids, indexById, beforeParents, afterParents, frozenNames);
    }

    private static bool[] BuildNodeFlags(
        MongoId[] ids,
        IReadOnlyDictionary<MongoId, ItemTemplate> beforeItems,
        IReadOnlyDictionary<MongoId, ItemTemplate>? afterItems)
    {
        var isNode = new bool[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            if ((beforeItems.TryGetValue(id, out var bTpl) && IsNodeTemplate(bTpl))
                || (afterItems is not null && afterItems.TryGetValue(id, out var aTpl) && IsNodeTemplate(aTpl)))
            {
                isNode[i] = true;
            }
        }

        return isNode;
    }

    private static bool IsNodeTemplate(ItemTemplate template) =>
        string.Equals(template.Type, "Node", StringComparison.OrdinalIgnoreCase);

    private static int[] SelectPreferredIndices(HashSet<int> indices, bool[] isNode)
    {
        var hasNode = false;
        foreach (var idx in indices)
        {
            if (isNode[idx])
            {
                hasNode = true;
                break;
            }
        }

        return hasNode
            ? indices.Where(idx => isNode[idx]).Order().ToArray()
            : indices.Order().ToArray();
    }

    private static int[] BuildParentArray(
        MongoId[] ids,
        IReadOnlyDictionary<MongoId, ItemTemplate> items,
        FrozenDictionary<MongoId, int> indexById)
    {
        var parents = new int[ids.Length];
        Array.Fill(parents, -1);

        for (var i = 0; i < ids.Length; i++)
        {
            if (items.TryGetValue(ids[i], out var tpl)
                && tpl.ParentId is { } parentId
                && indexById.TryGetValue(parentId, out var parentIdx))
            {
                parents[i] = parentIdx;
            }
        }

        return parents;
    }

    private static void IndexNames(
        SptSnapshot snapshot,
        FrozenDictionary<MongoId, int> indexById,
        Dictionary<string, HashSet<int>> buckets)
    {
        foreach (var (id, item) in snapshot.Items)
        {
            if (!indexById.TryGetValue(id, out var idx))
            {
                continue;
            }

            AddName(buckets, item.Name, idx);
            if (snapshot.Locales.TryGetValue($"{id.Value} Name", out var enName))
            {
                AddName(buckets, enName, idx);
            }
        }
    }

    private static void AddName(Dictionary<string, HashSet<int>> buckets, string? candidate, int index)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return;
        }

        var trimmed = candidate.Trim();
        if (!buckets.TryGetValue(trimmed, out var indices))
        {
            indices = [];
            buckets[trimmed] = indices;
        }

        indices.Add(index);
    }
}
