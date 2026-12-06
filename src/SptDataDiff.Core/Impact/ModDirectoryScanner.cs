using System.Collections.Frozen;
using System.IO.Enumeration;
using System.Text;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public sealed record ModScanResult(
    int ScannedFileCount,
    IReadOnlyDictionary<MongoId, IReadOnlyList<SourceProvenance>> ReferencesById);

public static class ModDirectoryScanner
{
    private const int MaxRecursionDepth = 128;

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
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> AlwaysDefaultExcludedDirs = new[]
    {
        "bin",
        "obj",
        "dist",
        "node_modules",
        "schemas",
        "tools",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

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
        var visitedFiles = new HashSet<string>(PathComparer);
        var refsById = new SortedDictionary<MongoId, HashSet<(string File, int Line)>>();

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
                visitedFiles,
                refsById);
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

        return new ModScanResult(visitedFiles.Count, frozenRefs);
    }

    private static void WalkDirectory(
        string scanRoot,
        string currentDir,
        int depth,
        bool includeTests,
        IReadOnlyList<string>? excludeDirsOverride,
        HashSet<string> excludedFiles,
        HashSet<string> visitedDirs,
        HashSet<string> visitedFiles,
        SortedDictionary<MongoId, HashSet<(string File, int Line)>> refsById)
    {
        var files = Directory.EnumerateFiles(currentDir)
            .OrderBy(static f => f, StringComparer.Ordinal);

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file);
            if (!SupportedExtensions.Contains(ext))
            {
                continue;
            }

            var canonicalFile = ResolveCanonicalFilePath(file, parentAlreadyCanonical: true);
            if (canonicalFile is null || excludedFiles.Contains(canonicalFile) || !visitedFiles.Add(canonicalFile))
            {
                continue;
            }

            ScanSingleFile(canonicalFile, refsById);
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
                visitedFiles,
                refsById);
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

    private static void ScanSingleFile(
        string fullFilePath,
        SortedDictionary<MongoId, HashSet<(string File, int Line)>> refsById)
    {
        var rawText = File.ReadAllText(fullFilePath, Encoding.UTF8);
        if (rawText.Length < MongoId.HexLength)
        {
            return;
        }

        var stripped = StripCommentsPreservingLines(rawText);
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
    }

    private static bool IsWordBoundaryBlocker(char ch) =>
        char.IsAsciiLetterOrDigit(ch) || ch == '_';

    private static string StripCommentsPreservingLines(string source)
    {
        var chars = source.ToCharArray();
        var len = chars.Length;
        var i = 0;

        while (i < len)
        {
            var c = chars[i];

            // 1. C# raw string literal """ ... """
            if (c == '"' && i + 2 < len && chars[i + 1] == '"' && chars[i + 2] == '"')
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
            if (c == '@'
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
            if (c is '"' or '\'' or '`')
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
