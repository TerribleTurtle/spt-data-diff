using System.Collections.Frozen;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public sealed record ModScanResult(
    int ScannedFileCount,
    IReadOnlyDictionary<MongoId, IReadOnlyList<SourceProvenance>> ReferencesById)
{
    public int SkippedDllCount { get; init; }

    public int SkippedGeneratedFileCount { get; init; }

    public IReadOnlySet<MongoId> ModDeclaredIds { get; init; } = FrozenSet<MongoId>.Empty;

    public IReadOnlyDictionary<string, int> SymbolicEnumCounts { get; init; } = FrozenDictionary<string, int>.Empty;

    public IReadOnlyList<string> SymbolicConfigFiles { get; init; } = [];
}

public static partial class ModDirectoryScanner
{
    private const int MaxRecursionDepth = 128;
    private const int MinSymbolicReferenceLength = 10;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static readonly FrozenSet<string> SupportedExtensions = new[]
    {
        ".cs",
        ".json",
        ".jsonc",
        ".ts",
        ".js",
        ".cfg",
        ".yml",
        ".yaml",
        ".xml",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> SymbolicCodeExtensions = new[]
    {
        ".cs",
        ".ts",
        ".js",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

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

    private static readonly FrozenSet<string> AlwaysDefaultExcludedDirs = new[]
    {
        "bin",
        "obj",
        "dist",
        "build",
        "out",
        "artifacts",
        "node_modules",
        "schemas",
        "tools",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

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

    public static void ValidateDirectoriesExist(IEnumerable<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);

        foreach (var rawDir in directories)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                continue;
            }

            var rootPath = Path.GetFullPath(rawDir);
            if (!Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException($"Mod scan directory not found: '{rootPath}'.");
            }
        }
    }

    public static ModScanResult ScanDirectories(
        IReadOnlyList<string> directories,
        bool includeTests = false,
        IReadOnlyList<string>? excludeDirsOverride = null,
        IReadOnlyList<string>? excludeFiles = null)
    {
        ArgumentNullException.ThrowIfNull(directories);

        var excludedFiles = new HashSet<string>(PathComparer);
        if (excludeFiles is not null)
        {
            foreach (var rawExclude in excludeFiles)
            {
                if (string.IsNullOrWhiteSpace(rawExclude))
                {
                    continue;
                }

                var canonicalExclude = ResolveCanonicalFilePath(rawExclude, parentAlreadyCanonical: false)
                    ?? Path.GetFullPath(rawExclude);
                excludedFiles.Add(canonicalExclude);
            }
        }

        var visitedDirs = new HashSet<string>(PathComparer);
        var seenFiles = new HashSet<string>(PathComparer);
        var visitedDlls = new HashSet<string>(PathComparer);
        var refsById = new SortedDictionary<MongoId, HashSet<(string File, int Line)>>();
        var modDeclaredIds = new HashSet<MongoId>();
        var symbolicEnumCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var symbolicConfigFiles = new SortedSet<string>(StringComparer.Ordinal);
        var scannedFileCount = 0;
        var skippedGeneratedCount = 0;

        foreach (var rawDir in directories)
        {
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                continue;
            }

            var rootPath = Path.GetFullPath(rawDir);
            if (!Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException($"Mod scan directory not found: '{rootPath}'.");
            }

            var canonicalRoot = ResolveCanonicalDirectoryPath(rootPath);
            if (!visitedDirs.Add(canonicalRoot))
            {
                continue;
            }

            WalkDirectory(
                canonicalRoot,
                canonicalRoot,
                depth: 0,
                includeTests,
                excludeDirsOverride,
                excludedFiles,
                visitedDirs,
                seenFiles,
                visitedDlls,
                refsById,
                modDeclaredIds,
                symbolicEnumCounts,
                symbolicConfigFiles,
                ref scannedFileCount,
                ref skippedGeneratedCount);
        }

        var frozenRefs = new SortedDictionary<MongoId, IReadOnlyList<SourceProvenance>>();
        foreach (var (id, locations) in refsById)
        {
            frozenRefs[id] = locations
                .OrderBy(static x => x.File, StringComparer.Ordinal)
                .ThenBy(static x => x.Line)
                .Select(static x => new SourceProvenance(x.File, x.Line))
                .ToArray();
        }

