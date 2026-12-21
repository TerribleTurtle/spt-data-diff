using System.Collections.Frozen;
using System.Text.Json;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public static partial class ModDirectoryScanner
{
    private static readonly FrozenSet<string> JsonIdentityPropertyNames = new[]
    {
        "_id",
        "id",
        "Id",
        "ID",
        "newId",
        "NewId",
        "customId",
        "CustomId",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> CustomTemplateMarkerProperties = new[]
    {
        "_props",
        "_type",
        "itemTplToClone",
        "newItem",
        "QuestName",
        "conditions",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> DiffReportRootProperties = new[]
    {
        "$schema",
        "schemaVersion",
        "parentFilters",
        "unresolvedParentFilters",
        "items",
        "economy",
        "configs",
        "locations",
        "quests",
        "traders",
        "hideout",
        "globals",
        "bots",
        "impact",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> WatchProfileRootProperties = new[]
    {
        "$schema",
        "schemaVersion",
        "scanDirs",
        "excludeDirs",
        "watchedParents",
        "watchedIds",
        "ignoredIds",
        "watchedProps",
        "watchedConfigs",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> SnapshotRootProperties = new[]
    {
        "$schema",
        "schemaVersion",
        "locales",
        "items",
        "economy",
        "configs",
        "locations",
        "quests",
        "traders",
        "hideout",
        "globals",
        "bots",
        "customization",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static bool InspectJsonFile(string rawText, HashSet<MongoId> modDeclaredIds)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawText, LoaderJsonHelpers.PermissiveDocOptions);
            if (IsSptDataDiffArtifactRoot(doc.RootElement))
            {
                return true;
            }

            CollectModDeclaredIds(doc.RootElement, modDeclaredIds);
        }
        catch (JsonException)
        {
            // Malformed JSON/JSONC fragment: fall back to comment-stripped raw 24-hex scanning.
        }

        return false;
    }

    private static bool IsSptDataDiffArtifactRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (IsSarifArtifactRoot(root))
        {
            return true;
        }

        if (!root.TryGetProperty("schemaVersion", out var verEl)
            || verEl.ValueKind != JsonValueKind.Number
            || !verEl.TryGetInt32(out _))
        {
            return false;
        }

        // 1. Generated DiffReport signature
        if (root.TryGetProperty("parentFilters", out var pf)
            && pf.ValueKind == JsonValueKind.Array
            && root.TryGetProperty("unresolvedParentFilters", out var upf)
            && upf.ValueKind == JsonValueKind.Array
            && AllPropertiesAllowed(root, DiffReportRootProperties))
        {
            return true;
        }

        // 2. WatchProfile signature
        if (AllPropertiesAllowed(root, WatchProfileRootProperties)
            && HasWatchProfileSignatureProperty(root))
        {
            return true;
        }

        // 3. Uncompressed SptSnapshot signature
        if (root.TryGetProperty("locales", out var loc)
            && loc.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("items", out var itm)
            && itm.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("economy", out var eco)
            && eco.ValueKind == JsonValueKind.Object
            && AllPropertiesAllowed(root, SnapshotRootProperties))
        {
            return true;
        }

        return false;
    }

    private static bool IsSarifArtifactRoot(JsonElement root)
    {
        if (!root.TryGetProperty("version", out var verProp)
            || verProp.ValueKind != JsonValueKind.String
            || !string.Equals(verProp.GetString(), "2.1.0", StringComparison.Ordinal)
            || !root.TryGetProperty("runs", out var runsProp)
            || runsProp.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var run in runsProp.EnumerateArray())
        {
            if (run.ValueKind == JsonValueKind.Object
                && run.TryGetProperty("tool", out var toolProp)
                && toolProp.ValueKind == JsonValueKind.Object
                && toolProp.TryGetProperty("driver", out var driverProp)
                && driverProp.ValueKind == JsonValueKind.Object
                && driverProp.TryGetProperty("name", out var nameProp)
                && nameProp.ValueKind == JsonValueKind.String
                && string.Equals(nameProp.GetString(), "spt-data-diff", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectModDeclaredIds(JsonElement root, HashSet<MongoId> modDeclaredIds)
    {
        if (root.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            return;
        }

        var stack = new Stack<JsonElement>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in current.EnumerateObject())
                {
                    if (JsonIdentityPropertyNames.Contains(prop.Name)
                        && prop.Value.ValueKind == JsonValueKind.String
                        && prop.Value.GetString() is { } rawId
                        && MongoId.TryParse(rawId, out var propId))
                    {
                        modDeclaredIds.Add(propId);
                    }

                    if (prop.Value.ValueKind == JsonValueKind.Object
                        && MongoId.TryParse(prop.Name, out var keyId)
                        && HasCustomTemplateMarkerProperty(prop.Value))
                    {
                        modDeclaredIds.Add(keyId);
                    }

                    if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        stack.Push(prop.Value);
                    }
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in current.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        stack.Push(item);
                    }
                }
            }
        }
    }

    private static bool HasCustomTemplateMarkerProperty(JsonElement obj)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (CustomTemplateMarkerProperties.Contains(prop.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AllPropertiesAllowed(JsonElement root, FrozenSet<string> allowed)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (!allowed.Contains(prop.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasWatchProfileSignatureProperty(JsonElement root)
    {
        if (root.TryGetProperty("$schema", out var schemaEl)
            && schemaEl.ValueKind == JsonValueKind.String
            && (schemaEl.GetString()?.Contains("watch-profile", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return true;
        }

        ReadOnlySpan<string> arrayProps =
        [
            "scanDirs",
            "watchedParents",
            "watchedIds",
            "ignoredIds",
            "watchedProps",
            "watchedConfigs",
        ];

        foreach (var propName in arrayProps)
        {
            if (root.TryGetProperty(propName, out var val) && val.ValueKind == JsonValueKind.Array)
            {
                return true;
            }
        }

        return root.TryGetProperty("excludeDirs", out var exVal)
            && exVal.ValueKind is JsonValueKind.Array or JsonValueKind.Null;
    }
}
