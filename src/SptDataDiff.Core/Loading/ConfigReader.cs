using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal static class ConfigReader
{
    public static (SortedDictionary<string, JsonElement> Configs, HashSet<string> ReferencedIds) ReadConfigs(string sptDataRoot)
    {
        var configsDir = Path.Combine(sptDataRoot, "configs");
        var configs = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        var referencedIds = new HashSet<string>(StringComparer.Ordinal);

        if (!Directory.Exists(configsDir))
        {
            return (configs, referencedIds);
        }

        var files = Directory.EnumerateFiles(configsDir, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(static p => Path.GetFileName(p), StringComparer.Ordinal);

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            using var doc = LoaderJsonHelpers.ParseFile(file);
            CollectReferencedMongoIds(doc.RootElement, referencedIds);
            configs[fileName] = LoaderJsonHelpers.CanonicalizeJsonElement(doc.RootElement);
        }

        return (configs, referencedIds);
    }

    private static void CollectReferencedMongoIds(JsonElement element, HashSet<string> ids)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name.Length == MongoId.HexLength && MongoId.TryParse(prop.Name, out var keyId))
                    {
                        ids.Add(keyId.Value);
                    }

                    CollectReferencedMongoIds(prop.Value, ids);
                }

                break;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectReferencedMongoIds(child, ids);
                }

                break;

            case JsonValueKind.String:
            {
                var str = element.GetString();
                if (str is { Length: MongoId.HexLength } && MongoId.TryParse(str, out var valId))
                {
                    ids.Add(valId.Value);
                }

                break;
            }
        }
    }
}
