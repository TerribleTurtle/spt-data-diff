using System.Collections.Frozen;
using System.IO.Enumeration;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public sealed record SymbolicReference(
    string Family,
    string Member,
    SourceProvenance Provenance);

public sealed record ModScanResult(
    int ScannedFileCount,
    IReadOnlyDictionary<MongoId, IReadOnlyList<SourceProvenance>> ReferencesById)
{
    public IReadOnlyList<string> ScannedFiles { get; init; } = [];

    public int SkippedDllCount { get; init; }

    public int SkippedGeneratedFileCount { get; init; }

    public IReadOnlySet<MongoId> ModDeclaredIds { get; init; } = FrozenSet<MongoId>.Empty;

    public IReadOnlyDictionary<string, int> SymbolicEnumCounts { get; init; } = FrozenDictionary<string, int>.Empty;

    public IReadOnlyList<string> SymbolicConfigFiles { get; init; } = [];

    public IReadOnlyList<SymbolicReference> SymbolicReferences { get; init; } = [];

    public IReadOnlyDictionary<string, IReadOnlyList<SourceProvenance>> SymbolicConfigProvenance { get; init; } =
        FrozenDictionary<string, IReadOnlyList<SourceProvenance>>.Empty;
}

public static partial class ModDirectoryScanner
{
    private const int MaxRecursionDepth = 128;
    private const int MaxStringNestingDepth = 64;
    private const int MinSymbolicReferenceLength = 10;
    private const string SptConfigNamespace = "SPTarkov.Server.Core.Models.Spt.Config";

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

