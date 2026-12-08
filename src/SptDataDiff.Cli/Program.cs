using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SptDataDiff.Core;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Core.Resolution;
using SptDataDiff.Core.Serialization;

namespace SptDataDiff.Cli;

public static class Program
{
    private const string WatchProfileSchemaUrl =
        "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/watch-profile.v2.schema.json";

    private const int MaxDetectedNarrowedSubDirs = 4;

    private static readonly JsonSerializerOptions RelaxedJsonStringOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly FrozenSet<string> DefaultExcludedInitSubDirs = new[]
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

    private static readonly FrozenSet<string> RootToolingManifestFileNames = new[]
    {
        "package.json",
        "package-lock.json",
        "npm-shrinkwrap.json",
        "tsconfig.json",
        "jsconfig.json",
        "tslint.json",
        "typedoc.json",
        "biome.json",
        "biome.jsonc",
        "renovate.json",
        "global.json",
        "omnisharp.json",
        "stylecop.json",
        "build.json",
        "build.jsonc",
        "build.js",
        "build.mjs",
        "build.cjs",
        "build.ts",
        "build.mts",
        "build.cts",
        "packageBuild.ts",
        "packageBuild.mts",
        "packageBuild.cts",
        "packageBuild.js",
        "packageBuild.mjs",
        "packageBuild.cjs",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr) =>
        Run(args, stdout, stderr, Directory.GetCurrentDirectory());

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        try
        {
            var fullWorkingDir = Path.GetFullPath(workingDirectory);
            var command = CliOptionsParser.Parse(args);
            return command switch
            {
                HelpCommand help => RunHelp(help.Topic, stdout),
                VersionCommand => RunVersion(stdout),
                CheckCommand check => RunCheck(check, fullWorkingDir, stdout, stderr),
                InitCommand init => RunInit(init, fullWorkingDir, stdout, stderr),
                SnapshotCommand snapshot => RunSnapshot(snapshot, fullWorkingDir, stdout),
                DiffCommand diff => RunDiff(diff, fullWorkingDir, stdout, stderr),
                _ => throw new CliUsageException("Unhandled CLI command.", topic: "overview"),
            };
        }
        catch (CliUsageException ex)
        {
            if (!ex.IsMissingCommand)
            {
                stderr.WriteLine($"Error: {ex.Message}");
                stderr.WriteLine();
            }

            WriteUsage(stderr, topic: ex.Topic);
            return 2;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or JsonException
            or FormatException
            or ArgumentException)
        {
            stderr.WriteLine($"Error: {ex.Message}");
            return 2;
        }
    }

    private static int RunHelp(string? topic, TextWriter stdout)
    {
        WriteUsage(stdout, topic);
        return 0;
    }

    private static int RunVersion(TextWriter stdout)
    {
        var version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.1.0";
        stdout.WriteLine($"spt-data-diff {version} (schemaVersion: {SchemaConstants.CurrentSchemaVersion})");
        return 0;
    }

    private static int RunInit(InitCommand cmd, string fullWorkingDir, TextWriter stdout, TextWriter stderr)
    {
        const string topic = "init";
        var rawModPath = cmd.ModDirectory is null
            ? fullWorkingDir
            : Path.GetFullPath(cmd.ModDirectory, fullWorkingDir);
        var fullModDir = Path.TrimEndingDirectorySeparator(rawModPath);

        if (!Directory.Exists(fullModDir))
        {
            throw new DirectoryNotFoundException($"Mod directory not found: '{fullModDir}'.");
        }

        var fullOutPath = cmd.OutputPath is null
            ? Path.Combine(fullModDir, "mod.watch.jsonc")
            : Path.GetFullPath(cmd.OutputPath, fullWorkingDir);

        if (Path.EndsInDirectorySeparator(fullOutPath))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' is a directory; expected a watch profile file path.",
                topic);
        }

        var outDir = Path.GetDirectoryName(fullOutPath);
        if (string.IsNullOrEmpty(outDir))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' must include a parent directory and file name.",
                topic);
        }

        if (Directory.Exists(fullOutPath))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' is an existing directory; expected a watch profile file path.",
                topic);
        }

        string? fullFromPath = null;
        if (cmd.FromPath is not null)
        {
            fullFromPath = Path.GetFullPath(cmd.FromPath, fullWorkingDir);
            EnsureOutputDoesNotOverlapInput(fullOutPath, ResolveOverlapGuardTarget(fullFromPath), topic);
        }

        if (!cmd.Force && File.Exists(fullOutPath))
        {
            throw new IOException(
                $"Watch profile already exists at '{fullOutPath}'. Pass '--force' to overwrite.");
        }

        // Path.GetRelativePath returns fullModDir unchanged when outDir and fullModDir are on different roots/drives;
        // WatchProfileLoader resolves both relative and rooted scanDirs entries cleanly.
        var scanDirEntry = Path.GetRelativePath(outDir, fullModDir).Replace('\\', '/');
        if (!cmd.Detect)
        {
            var starterRendered = RenderStarterWatchProfile(scanDirEntry);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(fullOutPath, starterRendered, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Created watch profile (schemaVersion: {SchemaConstants.CurrentSchemaVersion}) at '{fullOutPath}'."));
            return 0;
        }

        var fromSnapshot = fullFromPath is not null
            ? InputSourceResolver.Resolve(fullFromPath)
            : null;
        var fullScan = ModDirectoryScanner.ScanDirectories([fullModDir], excludeFiles: [fullOutPath]);
        var canonicalModDir = ResolveCanonicalDirectoryPath(fullModDir);
        var detectedScanDirs = ResolveDetectedScanDirs(fullModDir, canonicalModDir, outDir, scanDirEntry, fullScan);
        var detectedParents = ResolveDetectedWatchedParents(fullScan);
        var detectedWatchedIds = ResolveDetectedWatchedIds(fullScan, fromSnapshot);
        var detectedIgnoredIdCandidates = ResolveDetectedIgnoredIdCandidates(fullScan, fromSnapshot, canonicalModDir);

        if (fullScan.ScannedFileCount == 0 && fullScan.SkippedDllCount > 0)
        {
            stderr.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Warning: Scanned 0 source or config files (skipped {fullScan.SkippedDllCount} compiled .dll binary file(s)). Compiled .dll binaries cannot be scanned for MongoIds; point at your mod's source directory instead."));
        }

        var detectedRendered = RenderDetectedWatchProfile(
            detectedScanDirs,
            detectedParents,
            detectedWatchedIds,
            detectedIgnoredIdCandidates,
            fullScan.SymbolicConfigFiles);

        Directory.CreateDirectory(outDir);
        File.WriteAllText(fullOutPath, detectedRendered, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Created watch profile (schemaVersion: {SchemaConstants.CurrentSchemaVersion}) at '{fullOutPath}'."));
        WriteDetectedInitSummary(
            stdout,
            fullOutPath,
            fullScan,
            detectedScanDirs,
            detectedParents,
            detectedWatchedIds,
            detectedIgnoredIdCandidates,
            hasFromSnapshot: fromSnapshot is not null);
        return 0;
    }

    private static string RenderStarterWatchProfile(string normalizedScanDir)
    {
        var encodedScanDirs = JsonSerializer.Serialize(new[] { normalizedScanDir });
        var sb = new StringBuilder(640);
        sb.Append("{\n");
        sb.Append("  \"$schema\": \"").Append(WatchProfileSchemaUrl).Append("\",\n");
        sb.Append(CultureInfo.InvariantCulture, $"  \"schemaVersion\": {SchemaConstants.CurrentSchemaVersion},\n");
        sb.Append("  // Mod source or config folders scanned for 24-hex MongoIds (relative paths resolve from this file's folder).\n");
        sb.Append("  // Omitting \"excludeDirs\" keeps the defaults: .*, bin, obj, dist, build, out, artifacts, node_modules, schemas, tools, tests, *Tests*.\n");
        sb.Append("  \"scanDirs\": ").Append(encodedScanDirs).Append(",\n");
        sb.Append("  // Item category names (template _name) or 24-hex parent IDs whose item trees are watched (e.g. [\"Key\", \"ArmorPlate\"]).\n");
        sb.Append("  \"watchedParents\": [],\n");
        sb.Append("  // Extra 24-hex MongoIds to verify and monitor alongside scanned references.\n");
        sb.Append("  \"watchedIds\": [],\n");
        sb.Append("  // Custom mod-defined 24-hex MongoIds suppressed from BrokenId, Reparented, and change alerts.\n");
        sb.Append("  \"ignoredIds\": [],\n");
        sb.Append("  // Item top-level or _props fields monitored on watched items (e.g. [\"Weight\", \"MaximumNumberOfUsage\"]).\n");
        sb.Append("  \"watchedProps\": [],\n");
        sb.Append("  // SPT config files or JSON paths monitored for changes (e.g. [\"item.json:blacklist\", \"globals.json:RagFair.minUserLevel\", \"bots/core.json\"]).\n");
        sb.Append("  \"watchedConfigs\": []\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static string RenderDetectedWatchProfile(
        string[] scanDirs,
        string[] watchedParents,
        List<(string Id, string Comment)> watchedIds,
        List<(string Id, string Comment)> ignoredIdCandidates,
        IReadOnlyList<string> watchedConfigs)
    {
        var sb = new StringBuilder(896);
        sb.Append("{\n");
        sb.Append("  \"$schema\": \"").Append(WatchProfileSchemaUrl).Append("\",\n");
        sb.Append(CultureInfo.InvariantCulture, $"  \"schemaVersion\": {SchemaConstants.CurrentSchemaVersion},\n");
        sb.Append("  // Mod source or config folders scanned for 24-hex MongoIds (relative paths resolve from this file's folder).\n");
        sb.Append("  // Omitting \"excludeDirs\" keeps the defaults: .*, bin, obj, dist, build, out, artifacts, node_modules, schemas, tools, tests, *Tests*.\n");
        sb.Append("  \"scanDirs\": ").Append(FormatJsonStringArray(scanDirs)).Append(",\n");
        sb.Append("  // Item category names (template _name) or 24-hex parent IDs whose item trees are watched (e.g. [\"Key\", \"ArmorPlate\"]).\n");
        sb.Append("  \"watchedParents\": ").Append(FormatJsonStringArray(watchedParents)).Append(",\n");
        sb.Append("  // Extra 24-hex MongoIds to verify and monitor alongside scanned references.\n");
        AppendDetectedIdArray(sb, "watchedIds", watchedIds, commentOutElements: false);
        sb.Append("  // Custom mod-defined 24-hex MongoIds suppressed from BrokenId, Reparented, and change alerts.\n");
        AppendDetectedIdArray(sb, "ignoredIds", ignoredIdCandidates, commentOutElements: true);
        sb.Append("  // Item top-level or _props fields monitored on watched items (e.g. [\"Weight\", \"MaximumNumberOfUsage\"]).\n");
        sb.Append("  \"watchedProps\": [],\n");
        sb.Append("  // SPT config files or JSON paths monitored for changes (e.g. [\"item.json:blacklist\", \"globals.json:RagFair.minUserLevel\", \"bots/core.json\"]).\n");
        sb.Append("  \"watchedConfigs\": ").Append(FormatJsonStringArray(watchedConfigs)).Append('\n');
        sb.Append("}\n");
        return sb.ToString();
    }

    private static void AppendDetectedIdArray(
        StringBuilder sb,
        string propertyName,
        List<(string Id, string Comment)> entries,
        bool commentOutElements)
    {
        if (entries.Count == 0)
        {
            sb.Append("  \"").Append(propertyName).Append("\": [],\n");
            return;
        }

        var elementPrefix = commentOutElements ? "    // \"" : "    \"";
        sb.Append("  \"").Append(propertyName).Append("\": [\n");
        for (var i = 0; i < entries.Count; i++)
        {
            var (id, comment) = entries[i];
            var comma = i < entries.Count - 1 ? "," : string.Empty;
            var commentSuffix = comment.Length > 0 ? $" // {comment}" : string.Empty;
            sb.Append(elementPrefix).Append(id).Append('"').Append(comma).Append(commentSuffix).Append('\n');
        }

        sb.Append("  ],\n");
    }

    private static void WriteDetectedInitSummary(
        TextWriter stdout,
        string fullOutPath,
        ModScanResult fullScan,
        string[] detectedScanDirs,
        string[] detectedParents,
        List<(string Id, string Comment)> detectedWatchedIds,
        List<(string Id, string Comment)> detectedIgnoredIdCandidates,
        bool hasFromSnapshot)
    {
        var scanDirsPreview = string.Join(", ", detectedScanDirs);
        var ignoredClause = hasFromSnapshot
            ? string.Create(CultureInfo.InvariantCulture, $", {detectedIgnoredIdCandidates.Count} commented ignoredIds candidate(s)")
            : string.Empty;

        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Detected: {fullScan.ScannedFileCount} file(s) scanned, {detectedScanDirs.Length} scanDir(s) ({scanDirsPreview}), {detectedParents.Length} watchedParent(s), {detectedWatchedIds.Count} watchedId(s), {fullScan.SymbolicConfigFiles.Count} watchedConfig(s){ignoredClause}."));

        if (detectedIgnoredIdCandidates.Count > 0)
        {
            stdout.WriteLine(
                $"  Note: Review commented 'ignoredIds' candidate(s) in '{fullOutPath}' and uncomment only custom mod-defined IDs.");
        }
    }

    private static string FormatJsonStringArray(IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return "[]";
        }

        var sb = new StringBuilder();
        sb.Append('[');
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(JsonSerializer.Serialize(items[i], RelaxedJsonStringOptions));
        }

        sb.Append(']');
        return sb.ToString();
    }

    private static string[] ResolveDetectedScanDirs(
        string fullModDir,
        string canonicalModDir,
        string outDir,
        string defaultScanDirEntry,
        ModScanResult fullScan)
    {
        if (fullScan.ScannedFileCount == 0 || fullScan.ScannedFiles.Count == 0)
        {
            return [defaultScanDirEntry];
        }

        var pathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var pathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var canonicalRootPrefix = canonicalModDir.EndsWith(Path.DirectorySeparatorChar)
            || canonicalModDir.EndsWith(Path.AltDirectorySeparatorChar)
            ? canonicalModDir
            : canonicalModDir + Path.DirectorySeparatorChar;

        var activeSubDirNames = new HashSet<string>(pathComparer);
        var rootManifestFiles = new HashSet<string>(pathComparer);

        foreach (var scannedFile in fullScan.ScannedFiles)
        {
            if (!scannedFile.StartsWith(canonicalRootPrefix, pathComparison))
            {
                return [defaultScanDirEntry];
            }

            var relativePath = scannedFile[canonicalRootPrefix.Length..];
            var sepIdx = relativePath.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
            if (sepIdx < 0)
            {
                if (!IsRootToolingManifestFile(relativePath))
                {
                    return [defaultScanDirEntry];
                }

                rootManifestFiles.Add(scannedFile);
                continue;
            }

            if (sepIdx == 0)
            {
                return [defaultScanDirEntry];
            }

            var topSubDirName = relativePath[..sepIdx];
            if (!activeSubDirNames.Contains(topSubDirName))
            {
                if (IsDefaultExcludedInitSubDir(topSubDirName)
                    || new DirectoryInfo(Path.Combine(canonicalModDir, topSubDirName)).LinkTarget is not null)
                {
                    return [defaultScanDirEntry];
                }

                if (activeSubDirNames.Count >= MaxDetectedNarrowedSubDirs)
                {
                    return [defaultScanDirEntry];
                }

                activeSubDirNames.Add(topSubDirName);
            }
        }

        if (activeSubDirNames.Count == 0)
        {
            return [defaultScanDirEntry];
        }

        if (rootManifestFiles.Count > 0)
        {
            foreach (var locations in fullScan.ReferencesById.Values)
            {
                foreach (var loc in locations)
                {
                    if (rootManifestFiles.Contains(loc.Source))
                    {
                        return [defaultScanDirEntry];
                    }
                }
            }

            foreach (var sym in fullScan.SymbolicReferences)
            {
                if (rootManifestFiles.Contains(sym.Provenance.Source))
                {
                    return [defaultScanDirEntry];
                }
            }
        }

        return activeSubDirNames
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static name => name, StringComparer.Ordinal)
            .Select(name => Path.GetRelativePath(outDir, Path.Combine(fullModDir, name)).Replace('\\', '/'))
            .ToArray();
    }

    private static string ResolveCanonicalDirectoryPath(string dirPath)
    {
        var pathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var currentPath = NormalizeDirectoryPathPreservingRoot(Path.GetFullPath(dirPath));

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

                            rewritten = NormalizeDirectoryPathPreservingRoot(Path.GetFullPath(resolvedBase));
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

            if (rewritten is null || pathComparer.Equals(rewritten, currentPath))
            {
                break;
            }

            currentPath = rewritten;
        }

        return currentPath;
    }

    private static string NormalizeDirectoryPathPreservingRoot(string fullPath)
    {
        var pathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var root = Path.GetPathRoot(fullPath);
        return pathComparer.Equals(fullPath, root)
            ? fullPath
            : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static bool IsDefaultExcludedInitSubDir(string dirName) =>
        dirName.StartsWith('.')
        || DefaultExcludedInitSubDirs.Contains(dirName)
        || string.Equals(dirName, "tests", StringComparison.OrdinalIgnoreCase)
        || dirName.Contains("Tests", StringComparison.OrdinalIgnoreCase);

    private static bool IsRootToolingManifestFile(string fileName) =>
        fileName.StartsWith('.')
        || RootToolingManifestFileNames.Contains(fileName)
        || (fileName.StartsWith("tsconfig.", StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        || (fileName.StartsWith("jsconfig.", StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        || fileName.EndsWith(".config.js", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(".config.mjs", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(".config.cjs", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(".config.ts", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(".config.mts", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(".config.cts", StringComparison.OrdinalIgnoreCase);

    private static string[] ResolveDetectedWatchedParents(ModScanResult fullScan)
    {
        var parents = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var sym in fullScan.SymbolicReferences)
        {
            if (string.Equals(sym.Family, "BaseClasses", StringComparison.Ordinal)
                && SymbolicSnapshotResolver.TryMapBaseClassNodeName(sym.Member, out var nodeName))
            {
                parents.Add(nodeName);
            }
        }

        return [.. parents];
    }

    private static List<(string Id, string Comment)> ResolveDetectedWatchedIds(
        ModScanResult fullScan,
        SptSnapshot? snapshot)
    {
        var watchedIds = new List<(string Id, string Comment)>();
        if (snapshot is null)
        {
            return watchedIds;
        }

        var combinedHierarchy = TemplateHierarchy.FromSnapshots(snapshot, snapshot);
        var resolution = SymbolicSnapshotResolver.Resolve(
            fullScan,
            snapshot,
            snapshot,
            profile: null,
            combinedHierarchy: combinedHierarchy);
        if (resolution.ResolvedEntityProvenance.Count == 0)
        {
            return watchedIds;
        }

        var nameResolver = new SptNameResolver(snapshot);
        foreach (var id in resolution.ResolvedEntityProvenance.Keys.Order())
        {
            var rawDisplayName = ResolveDetectedEntityDisplayName(snapshot, nameResolver, id);
            watchedIds.Add((id.Value, SanitizeJsoncLineComment(rawDisplayName)));
        }

        return watchedIds;
    }

    private static List<(string Id, string Comment)> ResolveDetectedIgnoredIdCandidates(
        ModScanResult fullScan,
        SptSnapshot? snapshot,
        string canonicalModDir)
    {
        var candidates = new List<(string Id, string Comment)>();
        if (snapshot is null || fullScan.ReferencesById.Count == 0)
        {
            return candidates;
        }

        var pathComparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var canonicalRootPrefix = canonicalModDir.EndsWith(Path.DirectorySeparatorChar)
            || canonicalModDir.EndsWith(Path.AltDirectorySeparatorChar)
            ? canonicalModDir
            : canonicalModDir + Path.DirectorySeparatorChar;

        foreach (var (id, provenances) in fullScan.ReferencesById.OrderBy(static kvp => kvp.Key))
        {
            if (fullScan.ModDeclaredIds.Contains(id)
                || ImpactAnalyzer.ContainsSnapshotCatalogId(snapshot, id))
            {
                continue;
            }

            var locationNote = FormatDetectedCandidateProvenance(
                provenances,
                canonicalModDir,
                canonicalRootPrefix,
                pathComparison);
            var rawComment = locationNote.Length > 0
                ? $"not in --from snapshot ({locationNote}); uncomment only if custom mod ID"
                : "not in --from snapshot; uncomment only if custom mod ID";
            candidates.Add((id.Value, SanitizeJsoncLineComment(rawComment)));
        }

        return candidates;
    }

    private static string FormatDetectedCandidateProvenance(
        IReadOnlyList<SourceProvenance> provenances,
        string canonicalModDir,
        string canonicalRootPrefix,
        StringComparison pathComparison)
    {
        if (provenances.Count == 0)
        {
            return string.Empty;
        }

        var first = provenances[0];
        var relPath = first.Source.StartsWith(canonicalRootPrefix, pathComparison)
            ? Path.GetRelativePath(canonicalModDir, first.Source).Replace('\\', '/')
            : Path.GetFileName(first.Source);
        var primary = first.Line is { } line
            ? string.Create(CultureInfo.InvariantCulture, $"{relPath}:{line}")
            : relPath;
        return provenances.Count > 1
            ? string.Create(CultureInfo.InvariantCulture, $"{primary} (+{provenances.Count - 1} more)")
            : primary;
    }

    private static string ResolveDetectedEntityDisplayName(
        SptSnapshot snapshot,
        SptNameResolver nameResolver,
        MongoId id)
    {
        if (snapshot.Traders.ContainsKey(id))
        {
            return nameResolver.GetTraderName(id);
        }

        if (snapshot.Hideout.Areas.TryGetValue(id, out var area))
        {
            return nameResolver.GetHideoutAreaName(area.Type);
        }

        if (snapshot.Quests.ContainsKey(id))
        {
            return nameResolver.GetQuestName(id);
        }

        return nameResolver.GetItemName(id);
    }

    private static string SanitizeJsoncLineComment(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        var prevWasSpace = false;
        foreach (var ch in raw.AsSpan().Trim())
        {
            if (ch is '\r' or '\n' or '\u2028' or '\u2029' || char.IsControl(ch))
            {
                if (!prevWasSpace)
                {
                    sb.Append(' ');
                    prevWasSpace = true;
                }

                continue;
            }

            sb.Append(ch);
            prevWasSpace = ch == ' ';
        }

        return sb.ToString().Trim();
    }

    private static int RunSnapshot(SnapshotCommand cmd, string fullWorkingDir, TextWriter stdout)
    {
        const string topic = "snapshot";
        var fullSptDataDir = Path.GetFullPath(cmd.SptDataDirectory, fullWorkingDir);
        var fullOutPath = Path.GetFullPath(cmd.OutputSnapshotPath, fullWorkingDir);
        if (Path.EndsInDirectorySeparator(fullOutPath) || Directory.Exists(fullOutPath))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' is a directory; expected a '.json.gz' file path.",
                topic);
        }

        EnsureOutputDoesNotOverlapInput(fullOutPath, ResolveOverlapGuardTarget(fullSptDataDir), topic);

        var snapshot = SptDataLoader.LoadFromDirectory(fullSptDataDir);
        SnapshotCodec.Save(snapshot, fullOutPath);

        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Saved snapshot (schemaVersion: {snapshot.SchemaVersion}) to '{fullOutPath}' ({snapshot.Items.Count} items, {snapshot.Locations.Count} locations, {snapshot.Quests.Count} quests, {snapshot.Traders.Count} traders)."));
        return 0;
    }

    private static int RunCheck(CheckCommand cmd, string fullWorkingDir, TextWriter stdout, TextWriter stderr)
    {
        string? fullWatchPath = null;
        string? explicitModRoot = null;
        string[] resolvedScanDirs = [];

        if (cmd.Options.WatchProfilePath is { } rawWatchPath)
        {
            fullWatchPath = Path.GetFullPath(rawWatchPath, fullWorkingDir);
        }
        else
        {
            var rawModPath = cmd.ModDirectory is null
                ? fullWorkingDir
                : Path.GetFullPath(cmd.ModDirectory, fullWorkingDir);
            var fullModDir = Path.TrimEndingDirectorySeparator(rawModPath);
            if (!Directory.Exists(fullModDir))
            {
                if (File.Exists(fullModDir))
                {
                    var hint = fullModDir.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                        ? "Point 'check' at your mod's source or config directory instead of a compiled .dll file."
                        : $"Pass '--watch \"{fullModDir}\"' to load a watch profile file, or pass your mod's directory.";
                    throw new CliUsageException(
                        $"Expected a mod directory for '[mod-dir]', but '{fullModDir}' is a file. {hint}",
                        topic: "check");
                }

                throw new DirectoryNotFoundException($"Mod directory not found: '{fullModDir}'.");
            }

            explicitModRoot = fullModDir;
            var candidateWatchPath = Path.Combine(fullModDir, "mod.watch.jsonc");
            if (File.Exists(candidateWatchPath))
            {
                fullWatchPath = candidateWatchPath;
            }
            else
            {
                resolvedScanDirs = [fullModDir];
            }
        }

        return ExecuteComparison(
            topic: "check",
            beforePath: cmd.BeforePath,
            afterPath: cmd.AfterPath,
            explicitModRoot: explicitModRoot,
            fullWatchPath: fullWatchPath,
            resolvedScanDirs: resolvedScanDirs,
            outputPath: cmd.OutputPath,
            sarifOutputPath: cmd.SarifOutputPath,
            format: cmd.Format,
            exitGate: cmd.ExitOnAlerts ? DiffExitGate.AlertsOnly : DiffExitGate.None,
            failThreshold: cmd.FailThreshold,
            baseOptions: cmd.Options,
            fullWorkingDir: fullWorkingDir,
            stdout: stdout,
            stderr: stderr);
    }

    private static int RunDiff(DiffCommand cmd, string fullWorkingDir, TextWriter stdout, TextWriter stderr)
    {
        var fullWatchPath = cmd.Options.WatchProfilePath is { } rawWatchPath
            ? Path.GetFullPath(rawWatchPath, fullWorkingDir)
            : null;
        var resolvedScanDirs = cmd.Options.ScanDirs
            .Select(d => string.IsNullOrWhiteSpace(d) ? d : Path.GetFullPath(d, fullWorkingDir))
            .ToArray();

        return ExecuteComparison(
            topic: "diff",
            beforePath: cmd.BeforePath,
            afterPath: cmd.AfterPath,
            explicitModRoot: null,
            fullWatchPath: fullWatchPath,
            resolvedScanDirs: resolvedScanDirs,
            outputPath: cmd.OutputPath,
            sarifOutputPath: cmd.SarifOutputPath,
            format: cmd.Format,
            exitGate: cmd.ExitGate,
            failThreshold: cmd.FailThreshold,
            baseOptions: cmd.Options,
            fullWorkingDir: fullWorkingDir,
            stdout: stdout,
            stderr: stderr);
    }

    private static int ExecuteComparison(
        string topic,
        string beforePath,
        string afterPath,
        string? explicitModRoot,
        string? fullWatchPath,
        IReadOnlyList<string> resolvedScanDirs,
        string? outputPath,
        string? sarifOutputPath,
        OutputFormat format,
        DiffExitGate exitGate,
        AlertFailThreshold failThreshold,
        DiffOptions baseOptions,
        string fullWorkingDir,
        TextWriter stdout,
        TextWriter stderr)
    {
        var fullBeforePath = Path.GetFullPath(beforePath, fullWorkingDir);
        var fullAfterPath = Path.GetFullPath(afterPath, fullWorkingDir);
        var beforeOverlapTarget = ResolveOverlapGuardTarget(fullBeforePath);
        var afterOverlapTarget = ResolveOverlapGuardTarget(fullAfterPath);

        var fullOutPath = outputPath is not null
            ? ValidateOutputFilePath(
                outputPath,
                "Output path",
                fullWorkingDir,
                beforeOverlapTarget,
                afterOverlapTarget,
                fullWatchPath,
                topic)
            : null;

        var fullSarifPath = sarifOutputPath is not null
            ? ValidateOutputFilePath(
                sarifOutputPath,
                "SARIF output path",
                fullWorkingDir,
                beforeOverlapTarget,
                afterOverlapTarget,
                fullWatchPath,
                topic)
            : null;

        if (fullOutPath is not null && fullSarifPath is not null)
        {
            EnsureDistinctOutputPaths(fullOutPath, fullSarifPath, topic);
        }

        var watchProfile = fullWatchPath is not null
            ? WatchProfileLoader.Load(fullWatchPath)
            : null;

        ModDirectoryScanner.ValidateDirectoriesExist(resolvedScanDirs);
        if (watchProfile is not null)
        {
            ModDirectoryScanner.ValidateDirectoriesExist(watchProfile.ScanDirs);
        }

        var before = InputSourceResolver.Resolve(fullBeforePath);
        var after = InputSourceResolver.Resolve(fullAfterPath);

        var excludedOutputs = BuildExcludedOutputFiles(baseOptions.ExcludedOutputFiles, fullOutPath, fullSarifPath);

        var effectiveOptions = baseOptions with
        {
            ScanDirs = resolvedScanDirs,
            WatchProfilePath = fullWatchPath,
            WatchProfile = watchProfile,
            ExcludedOutputFiles = excludedOutputs,
        };

        var report = SptDiffEngine.Diff(before, after, effectiveOptions);

        var annotationSourceRoot = format is OutputFormat.Sarif or OutputFormat.GitHub || fullSarifPath is not null
            ? ResolveAnnotationSourceRoot(fullWorkingDir, explicitModRoot, fullWatchPath, watchProfile, resolvedScanDirs)
            : null;

        var rendered = format switch
        {
            OutputFormat.Json => JsonDiffRenderer.Render(report, indented: true) + "\n",
            OutputFormat.Sarif => SarifDiffRenderer.Render(
                report,
                sourceRoot: annotationSourceRoot,
                full: effectiveOptions.FullMarkdown,
                indented: true) + "\n",
            OutputFormat.GitHub => GitHubAnnotationsDiffRenderer.Render(
                report,
                sourceRoot: annotationSourceRoot,
                full: effectiveOptions.FullMarkdown),
            _ => MarkdownDiffRenderer.Render(report, effectiveOptions.FullMarkdown),
        };

        if (fullSarifPath is not null)
        {
            var sarifContent = format == OutputFormat.Sarif
                ? rendered
                : SarifDiffRenderer.Render(
                    report,
                    sourceRoot: annotationSourceRoot,
                    full: effectiveOptions.FullMarkdown,
                    indented: true) + "\n";
            WriteUtf8FileWithoutBom(fullSarifPath, sarifContent);
        }

        if (fullOutPath is not null)
        {
            WriteUtf8FileWithoutBom(fullOutPath, rendered);
            WriteOutputSummary(stdout, report, effectiveOptions, format, fullOutPath, fullSarifPath);
        }
        else
        {
            stdout.Write(rendered);
        }

        if (report.Impact?.ScanWarning is { Length: > 0 } scanWarning)
        {
            stderr.WriteLine($"Warning: {scanWarning}");
        }

        if (report.Impact?.WatchProfileWarning is { Length: > 0 } watchProfileWarning)
        {
            stderr.WriteLine($"Warning: {watchProfileWarning}");
        }

        if (report.Impact is { DistinctReferencedIdCount: 0, SymbolicReferenceHint.Length: > 0 } symbolicOnlyImpact)
        {
            stderr.WriteLine($"Hint: {symbolicOnlyImpact.SymbolicReferenceHint}");
        }

        return exitGate switch
        {
            DiffExitGate.AnyChangeOrAlert => report.HasChangesOrAlerts ? 1 : 0,
            DiffExitGate.AlertsOnly => report.HasAlertsAtOrAbove(failThreshold) ? 1 : 0,
            _ => 0,
        };
    }

    private static string ValidateOutputFilePath(
        string rawOutputPath,
        string optionDisplayName,
        string fullWorkingDir,
        string beforeOverlapTarget,
        string afterOverlapTarget,
        string? fullWatchPath,
        string topic)
    {
        var fullOutPath = Path.GetFullPath(rawOutputPath, fullWorkingDir);
        if (Path.EndsInDirectorySeparator(fullOutPath))
        {
            throw new CliUsageException(
                $"{optionDisplayName} '{fullOutPath}' is a directory; expected a file path.",
                topic);
        }

        if (string.IsNullOrEmpty(Path.GetDirectoryName(fullOutPath)))
        {
            throw new CliUsageException(
                $"{optionDisplayName} '{fullOutPath}' must include a parent directory and file name.",
                topic);
        }

        if (Directory.Exists(fullOutPath))
        {
            throw new CliUsageException(
                $"{optionDisplayName} '{fullOutPath}' is an existing directory; expected a file path.",
                topic);
        }

        EnsureOutputDoesNotOverlapInput(fullOutPath, beforeOverlapTarget, topic);
        EnsureOutputDoesNotOverlapInput(fullOutPath, afterOverlapTarget, topic);
        if (fullWatchPath is not null)
        {
            EnsureOutputDoesNotOverlapInput(fullOutPath, fullWatchPath, topic);
        }

        return fullOutPath;
    }

    private static void EnsureDistinctOutputPaths(string fullOutPath, string fullSarifPath, string topic)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var normalizedOut = NormalizeComparablePath(fullOutPath);
        var normalizedSarif = NormalizeComparablePath(fullSarifPath);

        if (string.Equals(normalizedOut, normalizedSarif, comparison))
        {
            throw new CliUsageException(
                $"SARIF output path '{fullSarifPath}' must not match '--out' path '{fullOutPath}'.",
                topic);
        }

        if (normalizedSarif.StartsWith(normalizedOut + Path.DirectorySeparatorChar, comparison)
            || normalizedOut.StartsWith(normalizedSarif + Path.DirectorySeparatorChar, comparison))
        {
            throw new CliUsageException(
                $"Output paths '--out' ('{fullOutPath}') and '--sarif' ('{fullSarifPath}') must not overlap as file and parent directory.",
                topic);
        }
    }

    private static IReadOnlyList<string> BuildExcludedOutputFiles(
        IReadOnlyList<string> existing,
        string? fullOutPath,
        string? fullSarifPath)
    {
        if (fullOutPath is null && fullSarifPath is null)
        {
            return existing;
        }

        var list = new List<string>(existing.Count + 2);
        list.AddRange(existing);
        if (fullOutPath is not null)
        {
            list.Add(fullOutPath);
        }

        if (fullSarifPath is not null)
        {
            list.Add(fullSarifPath);
        }

        return list;
    }

    private static void WriteUtf8FileWithoutBom(string fullFilePath, string content)
    {
        var parentDir = Path.GetDirectoryName(fullFilePath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        File.WriteAllText(fullFilePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string ResolveAnnotationSourceRoot(
        string fullWorkingDir,
        string? explicitModRoot,
        string? fullWatchPath,
        WatchProfile? watchProfile,
        IReadOnlyList<string> resolvedScanDirs)
    {
        var targetDirs = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(explicitModRoot))
        {
            targetDirs.Add(NormalizeComparablePath(explicitModRoot));
        }

        foreach (var scanDir in resolvedScanDirs)
        {
            if (!string.IsNullOrWhiteSpace(scanDir))
            {
                targetDirs.Add(NormalizeComparablePath(scanDir));
            }
        }

        if (watchProfile is not null)
        {
            foreach (var scanDir in watchProfile.ScanDirs)
            {
                if (!string.IsNullOrWhiteSpace(scanDir))
                {
                    targetDirs.Add(NormalizeComparablePath(scanDir));
                }
            }
        }

        if (fullWatchPath is not null
            && Path.GetDirectoryName(fullWatchPath) is { Length: > 0 } watchDir)
        {
            targetDirs.Add(NormalizeComparablePath(watchDir));
        }

        var normalizedWorkingDir = NormalizeComparablePath(fullWorkingDir);
        if (targetDirs.Count == 0)
        {
            return normalizedWorkingDir;
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var allUnderWorkingDir = true;
        foreach (var dir in targetDirs)
        {
            if (!IsSameOrChildDirectory(dir, normalizedWorkingDir, comparison))
            {
                allUnderWorkingDir = false;
                break;
            }
        }

        if (allUnderWorkingDir)
        {
            return normalizedWorkingDir;
        }

        var common = targetDirs[0];
        var commonRoot = Path.GetPathRoot(common);
        for (var i = 1; i < targetDirs.Count; i++)
        {
            var candidate = targetDirs[i];
            while (!IsSameOrChildDirectory(candidate, common, comparison))
            {
                var parent = Path.GetDirectoryName(common);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, common, comparison))
                {
                    return targetDirs[0];
                }

                var trimmedParent = Path.TrimEndingDirectorySeparator(parent);
                if (!string.IsNullOrEmpty(commonRoot)
                    && string.Equals(trimmedParent, Path.TrimEndingDirectorySeparator(commonRoot), comparison))
                {
                    return targetDirs[0];
                }

                common = trimmedParent;
            }
        }

        return common;
    }

    private static bool IsSameOrChildDirectory(string candidateDir, string parentDir, StringComparison comparison)
    {
        if (string.Equals(candidateDir, parentDir, comparison))
        {
            return true;
        }

        var parentWithSep = parentDir.EndsWith(Path.DirectorySeparatorChar)
            || parentDir.EndsWith(Path.AltDirectorySeparatorChar)
            ? parentDir
            : parentDir + Path.DirectorySeparatorChar;
        return candidateDir.StartsWith(parentWithSep, comparison);
    }

    private static void WriteOutputSummary(
        TextWriter stdout,
        DiffReport report,
        DiffOptions options,
        OutputFormat format,
        string fullOutPath,
        string? fullSarifPath)
    {
        var primaryReceipt = format switch
        {
            OutputFormat.Json => string.Create(
                CultureInfo.InvariantCulture,
                $"Wrote JSON report (schemaVersion: {report.SchemaVersion}) to '{fullOutPath}'."),
            OutputFormat.Sarif => $"Wrote SARIF 2.1.0 report to '{fullOutPath}'.",
            OutputFormat.GitHub => $"Wrote GitHub Actions annotations report to '{fullOutPath}'.",
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"Wrote Markdown report (schemaVersion: {report.SchemaVersion}) to '{fullOutPath}'."),
        };
        stdout.WriteLine(primaryReceipt);

        if (fullSarifPath is not null)
        {
            stdout.WriteLine($"Wrote SARIF 2.1.0 report to '{fullSarifPath}'.");
        }

        var (removed, broken, reparented, modified, newDesc) = CountAlertsByKind(report.Impact?.Alerts);
        var actionTotal = removed + broken + reparented;

        stdout.WriteLine($"Status: {FormatTerminalStatus(report, options.ImpactOnly, actionTotal, modified, newDesc)}");

        if (report.UnresolvedParentFilters.Count > 0)
        {
            stdout.WriteLine($"Warning: Unresolved --parent filter(s): {string.Join(", ", report.UnresolvedParentFilters)}");
        }

        if (report.Impact is { } impact)
        {
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Mod Impact: {impact.ScannedFileCount} file(s) scanned, {impact.VerifiedIdCount}/{impact.DistinctReferencedIdCount} ID(s) verified, {impact.Alerts.Count} alert(s)."));

            if (impact.ScanWarning is { Length: > 0 } scanWarning)
            {
                stdout.WriteLine($"  Scan Warning: {scanWarning}");
            }

            if (impact.WatchProfileWarning is { Length: > 0 } watchProfileWarning)
            {
                stdout.WriteLine($"  Watch Profile Warning: {watchProfileWarning}");
            }

            if (impact.SuppressedModDeclaredIdCount > 0)
            {
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  Note: Suppressed {impact.SuppressedModDeclaredIdCount} mod-declared self-ID(s) from BrokenId checks."));
            }

            if (impact.ResolvedSymbolicSummary is { Length: > 0 } resolvedSymbolicSummary)
            {
                stdout.WriteLine($"  Note: {resolvedSymbolicSummary}");
            }

            if (impact.SymbolicReferenceHint is { Length: > 0 } symbolicHint)
            {
                stdout.WriteLine($"  Hint: {symbolicHint}");
            }

            if (impact.Alerts.Count > 0)
            {
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  Action Required: {actionTotal} (Removed: {removed}, BrokenId: {broken}, Reparented: {reparented})"));
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  Review Changes:  {modified} (Modified)"));
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  Informational:   {newDesc} (NewWatchedDescendant)"));
            }
        }

        if (!options.ImpactOnly)
        {
            var (changedNames, includedCount) = SummarizeIncludedSections(report);
            if (changedNames.Count > 0)
            {
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Game Sections: {changedNames.Count}/{includedCount} section(s) changed ({string.Join(", ", changedNames)})."));
            }
            else
            {
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Game Sections: 0/{includedCount} section(s) changed."));
            }
        }

        if (report.HasActionableAlerts)
        {
            stdout.WriteLine($"Next: Open '{fullOutPath}' for file:line provenance, before -> after deltas, and fix hints.");
        }
    }

    private static (int Removed, int BrokenId, int Reparented, int Modified, int NewWatchedDescendant) CountAlertsByKind(
        IReadOnlyList<ImpactAlert>? alerts)
    {
        if (alerts is null || alerts.Count == 0)
        {
            return (0, 0, 0, 0, 0);
        }

        var removed = 0;
        var broken = 0;
        var reparented = 0;
        var modified = 0;
        var newDesc = 0;
        foreach (var alert in alerts)
        {
            switch (alert.Kind)
            {
                case ImpactAlertKind.Removed:
                    removed++;
                    break;
                case ImpactAlertKind.BrokenId:
                    broken++;
                    break;
                case ImpactAlertKind.Reparented:
                    reparented++;
                    break;
                case ImpactAlertKind.Modified:
                    modified++;
                    break;
                case ImpactAlertKind.NewWatchedDescendant:
                    newDesc++;
                    break;
            }
        }

        return (removed, broken, reparented, modified, newDesc);
    }

    private static string FormatTerminalStatus(
        DiffReport report,
        bool impactOnly,
        int actionCount,
        int reviewCount,
        int infoCount)
    {
        if (report.HasActionableAlerts)
        {
            var breakdown = string.Create(
                CultureInfo.InvariantCulture,
                $"{actionCount} action required, {reviewCount} review, {infoCount} informational");
            return report.HasSectionChanges
                ? $"Mod impact alerts ({breakdown}) and game data changes detected."
                : $"Mod impact alerts detected ({breakdown}).";
        }

        if (report.Impact?.ScanWarning is { Length: > 0 })
        {
            return report.HasSectionChanges
                ? "Scan warning (0 mod source or config files scanned) and game data changes detected."
                : "Scan warning detected (0 mod source or config files scanned).";
        }

        if (report.HasSectionChanges)
        {
            return report.Impact is not null
                ? "No mod impact alerts detected (game data changes present)."
                : "Game data changes detected.";
        }

        return impactOnly || report.Impact is not null
            ? "No mod impact alerts detected."
            : "No changes detected.";
    }

    private static (List<string> ChangedNames, int IncludedCount) SummarizeIncludedSections(DiffReport report)
    {
        var changed = new List<string>(9);
        var included = 0;

        AddSection(report.Items is not null, report.Items?.HasChanges ?? false, "Items", ref included, changed);
        AddSection(report.Economy is not null, report.Economy?.HasChanges ?? false, "Economy", ref included, changed);
        AddSection(report.Configs is not null, report.Configs?.HasChanges ?? false, "Configs", ref included, changed);
        AddSection(report.Locations is not null, report.Locations?.HasChanges ?? false, "Locations", ref included, changed);
        AddSection(report.Quests is not null, report.Quests?.HasChanges ?? false, "Quests", ref included, changed);
        AddSection(report.Traders is not null, report.Traders?.HasChanges ?? false, "Traders", ref included, changed);
        AddSection(report.Hideout is not null, report.Hideout?.HasChanges ?? false, "Hideout", ref included, changed);
        AddSection(report.Globals is not null, report.Globals?.HasChanges ?? false, "Globals", ref included, changed);
        AddSection(report.Bots is not null, report.Bots?.HasChanges ?? false, "Bots", ref included, changed);

        return (changed, included);
    }

    private static void AddSection(
        bool isIncluded,
        bool hasChanges,
        string label,
        ref int includedCount,
        List<string> changedNames)
    {
        if (!isIncluded)
        {
            return;
        }

        includedCount++;
        if (hasChanges)
        {
            changedNames.Add(label);
        }
    }

    private static string ResolveOverlapGuardTarget(string fullInputPath) =>
        SptDataLoader.TryResolveDataPaths(fullInputPath, out var resolved)
            ? resolved.DataRoot
            : fullInputPath;

    private static void EnsureOutputDoesNotOverlapInput(string fullOutputPath, string rawInputPath, string topic)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var normalizedOutput = NormalizeComparablePath(fullOutputPath);
        var fullInput = NormalizeComparablePath(rawInputPath);

        if (string.Equals(normalizedOutput, fullInput, comparison))
        {
            throw new CliUsageException(
                $"Output path '{fullOutputPath}' must not overwrite input path '{fullInput}'.",
                topic);
        }

        if (Directory.Exists(fullInput)
            && (normalizedOutput.StartsWith(fullInput + Path.DirectorySeparatorChar, comparison)
                || normalizedOutput.StartsWith(fullInput + Path.AltDirectorySeparatorChar, comparison)))
        {
            throw new CliUsageException(
                $"Output path '{fullOutputPath}' must not write inside input SPT_Data directory '{fullInput}'.",
                topic);
        }
    }

    private static string NormalizeComparablePath(string rawPath)
    {
        var full = Path.GetFullPath(rawPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return OperatingSystem.IsWindows()
            && full.StartsWith(@"\\?\", StringComparison.Ordinal)
            && full.Length > 6
            && full[5] == ':'
            ? full[4..]
            : full;
    }

    private static void WriteUsage(TextWriter writer, string? topic)
    {
        writer.WriteLine($"spt-data-diff (schemaVersion: {SchemaConstants.CurrentSchemaVersion}) - SPT 3.11-5.0+ game-data diff & mod porting checker");
        writer.WriteLine("Usage:");

        if (string.Equals(topic, "overview", StringComparison.OrdinalIgnoreCase))
        {
            WriteCommandOverview(writer);
            writer.WriteLine();
            writer.WriteLine("Quickstart (Windows PowerShell):");
            writer.WriteLine("  spt-data-diff check \"C:\\SPT_Old\" \"C:\\SPT_New\" .");
            writer.WriteLine("  spt-data-diff check \"C:\\Snapshots\\spt_311.json.gz\" \"C:\\SPT\" \".\\MyMod\" -o \".\\porting-report.md\"");
            writer.WriteLine();
            writer.WriteLine("Run 'spt-data-diff <command> --help' for command flags (exit codes: 0 = clean, 1 = gated alerts/diffs, 2 = error).");
            return;
        }

        if (string.Equals(topic, "check", StringComparison.OrdinalIgnoreCase))
        {
            WriteCheckUsage(writer);
            writer.WriteLine();
            WriteExitCodes(writer, checkOnly: true);
            return;
        }

        if (string.Equals(topic, "init", StringComparison.OrdinalIgnoreCase))
        {
            WriteInitUsage(writer);
            return;
        }

        if (string.Equals(topic, "snapshot", StringComparison.OrdinalIgnoreCase))
        {
            WriteSnapshotUsage(writer);
            return;
        }

        if (string.Equals(topic, "diff", StringComparison.OrdinalIgnoreCase))
        {
            writer.WriteLine("  spt-data-diff diff <before> <after> [options]");
            writer.WriteLine();
            WriteDiffUsage(writer);
            writer.WriteLine();
            WriteExitCodes(writer, checkOnly: false);
            return;
        }

        WriteCommandOverview(writer);
        writer.WriteLine();
        WriteCheckOptions(writer);
        writer.WriteLine();
        WriteDiffUsage(writer);
        writer.WriteLine();
        WriteExitCodes(writer, checkOnly: false);
    }

    private static void WriteCommandOverview(TextWriter writer)
    {
        writer.WriteLine("  spt-data-diff check <before> <after> [mod-dir] [options]");
        writer.WriteLine("  spt-data-diff diff <before> <after> [options]");
        writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> <out.json.gz>");
        writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> -o|--out <out.json.gz>");
        writer.WriteLine("  spt-data-diff init [mod-dir] [--out <file>] [--force] [--detect [--from <source>]]");
        writer.WriteLine("  spt-data-diff --help [check|diff|snapshot|init] | --version");
    }

    private static void WriteCheckUsage(TextWriter writer)
    {
        writer.WriteLine("  spt-data-diff check <before> <after> [mod-dir] [options]");
        writer.WriteLine();
        WriteCheckOptions(writer);
    }

    private static void WriteCheckOptions(TextWriter writer)
    {
        writer.WriteLine("Check options (defaults [mod-dir] to '.', auto-discovers <mod-dir>/mod.watch.jsonc, and renders Mod Impact only):");
        writer.WriteLine("  -f, --format <markdown|md|json|sarif|github>  Output format (default: markdown)");
        writer.WriteLine("  -o, --out <file>                              Write report to file and print a concise summary to stdout");
        writer.WriteLine("      --sarif <file>                            Write SARIF 2.1.0 report to file in the same pass");
        writer.WriteLine($"  -w, --watch <file.jsonc>                      Explicit watch profile override (schemaVersion: {SchemaConstants.MinSupportedWatchProfileSchemaVersion} or {SchemaConstants.CurrentSchemaVersion})");
        writer.WriteLine("  -s, --section <names>                         Comma-separated sections: impact,items,economy,configs,locations,quests,traders,hideout,globals,bots");
        writer.WriteLine("      --impact-only                             Render Mod Impact only (default unless game sections are passed)");
        writer.WriteLine("  -p, --parent <idOrNodeName>                   Slice added game sections to template subtree (repeatable)");
        writer.WriteLine("      --min-price-pct <num>                     Minimum relative price change % for economy alerts/diffs");
        writer.WriteLine("      --min-price-rub <num>                     Minimum absolute RUB price change for economy alerts/diffs");
        writer.WriteLine("      --min-loot-pct <num>                      Minimum relative loot change % for location alerts/diffs");
        writer.WriteLine("      --include-tests                           Include tests/*Tests* directories during mod scans");
        writer.WriteLine("      --full                                    Expand capped lists/rollups in Markdown and all call sites in GitHub annotations");
        writer.WriteLine("      --exit-code, --exit-on-alerts             Exit 1 when Mod Impact alerts exist (default threshold: any)");
        writer.WriteLine("      --fail-on <action|review|any>             Exit 1 when Mod Impact alerts meet threshold (implies --exit-on-alerts)");
    }

    private static void WriteSnapshotUsage(TextWriter writer)
    {
        writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> <out.json.gz>");
        writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> -o|--out <out.json.gz>");
        writer.WriteLine();
        writer.WriteLine("Snapshot options (<spt-data-dir> auto-resolves SPT 3.11-5.0+ install roots, SPT_Data, SPT_Data/Server, and database/):");
        writer.WriteLine("  -o, --out <out.json.gz>          Output compressed snapshot path (alternative to positional <out.json.gz>)");
    }

    private static void WriteInitUsage(TextWriter writer)
    {
        writer.WriteLine("  spt-data-diff init [mod-dir] [--out <file>] [--force] [--detect [--from <source>]]");
        writer.WriteLine();
        writer.WriteLine("Init options:");
        writer.WriteLine("  -o, --out <file>                  Output watch profile path (default: <mod-dir>/mod.watch.jsonc; [mod-dir] defaults to '.')");
        writer.WriteLine("      --force                       Overwrite existing watch profile file");
        writer.WriteLine("      --detect                      Pre-populate scanDirs, watchedParents, and watchedConfigs in a single scan and print a summary");
        writer.WriteLine("      --from <spt-dir|snap.json.gz> Seed commented watchedIds (Traders.*, HideoutAreas.*, QuestTpl.*, ItemTpl.*) and comment unrecognized hex IDs under ignoredIds (requires --detect)");
    }

    private static void WriteDiffUsage(TextWriter writer)
    {
        writer.WriteLine("Diff options (<before> and <after> accept SPT 3.11-5.0+ install/SPT_Data dirs or .json.gz snapshots):");
        writer.WriteLine("  -f, --format <markdown|md|json|sarif|github>  Output format (default: markdown; sarif/github require --watch or --scan-dir)");
        writer.WriteLine("  -o, --out <file>                              Write report to file and print a concise summary to stdout");
        writer.WriteLine("      --sarif <file>                            Write SARIF 2.1.0 report to file in the same pass (requires --watch or --scan-dir)");
        writer.WriteLine("  -s, --section <names>                         Comma-separated sections: impact,items,economy,configs,locations,quests,traders,hideout,globals,bots");
        writer.WriteLine("      --impact-only                             Render Mod Impact only (requires --watch or --scan-dir)");
        writer.WriteLine("  -p, --parent <idOrNodeName>                   Slice cross-section diffs to template subtree (repeatable)");
        writer.WriteLine("      --min-price-pct <num>                     Minimum relative price change % for economy diffs");
        writer.WriteLine("      --min-price-rub <num>                     Minimum absolute RUB price change for economy diffs");
        writer.WriteLine("      --min-loot-pct <num>                      Minimum relative loot change % for location diffs");
        writer.WriteLine("      --scan-dir <dir>                          Scan mod folder for referenced 24-hex MongoIds (repeatable)");
        writer.WriteLine("      --include-tests                           Include tests/*Tests* directories during mod scans");
        writer.WriteLine("      --full                                    Expand bulk property rollups/capped lists in Markdown and all call sites in GitHub annotations");
        writer.WriteLine($"  -w, --watch <file.jsonc>                      Load watch profile (.json or .jsonc, schemaVersion: {SchemaConstants.MinSupportedWatchProfileSchemaVersion} or {SchemaConstants.CurrentSchemaVersion})");
        writer.WriteLine("      --exit-code                               Exit 1 when rendered diffs or impact alerts exist (0 if clean)");
        writer.WriteLine("      --exit-on-alerts                          Exit 1 strictly when Mod Impact alerts exist (requires --watch or --scan-dir)");
        writer.WriteLine("      --fail-on <action|review|any>             Exit 1 when Mod Impact alerts meet threshold (requires --watch or --scan-dir)");
    }

    private static void WriteExitCodes(TextWriter writer, bool checkOnly)
    {
        writer.WriteLine("Exit codes:");
        writer.WriteLine("  0  Completed cleanly (or no gated diffs/alerts detected)");
        writer.WriteLine(checkOnly
            ? "  1  Gated Mod Impact alerts detected (--exit-code, --exit-on-alerts, or --fail-on)"
            : "  1  Gated changes or Mod Impact alerts detected (--exit-code, --exit-on-alerts, or --fail-on)");
        writer.WriteLine("  2  Invalid CLI arguments or input/output error");
    }
}
