using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public sealed record WatchProfile(
    int SchemaVersion,
    IReadOnlyList<string> ScanDirs,
    IReadOnlyList<string>? ExcludeDirs,
    IReadOnlyList<string> WatchedParents,
    IReadOnlyList<string> WatchedIds,
    IReadOnlyList<string> WatchedProps,
    IReadOnlyList<string> WatchedConfigs,
    string? SourcePath = null,
    IReadOnlyList<string>? IgnoredIds = null);

public static class WatchProfileLoader
{
    private static readonly FrozenSet<string> AllowedRootProperties = new[]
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

    private static readonly string SortedAllowedPropertiesList =
        string.Join(", ", AllowedRootProperties.OrderBy(static p => p, StringComparer.Ordinal));

    public static WatchProfile Load(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Watch profile file not found: '{fullPath}'.", fullPath);
        }

        var text = File.ReadAllText(fullPath, Encoding.UTF8);
        return Parse(text, fullPath);
    }

    public static WatchProfile Parse(string jsoncText, string? sourcePath = null)
    {
        ArgumentNullException.ThrowIfNull(jsoncText);
        var sourceLabel = string.IsNullOrWhiteSpace(sourcePath) ? "<inline>" : sourcePath;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsoncText, LoaderJsonHelpers.PermissiveDocOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid JSONC in watch profile '{sourceLabel}': {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Watch profile '{sourceLabel}' root must be a JSON object.");
            }

            foreach (var prop in root.EnumerateObject())
            {
                if (!AllowedRootProperties.Contains(prop.Name))
                {
                    throw new InvalidDataException(
                        $"Unknown property '{prop.Name}' in watch profile '{sourceLabel}'. Allowed properties: {SortedAllowedPropertiesList}.");
                }

                if (string.Equals(prop.Name, "$schema", StringComparison.Ordinal)
                    && prop.Value.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException($"Expected string value for '$schema' in watch profile '{sourceLabel}'.");
                }
            }

            if (!root.TryGetProperty("schemaVersion", out var verEl)
                || verEl.ValueKind != JsonValueKind.Number
                || !verEl.TryGetInt32(out var schemaVersion)
                || schemaVersion < SchemaConstants.MinSupportedWatchProfileSchemaVersion
                || schemaVersion > SchemaConstants.CurrentSchemaVersion)
            {
                var actual = verEl.ValueKind == JsonValueKind.Undefined ? "missing" : verEl.GetRawText();
                throw new InvalidDataException(
                    $"Unsupported watch profile schemaVersion '{actual}' in '{sourceLabel}'. Expected '{SchemaConstants.MinSupportedWatchProfileSchemaVersion}'..'{SchemaConstants.CurrentSchemaVersion}'.");
            }

            var baseDir = !string.IsNullOrWhiteSpace(sourcePath)
                ? Path.GetDirectoryName(Path.GetFullPath(sourcePath))
                : null;

            var rawScanDirs = ReadStringArray(root, "scanDirs", sourceLabel, allowNull: false, trimItems: true) ?? [];
            var resolvedScanDirs = new List<string>(rawScanDirs.Count);
            foreach (var dir in rawScanDirs)
            {
                var resolved = !Path.IsPathRooted(dir) && !string.IsNullOrEmpty(baseDir)
                    ? Path.GetFullPath(Path.Combine(baseDir, dir))
                    : Path.GetFullPath(dir);
                resolvedScanDirs.Add(resolved);
            }

            var excludeDirs = ReadStringArray(root, "excludeDirs", sourceLabel, allowNull: true, trimItems: true);
            var watchedParents = ReadStringArray(root, "watchedParents", sourceLabel, allowNull: false, trimItems: true) ?? [];
            var normalizedWatchedIds = ParseMongoIdArray(root, "watchedIds", sourceLabel);
            var normalizedIgnoredIds = ParseMongoIdArray(root, "ignoredIds", sourceLabel);
            var watchedProps = ReadStringArray(root, "watchedProps", sourceLabel, allowNull: false, trimItems: true) ?? [];
            var watchedConfigs = ReadStringArray(root, "watchedConfigs", sourceLabel, allowNull: false, trimItems: true) ?? [];

            return new WatchProfile(
                SchemaVersion: schemaVersion,
                ScanDirs: resolvedScanDirs,
                ExcludeDirs: excludeDirs,
                WatchedParents: watchedParents,
                WatchedIds: normalizedWatchedIds,
                WatchedProps: watchedProps,
                WatchedConfigs: watchedConfigs,
                SourcePath: sourcePath,
                IgnoredIds: normalizedIgnoredIds);
        }
    }

    private static List<string> ParseMongoIdArray(JsonElement root, string propName, string sourceLabel)
    {
        var rawIds = ReadStringArray(root, propName, sourceLabel, allowNull: false, trimItems: false);
        if (rawIds is null)
        {
            return [];
        }

        var normalized = new List<string>(rawIds.Count);
        foreach (var rawId in rawIds)
        {
            if (!MongoId.TryParse(rawId.AsSpan(), out var parsedId))
            {
                var whitespaceHint = MongoId.TryParse(rawId.AsSpan().Trim(), out _)
                    ? " (remove surrounding whitespace)"
                    : string.Empty;
                throw new InvalidDataException(
                    $"Invalid 24-hex MongoId '{rawId}' in watch profile '{sourceLabel}' property '{propName}'{whitespaceHint}.");
            }

            normalized.Add(parsedId.Value);
        }

        return normalized;
    }

    private static List<string>? ReadStringArray(
        JsonElement root,
        string propName,
        string sourceLabel,
        bool allowNull,
        bool trimItems)
    {
        if (!root.TryGetProperty(propName, out var el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Null)
        {
            if (allowNull)
            {
                return null;
            }

            throw new InvalidDataException($"Property '{propName}' in watch profile '{sourceLabel}' must be a JSON array, not null.");
        }

        if (el.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Expected JSON array for '{propName}' in watch profile '{sourceLabel}'.");
        }

        var list = new List<string>(el.GetArrayLength());
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"Expected string element in '{propName}' array in watch profile '{sourceLabel}'.");
            }

            var raw = item.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new InvalidDataException(
                    $"Empty or whitespace string element is not allowed in '{propName}' in watch profile '{sourceLabel}'.");
            }

            list.Add(trimItems ? raw.Trim() : raw);
        }

        return list;
    }
}