    private static readonly FrozenSet<string> SymbolicCodeExtensions = new[]
    {
        ".cs",
        ".ts",
        ".mts",
        ".cts",
        ".js",
        ".mjs",
        ".cjs",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> CodeSelfIdPropertyNames = new[]
    {
        "NewId",
        "newId",
        "CustomId",
        "customId",
        "_id",
    }.ToFrozenSet(StringComparer.Ordinal);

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
        var canonicalScanRoots = new List<string>();
        var discoveredFiles = new List<(string CanonicalFile, string Extension)>();
        var csprojFilesByDir = new Dictionary<string, List<string>>(PathComparer);
        var buildPropsByDir = new Dictionary<string, string>(PathComparer);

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
            if (!canonicalScanRoots.Contains(canonicalRoot, PathComparer))
            {
                canonicalScanRoots.Add(canonicalRoot);
            }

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
                discoveredFiles,
                csprojFilesByDir,
                buildPropsByDir);
        }

        var refsById = new SortedDictionary<MongoId, HashSet<(string File, int Line)>>();
        var modDeclaredIds = new HashSet<MongoId>();
        var projectsWithGlobalUsing = new HashSet<string>(PathComparer);
        var symbolicHits = new List<SymbolicHitRecord>();
        var deferredCsConfigCandidates = new List<DeferredCSharpConfigCandidate>();
        var scannedFiles = new List<string>(discoveredFiles.Count);
        var scannedFileCount = 0;
        var skippedGeneratedCount = 0;

        foreach (var (canonicalFile, ext) in discoveredFiles)
        {
            var fileDir = NormalizeDirectoryPath(Path.GetDirectoryName(canonicalFile) ?? canonicalFile);
            var outerScanRoot = ResolveEnclosingScanRoot(fileDir, canonicalScanRoots);
            var projectScopeKey = ResolveOwningProjectScope(fileDir, outerScanRoot, csprojFilesByDir, out var csprojDir);

            if (ScanSingleFile(
                    canonicalFile,
                    ext,
                    fileDir,
                    outerScanRoot,
                    projectScopeKey,
                    csprojDir,
                    refsById,
                    modDeclaredIds,
                    projectsWithGlobalUsing,
                    symbolicHits,
                    deferredCsConfigCandidates))
            {
                scannedFileCount++;
                scannedFiles.Add(canonicalFile);
            }
            else
            {
                skippedGeneratedCount++;
            }
        }

        if (deferredCsConfigCandidates.Count > 0)
        {
            var projectUsingCache = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var candidate in deferredCsConfigCandidates)
            {
                var cacheKey = candidate.CsprojDir is not null
                    ? candidate.ProjectScopeKey
                    : $"{candidate.FileDir}|{candidate.OuterScanRoot}";
                if (!projectUsingCache.TryGetValue(cacheKey, out var hasProjectUsing))
                {
                    hasProjectUsing = EvaluateProjectSptConfigUsing(
                        candidate.ProjectScopeKey,
                        candidate.CsprojDir,
                        candidate.FileDir,
                        candidate.OuterScanRoot,
                        projectsWithGlobalUsing,
                        csprojFilesByDir,
                        buildPropsByDir);
                    projectUsingCache[cacheKey] = hasProjectUsing;
                }

                if (hasProjectUsing)
                {
                    symbolicHits.Add(new SymbolicHitRecord(
                        candidate.FilePath,
                        candidate.Line,
                        candidate.Offset,
                        "SptConfig",
                        candidate.TypeName,
                        candidate.ConfigFile));
                }
            }
        }

        var symbolicEnumCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var symbolicConfigFiles = new SortedSet<string>(StringComparer.Ordinal);
        var symbolicConfigProvenance = new SortedDictionary<string, HashSet<(string File, int Line)>>(StringComparer.Ordinal);
        var orderedSymbolicRefs = new List<SymbolicReference>(symbolicHits.Count);

        foreach (var hit in symbolicHits
            .OrderBy(static h => h.FilePath, StringComparer.Ordinal)
            .ThenBy(static h => h.Line)
            .ThenBy(static h => h.Offset))
        {
            symbolicEnumCounts[hit.Family] = symbolicEnumCounts.TryGetValue(hit.Family, out var existing)
                ? existing + 1
                : 1;
            orderedSymbolicRefs.Add(new SymbolicReference(hit.Family, hit.Member, new SourceProvenance(hit.FilePath, hit.Line)));

            if (hit.ConfigFile is { Length: > 0 } cfgFile)
            {
                symbolicConfigFiles.Add(cfgFile);
                if (!symbolicConfigProvenance.TryGetValue(cfgFile, out var provSet))
                {
                    provSet = [];
                    symbolicConfigProvenance[cfgFile] = provSet;
                }

                provSet.Add((hit.FilePath, hit.Line));
            }
        }

        scannedFiles.Sort(StringComparer.Ordinal);

        var frozenRefs = new SortedDictionary<MongoId, IReadOnlyList<SourceProvenance>>();
        foreach (var (id, locations) in refsById)
        {
            frozenRefs[id] = locations
                .OrderBy(static x => x.File, StringComparer.Ordinal)
                .ThenBy(static x => x.Line)
                .Select(static x => new SourceProvenance(x.File, x.Line))
                .ToArray();
        }

        var frozenConfigProv = new SortedDictionary<string, IReadOnlyList<SourceProvenance>>(StringComparer.Ordinal);
        foreach (var (cfgFile, locations) in symbolicConfigProvenance)
        {
            frozenConfigProv[cfgFile] = locations
                .OrderBy(static x => x.File, StringComparer.Ordinal)
                .ThenBy(static x => x.Line)
                .Select(static x => new SourceProvenance(x.File, x.Line))
                .ToArray();
        }

        return new ModScanResult(scannedFileCount, frozenRefs)
        {
            ScannedFiles = scannedFiles,
            SkippedDllCount = visitedDlls.Count,
            SkippedGeneratedFileCount = skippedGeneratedCount,
            ModDeclaredIds = modDeclaredIds.Count > 0 ? modDeclaredIds.ToFrozenSet() : FrozenSet<MongoId>.Empty,
            SymbolicEnumCounts = symbolicEnumCounts,
            SymbolicConfigFiles = [.. symbolicConfigFiles],
            SymbolicReferences = orderedSymbolicRefs,
            SymbolicConfigProvenance = frozenConfigProv,
        };
    }

    private readonly record struct SymbolicHitRecord(
        string FilePath,
        int Line,
        int Offset,
        string Family,
        string Member,
        string? ConfigFile);

    private readonly record struct DeferredCSharpConfigCandidate(
        string FilePath,
        int Offset,
        int Line,
        string TypeName,
        string ConfigFile,
        string ProjectScopeKey,
        string? CsprojDir,
        string FileDir,
        string OuterScanRoot);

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

    private static string ResolveEnclosingScanRoot(string fileDir, List<string> canonicalScanRoots)
    {
        string? bestRoot = null;
        foreach (var root in canonicalScanRoots)
        {
            if (IsSameOrDescendantDirectory(fileDir, root)
                && (bestRoot is null || root.Length < bestRoot.Length))
            {
                bestRoot = root;
            }
        }

        return bestRoot ?? fileDir;
    }

    private static string ResolveOwningProjectScope(
        string fileDir,
        string outerScanRoot,
        Dictionary<string, List<string>> csprojFilesByDir,
        out string? csprojDir)
    {
        var cur = fileDir;
        while (!string.IsNullOrEmpty(cur) && IsSameOrDescendantDirectory(cur, outerScanRoot))
        {
            if (csprojFilesByDir.ContainsKey(cur))
            {
                csprojDir = cur;
                return cur;
            }

            if (PathComparer.Equals(cur, outerScanRoot))
            {
                break;
            }

            var parent = Path.GetDirectoryName(cur);
            if (string.IsNullOrEmpty(parent))
            {
                break;
            }

            cur = NormalizeDirectoryPath(parent);
        }

        csprojDir = null;
        return outerScanRoot;
    }

    private static bool IsSameOrDescendantDirectory(string candidateDir, string ancestorDir)
    {
        if (PathComparer.Equals(candidateDir, ancestorDir))
        {
            return true;
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var prefix = ancestorDir.EndsWith(Path.DirectorySeparatorChar)
            ? ancestorDir
            : ancestorDir + Path.DirectorySeparatorChar;
        return candidateDir.StartsWith(prefix, comparison);
    }

    private static bool EvaluateProjectSptConfigUsing(
        string projectScopeKey,
        string? csprojDir,
        string fileDir,
        string outerScanRoot,
        HashSet<string> projectsWithGlobalUsing,
        Dictionary<string, List<string>> csprojFilesByDir,
        Dictionary<string, string> buildPropsByDir)
    {
        if (projectsWithGlobalUsing.Contains(projectScopeKey))
        {
            return true;
        }

        var propsChain = new Stack<string>();
        var probe = csprojDir ?? fileDir;
        while (!string.IsNullOrEmpty(probe) && IsSameOrDescendantDirectory(probe, outerScanRoot))
        {
            if (buildPropsByDir.TryGetValue(probe, out var propsFile))
            {
                propsChain.Push(propsFile);
                if (!FileContainsMsBuildImport(propsFile))
                {
                    break;
                }
            }

            if (PathComparer.Equals(probe, outerScanRoot))
            {
                break;
            }

            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent))
            {
                break;
            }

            probe = NormalizeDirectoryPath(parent);
        }

        var baseIncluded = false;
        while (propsChain.Count > 0)
        {
            ApplyMsBuildSptConfigUsing(propsChain.Pop(), ref baseIncluded);
        }

        if (csprojDir is not null && csprojFilesByDir.TryGetValue(csprojDir, out var csprojPaths))
        {
            foreach (var csprojPath in csprojPaths)
            {
                var projectIncluded = baseIncluded;
                ApplyMsBuildSptConfigUsing(csprojPath, ref projectIncluded);
                if (projectIncluded)
                {
                    return true;
                }
            }

            return false;
        }

        return baseIncluded;
    }

    private static bool FileContainsMsBuildImport(string xmlFilePath)
    {
        try
        {
            var raw = File.ReadAllText(xmlFilePath, Encoding.UTF8);
            return raw.Contains("<Import", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ApplyMsBuildSptConfigUsing(string xmlFilePath, ref bool isIncluded)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var stream = File.OpenRead(xmlFilePath);
            using var reader = XmlReader.Create(stream, settings);
            var doc = XDocument.Load(reader, LoadOptions.None);

            foreach (var el in doc.Descendants())
            {
                if (!string.Equals(el.Name.LocalName, "Using", StringComparison.Ordinal))
                {
                    continue;
                }

                var alias = (string?)el.Attribute("Alias")
                    ?? el.Elements().FirstOrDefault(static c => string.Equals(c.Name.LocalName, "Alias", StringComparison.Ordinal))?.Value;
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    continue;
                }

                if (ContainsSemicolonItem((string?)el.Attribute("Include"), SptConfigNamespace))
                {
                    isIncluded = true;
                }

                if (ContainsSemicolonItem((string?)el.Attribute("Remove"), SptConfigNamespace))
                {
                    isIncluded = false;
                }
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // Ignore malformed or unreadable MSBuild project fragments without failing mod directory scans.
        }
    }

    private static bool ContainsSemicolonItem(string? rawList, string expectedItem)
    {
        if (string.IsNullOrWhiteSpace(rawList))
        {
            return false;
        }

        foreach (var segment in rawList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(segment, expectedItem, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ScanSingleFile(
        string fullFilePath,
        string extension,
        string fileDir,
        string outerScanRoot,
        string projectScopeKey,
        string? csprojDir,
        SortedDictionary<MongoId, HashSet<(string File, int Line)>> refsById,
        HashSet<MongoId> modDeclaredIds,
        HashSet<string> projectsWithGlobalUsing,
        List<SymbolicHitRecord> symbolicHits,
        List<DeferredCSharpConfigCandidate> deferredCsConfigCandidates)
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
            var isCSharp = string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase);
            var codeOnly = BlankStringLiteralsPreservingLines(stripped, isCSharp);
            CollectSymbolicReferences(
                fullFilePath,
                isCSharp,
                codeOnly,
                fileDir,
                outerScanRoot,
                projectScopeKey,
                csprojDir,
                projectsWithGlobalUsing,
                symbolicHits,
                deferredCsConfigCandidates);
            CollectCodeModDeclaredIds(stripped, codeOnly, isCSharp, modDeclaredIds);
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

    private static void CollectSymbolicReferences(
        string fullFilePath,
        bool isCSharp,
        string codeOnly,
        string fileDir,
        string outerScanRoot,
        string projectScopeKey,
        string? csprojDir,
        HashSet<string> projectsWithGlobalUsing,
        List<SymbolicHitRecord> symbolicHits,
        List<DeferredCSharpConfigCandidate> deferredCsConfigCandidates)
    {
        var line = 1;
        var cursor = 0;
        foreach (Match match in SymbolicEnumCandidateRegex().Matches(codeOnly))
        {
            AdvanceLineCursor(codeOnly, ref cursor, match.Index, ref line);

            var family = match.Groups[1].Value;
            var member = match.Groups[2].Value;
            if (!IsUpperSnakeCase(member))
            {
                if (!isCSharp
                    || !string.Equals(family, "HideoutAreas", StringComparison.Ordinal)
                    || !SymbolicSnapshotResolver.TryMapHideoutAreaType(member, out _)
                    || !HasValidCSharpHideoutAreasContext(codeOnly, match.Index, match.Index + match.Length))
                {
                    continue;
                }
            }

            var cfgFile = string.Equals(family, "ConfigTypes", StringComparison.Ordinal)
                ? SymbolicSnapshotResolver.MapConfigTypeFileName(member)
                : null;
            symbolicHits.Add(new SymbolicHitRecord(fullFilePath, line, match.Index, family, member, cfgFile));
        }

        if (isCSharp)
        {
            var hasFileSptConfigUsing = CSharpSptConfigUsingRegex().IsMatch(codeOnly);
            if (CSharpGlobalSptConfigUsingRegex().IsMatch(codeOnly))
            {
                projectsWithGlobalUsing.Add(projectScopeKey);
            }

            var cfgLine = 1;
            var cfgCursor = 0;
            foreach (Match match in CSharpConfigTokenRegex().Matches(codeOnly))
            {
                AdvanceLineCursor(codeOnly, ref cfgCursor, match.Index, ref cfgLine);

                var typeName = match.Groups[1].Value;
                if (!SymbolicSnapshotResolver.TryMapCSharpConfigTypeFileName(typeName, out var cfgFile))
                {
                    continue;
                }

                var matchEnd = match.Index + match.Length;
                if (IsFullyQualifiedSptConfigPrefix(codeOnly, match.Index))
                {
                    symbolicHits.Add(new SymbolicHitRecord(fullFilePath, cfgLine, match.Index, "SptConfig", typeName, cfgFile));
                    continue;
                }

                if (IsValidUnqualifiedSptConfigReference(codeOnly, match.Index)
                    && IsCSharpTypeUsageContext(codeOnly, match.Index, matchEnd))
                {
                    if (hasFileSptConfigUsing)
                    {
                        symbolicHits.Add(new SymbolicHitRecord(fullFilePath, cfgLine, match.Index, "SptConfig", typeName, cfgFile));
                    }
                    else
                    {
                        deferredCsConfigCandidates.Add(new DeferredCSharpConfigCandidate(
                            fullFilePath,
                            match.Index,
                            cfgLine,
                            typeName,
                            cfgFile,
                            projectScopeKey,
                            csprojDir,
                            fileDir,
                            outerScanRoot));
                    }
                }
            }
        }
    }

    private static void CollectCodeModDeclaredIds(
        string stripped,
        string codeOnly,
        bool isCSharp,
        HashSet<MongoId> modDeclaredIds)
    {
        var len = codeOnly.Length;
        for (var i = 0; i < len; i++)
        {
            var op = codeOnly[i];
            if (op == '=')
            {
                if ((i > 0 && codeOnly[i - 1] is '=' or '!' or '<' or '>')
                    || (i + 1 < len && codeOnly[i + 1] is '=' or '>'))
                {
                    continue;
                }

                var lhsEnd = SkipBackwardWhitespace(codeOnly, i - 1);
                if (lhsEnd < 0)
                {
                    continue;
                }

                if (isCSharp && codeOnly[lhsEnd] == '}')
                {
                    lhsEnd = SkipBackwardCSharpPropertyAccessors(codeOnly, lhsEnd);
                }
                else if (!isCSharp && IsWordBoundaryBlocker(codeOnly[lhsEnd]))
                {
                    var maybeIdent = ReadBackwardIdentifier(codeOnly, lhsEnd);
                    if (!CodeSelfIdPropertyNames.Contains(maybeIdent))
                    {
                        var beforeType = SkipBackwardWhitespace(codeOnly, lhsEnd - maybeIdent.Length);
                        if (beforeType >= 0
                            && codeOnly[beforeType] == ':'
                            && (beforeType == 0 || codeOnly[beforeType - 1] != ':'))
                        {
                            var beforeColon = SkipBackwardWhitespace(codeOnly, beforeType - 1);
                            if (beforeColon >= 0 && codeOnly[beforeColon] == '?')
                            {
                                beforeColon = SkipBackwardWhitespace(codeOnly, beforeColon - 1);
                            }

                            lhsEnd = beforeColon;
                        }
                    }
                }

                if (lhsEnd < 0 || !IsWordBoundaryBlocker(codeOnly[lhsEnd]))
                {
                    continue;
                }

                var ident = ReadBackwardIdentifier(codeOnly, lhsEnd);
                if (!CodeSelfIdPropertyNames.Contains(ident))
                {
                    continue;
                }

                var beforeIdent = SkipBackwardWhitespace(codeOnly, lhsEnd - ident.Length);
                if (beforeIdent >= 0 && codeOnly[beforeIdent] == '?')
                {
                    continue;
                }

                if (TryReadCodeSelfIdInitializerValue(stripped, codeOnly, i + 1, isCSharp, out var assignedId))
                {
                    modDeclaredIds.Add(assignedId);
                }
            }
            else if (op == ':')
            {
                if ((i > 0 && codeOnly[i - 1] == ':') || (i + 1 < len && codeOnly[i + 1] == ':'))
                {
                    continue;
                }

                var keyEnd = SkipBackwardWhitespace(stripped, i - 1);
                if (keyEnd < 0)
                {
                    continue;
                }

                var validKeyContext = false;
                if (IsWordBoundaryBlocker(codeOnly[keyEnd]))
                {
                    var ident = ReadBackwardIdentifier(codeOnly, keyEnd);
                    if (CodeSelfIdPropertyNames.Contains(ident))
                    {
                        var prevPunct = SkipBackwardWhitespace(codeOnly, keyEnd - ident.Length);
                        validKeyContext = prevPunct >= 0 && codeOnly[prevPunct] is '{' or ',' or '(';
                    }
                }
                else if (!isCSharp && stripped[keyEnd] is '"' or '\'')
                {
                    var quote = stripped[keyEnd];
                    var openQuote = keyEnd - 1;
                    while (openQuote >= 0 && stripped[openQuote] != quote && stripped[openQuote] is not ('\r' or '\n' or '\\'))
                    {
                        openQuote--;
                    }

                    if (openQuote >= 0 && stripped[openQuote] == quote)
                    {
                        var quotedName = stripped[(openQuote + 1)..keyEnd];
                        if (CodeSelfIdPropertyNames.Contains(quotedName))
                        {
                            var prevPunct = SkipBackwardWhitespace(codeOnly, openQuote - 1);
                            validKeyContext = prevPunct >= 0 && codeOnly[prevPunct] is '{' or ',';
                        }
                    }
                }

                if (validKeyContext
                    && TryReadCodeSelfIdInitializerValue(stripped, codeOnly, i + 1, isCSharp, out var propId))
                {
                    modDeclaredIds.Add(propId);
                }
            }
        }
    }

    private static int SkipBackwardCSharpPropertyAccessors(string codeOnly, int closeBraceIndex)
    {
        var k = closeBraceIndex - 1;
        while (k >= 0 && codeOnly[k] != '{')
        {
            if (codeOnly[k] is '}' or '(' or ')' or '=' or ':')
            {
                return closeBraceIndex;
            }

            k--;
        }

        if (k < 0)
        {
            return closeBraceIndex;
        }

        var body = codeOnly[(k + 1)..closeBraceIndex];
        foreach (var token in body.Split([';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token is not ("get" or "set" or "init" or "private" or "protected" or "internal"))
            {
                return closeBraceIndex;
            }
        }

        return SkipBackwardWhitespace(codeOnly, k - 1);
    }

    private static bool TryReadCodeSelfIdInitializerValue(
        string stripped,
        string codeOnly,
        int afterOpIndex,
        bool isCSharp,
        out MongoId id)
    {
        id = default;
        var valStart = SkipForwardWhitespace(stripped, afterOpIndex);
        if (valStart >= stripped.Length)
        {
            return false;
        }

        int afterValue;
        if (TryReadExactMongoIdStringLiteral(stripped, valStart, isCSharp, out id, out afterValue))
        {
            var post = SkipForwardWhitespace(codeOnly, afterValue);
            return post >= codeOnly.Length || codeOnly[post] is not ('=' or '!' or '+' or '?');
        }

        if ((valStart == 0 || !IsWordBoundaryBlocker(codeOnly[valStart - 1]))
            && string.Equals(ReadForwardIdentifier(codeOnly, valStart), "new", StringComparison.Ordinal))
        {
            var p = SkipForwardWhitespace(codeOnly, valStart + 3);
            if (isCSharp && p + 8 <= codeOnly.Length && codeOnly.AsSpan(p, 8).Equals("global::", StringComparison.Ordinal))
            {
                p = SkipForwardWhitespace(codeOnly, p + 8);
            }

            var sawTypeSegment = false;
            var lastSegment = string.Empty;
            while (p < codeOnly.Length && IsIdentifierStart(codeOnly[p]))
            {
                lastSegment = ReadForwardIdentifier(codeOnly, p);
                sawTypeSegment = true;
                p = SkipForwardWhitespace(codeOnly, p + lastSegment.Length);
                if (p < codeOnly.Length && codeOnly[p] == '.')
                {
                    p = SkipForwardWhitespace(codeOnly, p + 1);
                    continue;
                }

                break;
            }

            if (sawTypeSegment
                ? !string.Equals(lastSegment, "MongoId", StringComparison.Ordinal)
                : !isCSharp)
            {
                return false;
            }

            if (p >= codeOnly.Length || codeOnly[p] != '(')
            {
                return false;
            }

            var argStart = SkipForwardWhitespace(stripped, p + 1);
            if (!TryReadExactMongoIdStringLiteral(stripped, argStart, isCSharp, out id, out var afterArg))
            {
                return false;
            }

            var closeParen = SkipForwardWhitespace(codeOnly, afterArg);
            if (closeParen >= codeOnly.Length || codeOnly[closeParen] != ')')
            {
                return false;
            }

            var post = SkipForwardWhitespace(codeOnly, closeParen + 1);
            return post >= codeOnly.Length || codeOnly[post] is not ('=' or '!' or '+' or '?');
        }

        return false;
    }

    private static bool TryReadExactMongoIdStringLiteral(
        string stripped,
        int startIndex,
        bool isCSharp,
        out MongoId id,
        out int afterLiteralIndex)
    {
        id = default;
        afterLiteralIndex = startIndex;
        if (startIndex >= stripped.Length)
        {
            return false;
        }

        char closeQuote;
        int contentStart;
        var isVerbatim = false;
        var ch = stripped[startIndex];
        if (ch == '"')
        {
            closeQuote = '"';
            contentStart = startIndex + 1;
        }
        else if (isCSharp && ch == '@' && startIndex + 1 < stripped.Length && stripped[startIndex + 1] == '"')
        {
            closeQuote = '"';
            contentStart = startIndex + 2;
            isVerbatim = true;
        }
        else if (!isCSharp && ch is '\'' or '`')
        {
            closeQuote = ch;
            contentStart = startIndex + 1;
        }
        else
        {
            return false;
        }

        if (contentStart + MongoId.HexLength >= stripped.Length
            || stripped[contentStart + MongoId.HexLength] != closeQuote)
        {
            return false;
        }

        if (isVerbatim
            && contentStart + MongoId.HexLength + 1 < stripped.Length
            && stripped[contentStart + MongoId.HexLength + 1] == '"')
        {
            return false;
        }

        var hexSpan = stripped.AsSpan(contentStart, MongoId.HexLength);
        foreach (var hexChar in hexSpan)
        {
            if (!char.IsAsciiHexDigit(hexChar))
            {
                return false;
            }
        }

        if (!MongoId.TryParse(hexSpan, out id))
        {
            return false;
        }

        afterLiteralIndex = contentStart + MongoId.HexLength + 1;
        return true;
    }

    private static void AdvanceLineCursor(string source, ref int cursor, int targetIndex, ref int line)
    {
        for (var k = cursor; k < targetIndex; k++)
        {
            if (source[k] == '\n')
            {
                line++;
            }
        }

        cursor = targetIndex;
    }

    private static bool IsUpperSnakeCase(string token)
    {
        if (token.Length < 2 || token[0] is < 'A' or > 'Z')
        {
            return false;
        }

        foreach (var ch in token)
        {
            if (ch is not ((>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly FrozenSet<string> CSharpPostExpressionKeywords = new[]
    {
        "is",
        "as",
        "in",
        "switch",
        "with",
        "and",
        "or",
        "when",
        "where",
        "select",
        "group",
        "into",
        "orderby",
        "join",
        "let",
        "equals",
        "by",
        "on",
        "from",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static bool HasValidCSharpHideoutAreasContext(string source, int matchIndex, int matchEnd)
    {
        var nextNonWs = SkipForwardWhitespace(source, matchEnd);
        if (nextNonWs < source.Length
            && source[nextNonWs] == '='
            && (nextNonWs + 1 >= source.Length || source[nextNonWs + 1] is not ('=' or '>')))
        {
            return false;
        }

        var idx = SkipBackwardWhitespace(source, matchIndex - 1);
        if (idx < 0 || source[idx] != '.')
        {
            return true;
        }

        var prevToken = ReadBackwardIdentifier(source, SkipBackwardWhitespace(source, idx - 1));
        return prevToken is "Hideout" or "Enums";
    }

    private static bool IsFullyQualifiedSptConfigPrefix(string source, int matchIndex)
    {
        const string NamespacePrefix = "SPTarkov.Server.Core.Models.Spt.Config.";
        if (matchIndex < NamespacePrefix.Length)
        {
            return false;
        }

        var spanStart = matchIndex - NamespacePrefix.Length;
        if (!source.AsSpan(spanStart, NamespacePrefix.Length).Equals(NamespacePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        return spanStart == 0 || !IsWordBoundaryBlocker(source[spanStart - 1]);
    }

    private static bool IsValidUnqualifiedSptConfigReference(string source, int matchIndex)
    {
        var prevNonWs = SkipBackwardWhitespace(source, matchIndex - 1);
        if (prevNonWs < 0)
        {
            return true;
        }

        if (source[prevNonWs] == '.')
        {
            return false;
        }

        var prevKeyword = ReadBackwardIdentifier(source, prevNonWs);
        return prevKeyword is not ("class" or "record" or "struct" or "interface" or "enum");
    }

    private static bool IsCSharpTypeUsageContext(string source, int matchIndex, int matchEnd)
    {
        var prevNonWs = SkipBackwardWhitespace(source, matchIndex - 1);
        var nextNonWs = SkipForwardWhitespace(source, matchEnd);

        // Optional nullable '?' or array '[]' suffix on a type reference (e.g. BtrDeliveryConfig? ExplicitBtr, BotConfig[] configs)
        var afterTypeSuffix = nextNonWs;
        if (afterTypeSuffix < source.Length && source[afterTypeSuffix] == '?')
        {
            afterTypeSuffix = SkipForwardWhitespace(source, afterTypeSuffix + 1);
        }

        while (afterTypeSuffix < source.Length && source[afterTypeSuffix] == '[')
        {
            var closeBracket = SkipForwardWhitespace(source, afterTypeSuffix + 1);
            if (closeBracket >= source.Length || source[closeBracket] != ']')
            {
                break;
            }

            afterTypeSuffix = SkipForwardWhitespace(source, closeBracket + 1);
        }

        // 1. Followed by variable, parameter, field, property, or method identifier: RagfairConfig ragfairConfig
        // Reject C# binary/query keywords that can follow an expression (e.g. "if (TraderConfig is not null)").
        if (afterTypeSuffix < source.Length && IsIdentifierStart(source[afterTypeSuffix]))
        {
            var nextIdent = ReadForwardIdentifier(source, afterTypeSuffix);
            if (!CSharpPostExpressionKeywords.Contains(nextIdent))
            {
                return true;
            }
        }

        // 2. Generic type argument: GetConfig<RagfairConfig>() or Dictionary<string, RagfairConfig?>
        if (prevNonWs >= 0
            && source[prevNonWs] is '<' or ','
            && afterTypeSuffix < source.Length
            && source[afterTypeSuffix] is '>' or ',')
        {
            return true;
        }

        // 3. Parenthesized type expression: typeof(RagfairConfig), nameof(RagfairConfig), or (RagfairConfig)value
        if (prevNonWs >= 0
            && source[prevNonWs] == '('
            && afterTypeSuffix < source.Length
            && source[afterTypeSuffix] == ')')
        {
            return true;
        }

        // 4. Keyword or base-type context: new RagfairConfig(...), obj is RagfairConfig, obj as RagfairConfig, : RagfairConfig
        if (prevNonWs >= 0)
        {
            if (source[prevNonWs] == ':')
            {
                return true;
            }

            var prevWord = ReadBackwardIdentifier(source, prevNonWs);
            if (prevWord is "new" or "is" or "as")
            {
                return true;
            }
        }

        return false;
    }

    private static int SkipForwardWhitespace(string source, int startIndex)
    {
        var i = startIndex;
        while (i < source.Length && char.IsWhiteSpace(source[i]))
        {
            i++;
        }

        return i;
    }

    private static bool IsIdentifierStart(char ch) =>
        char.IsAsciiLetter(ch) || ch is '_' or '@';

    private static int SkipBackwardWhitespace(string source, int startIndex)
    {
        var i = startIndex;
        while (i >= 0 && char.IsWhiteSpace(source[i]))
        {
            i--;
        }

        return i;
    }

    private static string ReadBackwardIdentifier(string source, int endIndex)
    {
        if (endIndex < 0 || !IsWordBoundaryBlocker(source[endIndex]))
        {
            return string.Empty;
        }

        var start = endIndex;
        while (start > 0 && IsWordBoundaryBlocker(source[start - 1]))
        {
            start--;
        }

        return source[start..(endIndex + 1)];
    }

    private static string ReadForwardIdentifier(string source, int startIndex)
    {
        if (startIndex >= source.Length || !IsIdentifierStart(source[startIndex]))
        {
            return string.Empty;
        }

        var end = startIndex + 1;
        while (end < source.Length && IsWordBoundaryBlocker(source[end]))
        {
            end++;
        }

        return source[startIndex..end];
    }

    private static string BlankStringLiteralsPreservingLines(string commentStrippedSource, bool isCSharp)
    {
        var chars = commentStrippedSource.ToCharArray();
        var i = 0;
        BlankStringsInCode(chars, ref i, stopAtClosingBrace: false, isCSharp, depth: 0);
        return new string(chars);
    }

    private static void BlankStringsInCode(
        char[] chars,
        ref int i,
        bool stopAtClosingBrace,
        bool isCSharp,
        int depth)
    {
        var len = chars.Length;
        var braceDepth = stopAtClosingBrace ? 1 : 0;

        while (i < len)
        {
            var c = chars[i];
            if (stopAtClosingBrace)
            {
                if (c == '{')
                {
                    braceDepth++;
                    i++;
                    continue;
                }

                if (c == '}')
                {
                    braceDepth--;
                    i++;
                    if (braceDepth == 0)
                    {
                        return;
                    }

                    continue;
                }
            }

            if (isCSharp)
            {
                // 1. C# raw string literal """ ... """ or interpolated $$$""" ... """
                if (c == '"' && i + 2 < len && chars[i + 1] == '"' && chars[i + 2] == '"')
                {
                    var dollarCount = CountPrecedingDollars(chars, i);
                    var quoteCount = 3;
                    while (i + quoteCount < len && chars[i + quoteCount] == '"')
                    {
                        quoteCount++;
                    }

                    if (dollarCount == 0)
                    {
                        var start = i;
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

                        BlankRangePreservingLines(chars, start, i);
                    }
                    else
                    {
                        BlankRangePreservingLines(chars, i - dollarCount, i + quoteCount);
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

                                BlankRangePreservingLines(chars, i, i + closeCount);
                                i += closeCount;
                                if (closeCount >= quoteCount)
                                {
                                    break;
                                }

                                continue;
                            }

                            if (chars[i] == '{')
                            {
                                var openBraces = 1;
                                while (i + openBraces < len && chars[i + openBraces] == '{')
                                {
                                    openBraces++;
                                }

                                if (openBraces >= dollarCount && depth < MaxStringNestingDepth)
                                {
                                    // Blank literal prefix braces + extra hole braces, leaving one '{' boundary for the hole
                                    BlankRangePreservingLines(chars, i, i + openBraces - 1);
                                    i += openBraces;
                                    BlankStringsInCode(chars, ref i, stopAtClosingBrace: true, isCSharp: true, depth + 1);
                                    var extraClose = dollarCount - 1;
                                    while (extraClose > 0 && i < len && chars[i] == '}')
                                    {
                                        BlankCharPreservingNewline(chars, i);
                                        i++;
                                        extraClose--;
                                    }

                                    continue;
                                }

                                BlankRangePreservingLines(chars, i, i + openBraces);
                                i += openBraces;
                                continue;
                            }

                            BlankCharPreservingNewline(chars, i);
                            i++;
                        }
                    }

                    continue;
                }

                // 2. C# verbatim @"..." or interpolated-verbatim @$"..." / $@"..."
                if (c == '@'
                    && ((i + 1 < len && chars[i + 1] == '"')
                        || (i + 2 < len && chars[i + 1] == '$' && chars[i + 2] == '"')))
                {
                    var hasTrailingDollar = chars[i + 1] == '$';
                    var hasLeadingDollar = i > 0 && chars[i - 1] == '$';
                    var isInterpolated = hasTrailingDollar || hasLeadingDollar;
                    var prefixStart = hasLeadingDollar ? i - 1 : i;
                    var bodyStart = i + (hasTrailingDollar ? 3 : 2);

                    if (!isInterpolated)
                    {
                        i = bodyStart;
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

                        BlankRangePreservingLines(chars, prefixStart, i);
                    }
                    else
                    {
                        BlankRangePreservingLines(chars, prefixStart, bodyStart);
                        i = bodyStart;
                        while (i < len)
                        {
                            if (chars[i] == '"')
                            {
                                if (i + 1 < len && chars[i + 1] == '"')
                                {
                                    chars[i] = ' ';
                                    chars[i + 1] = ' ';
                                    i += 2;
                                    continue;
                                }

                                chars[i] = ' ';
                                i++;
                                break;
                            }

                            if (chars[i] == '{')
                            {
                                if (i + 1 < len && chars[i + 1] == '{')
                                {
                                    chars[i] = ' ';
                                    chars[i + 1] = ' ';
                                    i += 2;
                                    continue;
                                }

                                i++;
                                if (depth < MaxStringNestingDepth)
                                {
                                    BlankStringsInCode(chars, ref i, stopAtClosingBrace: true, isCSharp: true, depth + 1);
                                }

                                continue;
                            }

                            BlankCharPreservingNewline(chars, i);
                            i++;
                        }
                    }

                    continue;
                }

                // 3. C# regular "...", char '...', or interpolated $"..."
                if (c is '"' or '\'')
                {
                    var isInterpolated = c == '"' && i > 0 && chars[i - 1] == '$';
                    var quote = c;
                    if (!isInterpolated)
                    {
                        var start = i;
                        i++;
                        while (i < len)
                        {
                            if (chars[i] == '\\' && i + 1 < len)
                            {
                                i += 2;
                                continue;
                            }

                            if (chars[i] == quote || chars[i] == '\n')
                            {
                                if (chars[i] == quote)
                                {
                                    i++;
                                }

                                break;
                            }

                            i++;
                        }

                        BlankRangePreservingLines(chars, start, i);
                    }
                    else
                    {
                        chars[i - 1] = ' ';
                        chars[i] = ' ';
                        i++;
                        while (i < len)
                        {
                            if (chars[i] == '\\' && i + 1 < len)
                            {
                                BlankCharPreservingNewline(chars, i);
                                BlankCharPreservingNewline(chars, i + 1);
                                i += 2;
                                continue;
                            }

                            if (chars[i] == '{')
                            {
                                if (i + 1 < len && chars[i + 1] == '{')
                                {
                                    chars[i] = ' ';
                                    chars[i + 1] = ' ';
                                    i += 2;
                                    continue;
                                }

                                i++;
                                if (depth < MaxStringNestingDepth)
                                {
                                    BlankStringsInCode(chars, ref i, stopAtClosingBrace: true, isCSharp: true, depth + 1);
                                }

                                continue;
                            }

                            if (chars[i] == '"' || chars[i] == '\n')
                            {
                                if (chars[i] == '"')
                                {
                                    chars[i] = ' ';
                                    i++;
                                }

                                break;
                            }

                            BlankCharPreservingNewline(chars, i);
                            i++;
                        }
                    }

                    continue;
                }
            }
            else
            {
                // 1. JS / TS plain "..." or '...' string literal (never interpolated even after '$' identifier char)
                if (c is '"' or '\'')
                {
                    var quote = c;
                    var start = i;
                    i++;
                    while (i < len)
                    {
                        if (chars[i] == '\\' && i + 1 < len)
                        {
                            i += chars[i + 1] == '\r' && i + 2 < len && chars[i + 2] == '\n' ? 3 : 2;
                            continue;
                        }

                        if (chars[i] == quote || chars[i] == '\n' || chars[i] == '\r')
                        {
                            if (chars[i] == quote)
                            {
                                i++;
                            }

                            break;
                        }

                        i++;
                    }

                    BlankRangePreservingLines(chars, start, i);
                    continue;
                }

                // 2. JS / TS template literal `...` with ${...} interpolation holes
                if (c == '`')
                {
                    chars[i] = ' ';
                    i++;
                    while (i < len)
                    {
                        if (chars[i] == '\\' && i + 1 < len)
                        {
                            BlankCharPreservingNewline(chars, i);
                            BlankCharPreservingNewline(chars, i + 1);
                            i += 2;
                            continue;
                        }

                        if (chars[i] == '`')
                        {
                            chars[i] = ' ';
                            i++;
                            break;
                        }

                        if (chars[i] == '$' && i + 1 < len && chars[i + 1] == '{')
                        {
                            chars[i] = ' ';
                            i += 2;
                            if (depth < MaxStringNestingDepth)
                            {
                                BlankStringsInCode(chars, ref i, stopAtClosingBrace: true, isCSharp: false, depth + 1);
                            }

                            continue;
                        }

                        BlankCharPreservingNewline(chars, i);
                        i++;
                    }

                    continue;
                }
            }

            i++;
        }
    }

    private static int CountPrecedingDollars(char[] chars, int quoteIndex)
    {
        var count = 0;
        var k = quoteIndex - 1;
        while (k >= 0 && chars[k] == '$')
        {
            count++;
            k--;
        }

        return count;
    }

    private static void BlankCharPreservingNewline(char[] chars, int index)
    {
        if (chars[index] != '\n' && chars[index] != '\r')
        {
            chars[index] = ' ';
        }
    }

    private static void BlankRangePreservingLines(char[] chars, int start, int endExclusive)
    {
        for (var k = start; k < endExclusive; k++)
        {
            if (chars[k] != '\n' && chars[k] != '\r')
            {
                chars[k] = ' ';
            }
        }
    }

    [GeneratedRegex(@"\b(ItemTpl|BaseClasses|Traders|QuestTpl|HideoutAreas|ConfigTypes)\.([A-Z][A-Za-z0-9_]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolicEnumCandidateRegex();

    [GeneratedRegex(@"(?:^|[;{}])\s*(?:global\s+)?using\s+(?:static\s+)?SPTarkov\.Server\.Core\.Models\.Spt\.Config\s*;", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CSharpSptConfigUsingRegex();

    [GeneratedRegex(@"(?:^|[;{}])\s*global\s+using\s+(?:static\s+)?SPTarkov\.Server\.Core\.Models\.Spt\.Config\s*;", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CSharpGlobalSptConfigUsingRegex();

    [GeneratedRegex(@"\b([A-Z][A-Za-z0-9]*Config)\b", RegexOptions.CultureInvariant)]
    private static partial Regex CSharpConfigTokenRegex();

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

        if (string.Equals(extension, ".cfg", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".ini", StringComparison.OrdinalIgnoreCase))
        {
            return StripLineCommentsPreservingLines(source, allowSemicolon: true);
        }

        if (string.Equals(extension, ".toml", StringComparison.OrdinalIgnoreCase))
        {
            return StripTomlCommentsPreservingLines(source);
        }

        if (string.Equals(extension, ".yml", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".yaml", StringComparison.OrdinalIgnoreCase))
        {
            return StripLineCommentsPreservingLines(source, allowSemicolon: false);
        }

        return StripCStyleCommentsPreservingLines(source, jsonStringsOnly: IsJsonExtension(extension));
    }

    private static string StripTomlCommentsPreservingLines(string source)
    {
        var chars = source.ToCharArray();
        var len = chars.Length;
        var i = 0;

        while (i < len)
        {
            var c = chars[i];

            // 1. Multi-line basic string """ ... """
            if (c == '"' && i + 2 < len && chars[i + 1] == '"' && chars[i + 2] == '"')
            {
                i += 3;
                while (i < len)
                {
                    if (chars[i] == '\\' && i + 1 < len)
                    {
                        i += 2;
                        continue;
                    }

                    if (chars[i] == '"' && i + 2 < len && chars[i + 1] == '"' && chars[i + 2] == '"')
                    {
                        i += 3;
                        while (i < len && chars[i] == '"')
                        {
                            i++;
                        }

                        break;
                    }

                    i++;
                }

                continue;
            }

            // 2. Multi-line literal string ''' ... '''
            if (c == '\'' && i + 2 < len && chars[i + 1] == '\'' && chars[i + 2] == '\'')
            {
                i += 3;
                while (i < len)
                {
                    if (chars[i] == '\'' && i + 2 < len && chars[i + 1] == '\'' && chars[i + 2] == '\'')
                    {
                        i += 3;
                        while (i < len && chars[i] == '\'')
                        {
                            i++;
                        }

                        break;
                    }

                    i++;
                }

                continue;
            }

            // 3. Single-line basic string "..."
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

            // 4. Single-line literal string '...' (no backslash escaping in TOML literal strings)
            if (c == '\'')
            {
                i++;
                while (i < len && chars[i] != '\n' && chars[i] != '\r')
                {
                    if (chars[i] == '\'')
                    {
                        i++;
                        break;
                    }

                    i++;
                }

                continue;
            }

            if (c == '#')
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
