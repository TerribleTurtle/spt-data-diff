using System.Collections.Frozen;
using System.IO.Enumeration;

namespace SptDataDiff.Core.Impact;

public static partial class ModDirectoryScanner
{
    private const int MaxRecursionDepth = 128;

    private static readonly FrozenSet<string> SupportedExtensions = new[]
    {
        ".cs",
        ".json",
        ".jsonc",
        ".ts",
        ".mts",
        ".cts",
        ".js",
        ".mjs",
        ".cjs",
        ".cfg",
        ".yml",
        ".yaml",
        ".xml",
        ".toml",
        ".ini",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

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
        List<(string CanonicalFile, string Extension)> discoveredFiles,
        Dictionary<string, List<string>> csprojFilesByDir,
        Dictionary<string, string> buildPropsByDir)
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

            if (string.Equals(ext, ".csproj", StringComparison.OrdinalIgnoreCase))
            {
                var canonicalCsproj = ResolveCanonicalFilePath(file, parentAlreadyCanonical: true);
                if (canonicalCsproj is not null && !excludedFiles.Contains(canonicalCsproj))
                {
                    if (!csprojFilesByDir.TryGetValue(currentDir, out var csprojList))
                    {
                        csprojList = [];
                        csprojFilesByDir[currentDir] = csprojList;
                    }

                    if (!csprojList.Contains(canonicalCsproj, PathComparer))
                    {
                        csprojList.Add(canonicalCsproj);
                    }
                }

                continue;
            }

            if (string.Equals(Path.GetFileName(file), "Directory.Build.props", StringComparison.OrdinalIgnoreCase))
            {
                var canonicalProps = ResolveCanonicalFilePath(file, parentAlreadyCanonical: true);
                if (canonicalProps is not null && !excludedFiles.Contains(canonicalProps))
                {
                    buildPropsByDir[currentDir] = canonicalProps;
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

            discoveredFiles.Add((canonicalFile, ext));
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
                discoveredFiles,
                csprojFilesByDir,
                buildPropsByDir);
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
        path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase);
}
