using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Loading;

internal static class ConfigReader
{
    private static readonly string[] RuntimeConfigFileNames =
    [
        "sptLogger.json",
        "sptLogger.Development.json",
    ];

    public static (SortedDictionary<string, JsonElement> Configs, HashSet<string> ReferencedIds) ReadConfigs(string sptDataRoot)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sptDataRoot));
        var configsDir = Path.Combine(normalizedRoot, "configs");
        var configs = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        var referencedIds = new HashSet<string>(StringComparer.Ordinal);

        if (Directory.Exists(configsDir))
        {
            var files = Directory.EnumerateFiles(configsDir, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(static p => Path.GetFileName(p), StringComparer.Ordinal);

            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                ReadConfigFile(file, fileName, configs, referencedIds);
            }
        }

        ReadRuntimeLoggerConfigs(normalizedRoot, configs, referencedIds);

        return (configs, referencedIds);
    }

    private static void ReadRuntimeLoggerConfigs(
        string normalizedDataRoot,
        SortedDictionary<string, JsonElement> configs,
        HashSet<string> referencedIds)
    {
        string? siblingRuntimeDir = null;
        if (string.Equals(Path.GetFileName(normalizedDataRoot), "SPT_Data", StringComparison.OrdinalIgnoreCase))
        {
            siblingRuntimeDir = Path.GetDirectoryName(normalizedDataRoot);
        }

        foreach (var fileName in RuntimeConfigFileNames)
        {
            if (ContainsKeyIgnoreCase(configs, fileName))
            {
                continue;
            }

            var inDataRoot = Path.Combine(normalizedDataRoot, fileName);
            if (File.Exists(inDataRoot))
            {
                ReadConfigFile(inDataRoot, fileName, configs, referencedIds);
                continue;
            }

            if (!string.IsNullOrEmpty(siblingRuntimeDir))
            {
                var inRuntimeRoot = Path.Combine(siblingRuntimeDir, fileName);
                if (File.Exists(inRuntimeRoot))
                {
                    ReadConfigFile(inRuntimeRoot, fileName, configs, referencedIds);
                }
            }
        }
    }

    private static void ReadConfigFile(
        string filePath,
        string fileName,
        SortedDictionary<string, JsonElement> configs,
        HashSet<string> referencedIds)
    {
        using var doc = LoaderJsonHelpers.ParseFile(filePath);
        CollectReferencedMongoIds(doc.RootElement, referencedIds);
        configs[fileName] = LoaderJsonHelpers.CanonicalizeJsonElement(doc.RootElement);
    }

    private static bool ContainsKeyIgnoreCase(SortedDictionary<string, JsonElement> configs, string key)
    {
        if (configs.ContainsKey(key))
        {
            return true;
        }

        foreach (var existingKey in configs.Keys)
        {
            if (string.Equals(existingKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
