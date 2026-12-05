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
    string? SourcePath = null);

public static class WatchProfileLoader
{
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

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsoncText, LoaderJsonHelpers.PermissiveDocOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid JSONC in watch profile '{sourcePath ?? "<inline>"}': {ex.Message}", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Watch profile root must be a JSON object.");
            }

            if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, "schemaVersion", out var verEl)
                || verEl.ValueKind != JsonValueKind.Number
                || !verEl.TryGetInt32(out var schemaVersion)
                || schemaVersion != SchemaConstants.CurrentSchemaVersion)
            {
                var actual = verEl.ValueKind == JsonValueKind.Undefined ? "missing" : verEl.GetRawText();
                throw new InvalidDataException(
                    $"Unsupported watch profile schemaVersion '{actual}'. Expected '{SchemaConstants.CurrentSchemaVersion}'.");
            }

            var baseDir = !string.IsNullOrWhiteSpace(sourcePath)
                ? Path.GetDirectoryName(Path.GetFullPath(sourcePath))
                : null;

            var rawScanDirs = ReadStringArray(root, "scanDirs", required: false) ?? [];
            var resolvedScanDirs = new List<string>(rawScanDirs.Count);
            foreach (var dir in rawScanDirs)
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }

                var resolved = !Path.IsPathRooted(dir) && !string.IsNullOrEmpty(baseDir)
                    ? Path.GetFullPath(Path.Combine(baseDir, dir))
                    : Path.GetFullPath(dir);
                resolvedScanDirs.Add(resolved);
            }

            var excludeDirs = ReadStringArray(root, "excludeDirs", required: false);
            var watchedParents = ReadStringArray(root, "watchedParents", required: false) ?? [];
            var rawWatchedIds = ReadStringArray(root, "watchedIds", required: false) ?? [];
            var normalizedWatchedIds = new List<string>(rawWatchedIds.Count);

            foreach (var rawId in rawWatchedIds)
            {
                if (!MongoId.TryParse(rawId.AsSpan().Trim(), out var parsedId))
                {
                    throw new InvalidDataException($"Invalid 24-hex MongoId '{rawId}' in watch profile 'watchedIds'.");
                }

                normalizedWatchedIds.Add(parsedId.Value);
            }

            var watchedProps = ReadStringArray(root, "watchedProps", required: false) ?? [];
            var watchedConfigs = ReadStringArray(root, "watchedConfigs", required: false) ?? [];

            return new WatchProfile(
                SchemaVersion: schemaVersion,
                ScanDirs: resolvedScanDirs,
                ExcludeDirs: excludeDirs,
                WatchedParents: watchedParents,
                WatchedIds: normalizedWatchedIds,
                WatchedProps: watchedProps,
                WatchedConfigs: watchedConfigs,
                SourcePath: sourcePath);
        }
    }

    private static List<string>? ReadStringArray(JsonElement root, string propName, bool required)
    {
        if (!LoaderJsonHelpers.TryGetPropertyCaseInsensitive(root, propName, out var el)
            || el.ValueKind == JsonValueKind.Null)
        {
            if (required)
            {
                throw new InvalidDataException($"Missing required array property '{propName}' in watch profile.");
            }

            return null;
        }

        if (el.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Expected JSON array for '{propName}' in watch profile.");
        }

        var list = new List<string>(el.GetArrayLength());
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"Expected string element in '{propName}' array in watch profile.");
            }

            var val = item.GetString()?.Trim();
            if (!string.IsNullOrEmpty(val))
            {
                list.Add(val);
            }
        }

        return list;
    }
}