        return new ModScanResult(scannedFileCount, frozenRefs)
        {
            SkippedDllCount = visitedDlls.Count,
            SkippedGeneratedFileCount = skippedGeneratedCount,
            ModDeclaredIds = modDeclaredIds.Count > 0 ? modDeclaredIds.ToFrozenSet() : FrozenSet<MongoId>.Empty,
            SymbolicEnumCounts = symbolicEnumCounts,
            SymbolicConfigFiles = [.. symbolicConfigFiles],
        };
    }

    private static void WalkDirectory(
        string scanRoot,
        string currentDir,
        int depth,
        bool includeTests,
        IReadOnlyList<string>? excludeDirsOverride,
        HashSet<string> excludedFiles,
        HashSet<string> visitedDirs,
        HashSet<string> seenFiles,
        HashSet<string> visitedDlls,
        SortedDictionary<MongoId, HashSet<(string File, int Line)>> refsById,
        HashSet<MongoId> modDeclaredIds,
        SortedDictionary<string, int> symbolicEnumCounts,
        SortedSet<string> symbolicConfigFiles,
        ref int scannedFileCount,
        ref int skippedGeneratedCount)
    {
        var files = Directory.EnumerateFiles(currentDir)
            .OrderBy(static f => f, StringComparer.Ordinal);

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file);
            if (string.Equals(ext, ".dll", StringComparison.OrdinalIgnoreCase))
            {
                var canonicalDll = ResolveCanonicalFilePath(file, parentAlreadyCanonical: true);
                if (canonicalDll is not null && !excludedFiles.Contains(canonicalDll))
                {
                    visitedDlls.Add(canonicalDll);
                }

                continue;
            }

            if (IsTypeScriptDeclarationStub(file) || !SupportedExtensions.Contains(ext))
            {
                continue;
            }

            var canonicalFile = ResolveCanonicalFilePath(file, parentAlreadyCanonical: true);
            if (canonicalFile is null
                || IsTypeScriptDeclarationStub(canonicalFile)
                || excludedFiles.Contains(canonicalFile)
                || !seenFiles.Add(canonicalFile))
            {
                continue;
            }

            if (ScanSingleFile(canonicalFile, ext, refsById, modDeclaredIds, symbolicEnumCounts, symbolicConfigFiles))
            {
                scannedFileCount++;
            }
            else
            {
                skippedGeneratedCount++;
            }
        }

        if (depth >= MaxRecursionDepth)
        {
            return;
        }

        var subDirs = Directory.EnumerateDirectories(currentDir)
            .OrderBy(static d => d, StringComparer.Ordinal);

        foreach (var subDir in subDirs)
        {
            // Skip directory symlinks and Windows junctions to prevent cyclic recursion and alias double-scans.
            // Checking LinkTarget (rather than raw ReparsePoint) avoids false-skipping cloud placeholder folders.
            var dirInfo = new DirectoryInfo(subDir);
            if (dirInfo.LinkTarget is not null)
            {
                continue;
            }

            var dirName = Path.GetFileName(subDir);
            var relPath = Path.GetRelativePath(scanRoot, subDir).Replace('\\', '/');

            if (ShouldExcludeDirectory(dirName, relPath, includeTests, excludeDirsOverride))
            {
                continue;
            }

            var canonicalSubDir = ResolveCanonicalDirectoryPath(subDir);
            if (!visitedDirs.Add(canonicalSubDir))
            {
                continue;
            }

            WalkDirectory(
                scanRoot,
                canonicalSubDir,
                depth + 1,
                includeTests,
                excludeDirsOverride,
                excludedFiles,
                visitedDirs,
                seenFiles,
                visitedDlls,
                refsById,
                modDeclaredIds,
                symbolicEnumCounts,
                symbolicConfigFiles,
                ref scannedFileCount,
                ref skippedGeneratedCount);
        }
    }

    private static string ResolveCanonicalDirectoryPath(string dirPath)
    {
        var currentPath = NormalizeDirectoryPath(Path.GetFullPath(dirPath));

        for (var hop = 0; hop < 16; hop++)
        {
            var tailSegments = new List<string>();
            var probe = new DirectoryInfo(currentPath);
            string? rewritten = null;

            while (probe is not null)
            {
                if (probe.Exists && probe.LinkTarget is not null)
                {
                    try
                    {
                        var target = probe.ResolveLinkTarget(returnFinalTarget: true);
                        if (target is not null && Directory.Exists(target.FullName))
                        {
                            var resolvedBase = target.FullName;
                            for (var i = tailSegments.Count - 1; i >= 0; i--)
                            {
                                resolvedBase = Path.Combine(resolvedBase, tailSegments[i]);
                            }

                            rewritten = NormalizeDirectoryPath(Path.GetFullPath(resolvedBase));
                        }
                    }
                    catch (IOException)
                    {
                        // Broken or cyclic link target; fall back to normalized full path.
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Insufficient permissions to resolve link target; fall back to normalized full path.
                    }

                    break;
                }

                if (probe.Parent is null)
                {
                    break;
                }

                tailSegments.Add(probe.Name);
                probe = probe.Parent;
            }

            if (rewritten is null || PathComparer.Equals(rewritten, currentPath))
            {
                break;
            }

            currentPath = rewritten;
        }

        return currentPath;
    }

    private static string? ResolveCanonicalFilePath(string filePath, bool parentAlreadyCanonical)
    {
        var full = Path.GetFullPath(filePath);
        if (!parentAlreadyCanonical && Path.GetDirectoryName(full) is { Length: > 0 } parentDir)
        {
            full = Path.Combine(ResolveCanonicalDirectoryPath(parentDir), Path.GetFileName(full));
        }

        var info = new FileInfo(full);
        if (info.LinkTarget is null)
        {
            return full;
        }

        try
        {
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null && File.Exists(target.FullName))
            {
                var targetFull = Path.GetFullPath(target.FullName);
                if (Path.GetDirectoryName(targetFull) is { Length: > 0 } targetParent)
                {
                    targetFull = Path.Combine(ResolveCanonicalDirectoryPath(targetParent), Path.GetFileName(targetFull));
                }

                return targetFull;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return File.Exists(full) ? full : null;
    }

    private static string NormalizeDirectoryPath(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (PathComparer.Equals(fullPath, root))
        {
            return fullPath;
        }

        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool ShouldExcludeDirectory(
        string dirName,
        string relativePath,
        bool includeTests,
        IReadOnlyList<string>? excludeDirsOverride)
    {
        if (excludeDirsOverride is not null)
        {
            foreach (var rawPattern in excludeDirsOverride)
            {
                if (string.IsNullOrWhiteSpace(rawPattern))
                {
                    continue;
                }

                var pattern = rawPattern.Trim().Replace('\\', '/');
                if (includeTests && IsTestPattern(pattern))
                {
                    continue;
                }

                if (FileSystemName.MatchesSimpleExpression(pattern, dirName, ignoreCase: true)
                    || FileSystemName.MatchesSimpleExpression(pattern, relativePath, ignoreCase: true))
                {
                    return true;
                }
            }

            return false;
        }

        if (dirName.StartsWith('.'))
        {
            return true;
        }

        if (AlwaysDefaultExcludedDirs.Contains(dirName))
        {
            return true;
        }

        if (!includeTests
            && (string.Equals(dirName, "tests", StringComparison.OrdinalIgnoreCase)
                || dirName.Contains("Tests", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static bool IsTestPattern(string pattern) =>
        string.Equals(pattern, "tests", StringComparison.OrdinalIgnoreCase)
        || string.Equals(pattern, "*tests*", StringComparison.OrdinalIgnoreCase);

    private static bool IsTypeScriptDeclarationStub(string path) =>
        path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);

    private static bool ScanSingleFile(
        string fullFilePath,
        string extension,
        SortedDictionary<MongoId, HashSet<(string File, int Line)>> refsById,
        HashSet<MongoId> modDeclaredIds,
        SortedDictionary<string, int> symbolicEnumCounts,
        SortedSet<string> symbolicConfigFiles)
    {
        var rawText = File.ReadAllText(fullFilePath, Encoding.UTF8);
        if (IsJsonExtension(extension) && InspectJsonFile(rawText, modDeclaredIds))
        {
            return false;
        }

        var scanSymbols = SymbolicCodeExtensions.Contains(extension);
        var minInterestingLength = scanSymbols ? MinSymbolicReferenceLength : MongoId.HexLength;
        if (rawText.Length < minInterestingLength)
        {
            return true;
        }

        var stripped = StripCommentsPreservingLines(rawText, extension);
        if (scanSymbols)
        {
            CollectSymbolicReferences(stripped, symbolicEnumCounts, symbolicConfigFiles);
        }

        if (stripped.Length < MongoId.HexLength)
        {
            return true;
        }

        var line = 1;
        var i = 0;
        var len = stripped.Length;

        while (i < len)
        {
            var ch = stripped[i];
            if (ch == '\n')
            {
                line++;
                i++;
                continue;
            }

            if (char.IsAsciiHexDigit(ch) && (i == 0 || !IsWordBoundaryBlocker(stripped[i - 1])))
            {
                var runEnd = i + 1;
                while (runEnd < len && char.IsAsciiHexDigit(stripped[runEnd]))
                {
                    runEnd++;
                }

                var runLen = runEnd - i;
                var afterBoundaryOk = runEnd == len || !IsWordBoundaryBlocker(stripped[runEnd]);
                if (runLen == MongoId.HexLength
                    && afterBoundaryOk
                    && MongoId.TryParse(stripped.AsSpan(i, MongoId.HexLength), out var mongoId))
                {
                    if (!refsById.TryGetValue(mongoId, out var set))
                    {
                        set = [];
                        refsById[mongoId] = set;
                    }

                    set.Add((fullFilePath, line));
                }

                // Advance past the entire contiguous word/hex token so longer hashes (SHA1/SHA256) never match substrings
                while (runEnd < len && IsWordBoundaryBlocker(stripped[runEnd]))
                {
                    runEnd++;
                }

                i = runEnd;
                continue;
            }

            i++;
        }

        return true;
    }

    private static bool IsJsonExtension(string extension) =>
        string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase)
        || string.Equals(extension, ".jsonc", StringComparison.OrdinalIgnoreCase);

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
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("schemaVersion", out var verEl)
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

    private static void CollectSymbolicReferences(
        string commentStrippedSource,
        SortedDictionary<string, int> symbolicEnumCounts,
        SortedSet<string> symbolicConfigFiles)
    {
        foreach (Match match in SymbolicEnumRegex().Matches(commentStrippedSource))
        {
            var enumName = match.Groups[1].Value;
            symbolicEnumCounts[enumName] = symbolicEnumCounts.TryGetValue(enumName, out var existing)
                ? existing + 1
                : 1;

            if (string.Equals(enumName, "ConfigTypes", StringComparison.Ordinal))
            {
                symbolicConfigFiles.Add(MapConfigTypeFileName(match.Groups[2].Value));
            }
        }
    }

    private static string MapConfigTypeFileName(string member) =>
        member switch
        {
            "BTR" => "btrdelivery.json",
            "SEASONAL_EVENT" => "seasonalevents.json",
            _ => string.Concat(member.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant(), ".json"),
        };

    [GeneratedRegex(@"\b(ItemTpl|BaseClasses|Traders|QuestTpl|HideoutAreas|ConfigTypes)\.([A-Z][A-Z0-9_]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolicEnumRegex();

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

    private static bool IsWordBoundaryBlocker(char ch) =>
        char.IsAsciiLetterOrDigit(ch) || ch == '_';

    private static string StripCommentsPreservingLines(string source, string extension)
    {
        if (string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase))
        {
            return StripXmlCommentsPreservingLines(source);
        }

        if (string.Equals(extension, ".cfg", StringComparison.OrdinalIgnoreCase))
        {
            return StripLineCommentsPreservingLines(source, allowSemicolon: true);
        }

        if (string.Equals(extension, ".yml", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".yaml", StringComparison.OrdinalIgnoreCase))
        {
            return StripLineCommentsPreservingLines(source, allowSemicolon: false);
        }

        return StripCStyleCommentsPreservingLines(source, jsonStringsOnly: IsJsonExtension(extension));
    }

    private static string StripLineCommentsPreservingLines(string source, bool allowSemicolon)
    {
        var chars = source.ToCharArray();
        var len = chars.Length;
        var i = 0;

        while (i < len)
        {
            var c = chars[i];

            // Single-line double-quoted string "..." (never treat apostrophe ' as string opener in .cfg/.yml/.yaml)
            if (c == '"')
            {
                i++;
                while (i < len && chars[i] != '\n' && chars[i] != '\r')
                {
                    if (chars[i] == '\\' && i + 1 < len && chars[i + 1] != '\n' && chars[i + 1] != '\r')
                    {
                        i += 2;
                        continue;
                    }

                    if (chars[i] == '"')
                    {
                        i++;
                        break;
                    }

                    i++;
                }

                continue;
            }

            if (c == '#' || (allowSemicolon && c == ';'))
            {
                while (i < len && chars[i] != '\n' && chars[i] != '\r')
                {
                    chars[i] = ' ';
                    i++;
                }

                continue;
            }

            i++;
        }

        return new string(chars);
    }

    private static string StripXmlCommentsPreservingLines(string source)
    {
        var chars = source.ToCharArray();
        var len = chars.Length;
        var i = 0;

        while (i < len)
        {
            if (chars[i] == '<')
            {
                if (source.AsSpan(i).StartsWith("<![CDATA[", StringComparison.Ordinal))
                {
                    i += "<![CDATA[".Length;
                    while (i < len)
                    {
                        if (chars[i] == ']' && i + 2 < len && chars[i + 1] == ']' && chars[i + 2] == '>')
                        {
                            i += 3;
                            break;
                        }

                        i++;
                    }

                    continue;
                }

                if (i + 3 < len && chars[i + 1] == '!' && chars[i + 2] == '-' && chars[i + 3] == '-')
                {
                    chars[i] = ' ';
                    chars[i + 1] = ' ';
                    chars[i + 2] = ' ';
                    chars[i + 3] = ' ';
                    i += 4;

                    while (i < len)
                    {
                        if (chars[i] == '-' && i + 2 < len && chars[i + 1] == '-' && chars[i + 2] == '>')
                        {
                            chars[i] = ' ';
                            chars[i + 1] = ' ';
                            chars[i + 2] = ' ';
                            i += 3;
                            break;
                        }

                        if (chars[i] != '\n' && chars[i] != '\r')
                        {
                            chars[i] = ' ';
                        }

                        i++;
                    }

                    continue;
                }
            }

            i++;
        }

        return new string(chars);
    }

    private static string StripCStyleCommentsPreservingLines(string source, bool jsonStringsOnly)
    {
        var chars = source.ToCharArray();
        var len = chars.Length;
        var i = 0;

        while (i < len)
        {
            var c = chars[i];

            // 1. C# raw string literal """ ... """
            if (!jsonStringsOnly && c == '"' && i + 2 < len && chars[i + 1] == '"' && chars[i + 2] == '"')
            {
                var quoteCount = 3;
                while (i + quoteCount < len && chars[i + quoteCount] == '"')
                {
                    quoteCount++;
                }

                i += quoteCount;
                while (i < len)
                {
                    if (chars[i] == '"')
                    {
                        var closeCount = 1;
                        while (i + closeCount < len && chars[i + closeCount] == '"')
                        {
                            closeCount++;
                        }

                        i += closeCount;
                        if (closeCount >= quoteCount)
                        {
                            break;
                        }

                        continue;
                    }

                    i++;
                }

                continue;
            }

            // 2. C# verbatim / interpolated-verbatim string literal @"..." or @$"..." ("" escapes ")
            if (!jsonStringsOnly
                && c == '@'
                && ((i + 1 < len && chars[i + 1] == '"')
                    || (i + 2 < len && chars[i + 1] == '$' && chars[i + 2] == '"')))
            {
                i += chars[i + 1] == '$' ? 3 : 2;
                while (i < len)
                {
                    if (chars[i] == '"')
                    {
                        if (i + 1 < len && chars[i + 1] == '"')
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                continue;
            }

            // 3. Normal ", ', or ` string literal (\ escapes next char)
            if (c == '"' || (!jsonStringsOnly && c is '\'' or '`'))
            {
                var quote = c;
                i++;
                while (i < len)
                {
                    if (chars[i] == '\\' && i + 1 < len)
                    {
                        i += 2;
                        continue;
                    }

                    if (chars[i] == quote || (quote != '`' && chars[i] == '\n'))
                    {
                        if (chars[i] == quote)
                        {
                            i++;
                        }

                        break;
                    }

                    i++;
                }

                continue;
            }

            // 4. Single-line // comment -> blank out until \r or \n
            if (c == '/' && i + 1 < len && chars[i + 1] == '/')
            {
                while (i < len && chars[i] != '\n' && chars[i] != '\r')
                {
                    chars[i] = ' ';
                    i++;
                }

                continue;
            }

            // 5. Multi-line /* ... */ comment -> blank out everything except \r and \n
            if (c == '/' && i + 1 < len && chars[i + 1] == '*')
            {
                chars[i] = ' ';
                chars[i + 1] = ' ';
                i += 2;
                while (i < len)
                {
                    if (chars[i] == '*' && i + 1 < len && chars[i + 1] == '/')
                    {
                        chars[i] = ' ';
                        chars[i + 1] = ' ';
                        i += 2;
                        break;
                    }

                    if (chars[i] != '\n' && chars[i] != '\r')
                    {
                        chars[i] = ' ';
                    }

                    i++;
                }

                continue;
            }

            i++;
        }

        return new string(chars);
    }
}
