using System.Collections.Frozen;
using System.Text;
using SptDataDiff.Core.Diffing;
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
    private const int MinSymbolicReferenceLength = 10;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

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

    private static bool IsWordBoundaryBlocker(char ch) =>
        char.IsAsciiLetterOrDigit(ch) || ch == '_';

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
}
