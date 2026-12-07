using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Impact;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Rendering;
using SptDataDiff.Core.Serialization;

namespace SptDataDiff.Cli;

public static class Program
{
    private const string WatchProfileSchemaUrl =
        "https://raw.githubusercontent.com/TerribleTurtle/spt-data-diff/main/schemas/watch-profile.v2.schema.json";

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
                InitCommand init => RunInit(init, fullWorkingDir, stdout),
                SnapshotCommand snapshot => RunSnapshot(snapshot, fullWorkingDir, stdout),
                DiffCommand diff => RunDiff(diff, fullWorkingDir, stdout),
                _ => throw new CliUsageException("Unhandled CLI command."),
            };
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine($"Error: {ex.Message}");
            stderr.WriteLine();
            WriteUsage(stderr, topic: null);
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

    private static int RunInit(InitCommand cmd, string fullWorkingDir, TextWriter stdout)
    {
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
                $"Output path '{fullOutPath}' is a directory; expected a watch profile file path.");
        }

        var outDir = Path.GetDirectoryName(fullOutPath);
        if (string.IsNullOrEmpty(outDir))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' must include a parent directory and file name.");
        }

        var relScanDir = Path.GetRelativePath(outDir, fullModDir);
        if (Path.IsPathRooted(relScanDir))
        {
            throw new CliUsageException(
                $"Cannot compute relative scanDirs path because mod directory '{fullModDir}' and output path '{fullOutPath}' are on different roots.");
        }

        if (Directory.Exists(fullOutPath))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' is an existing directory; expected a watch profile file path.");
        }

        if (!cmd.Force && File.Exists(fullOutPath))
        {
            throw new IOException(
                $"Watch profile already exists at '{fullOutPath}'. Pass '--force' to overwrite.");
        }

        var normalizedScanDir = relScanDir.Replace('\\', '/');
        var rendered = RenderStarterWatchProfile(normalizedScanDir);

        Directory.CreateDirectory(outDir);
        File.WriteAllText(fullOutPath, rendered, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Created watch profile (schemaVersion: {SchemaConstants.CurrentSchemaVersion}) at '{fullOutPath}'."));
        return 0;
    }

    private static string RenderStarterWatchProfile(string normalizedScanDir)
    {
        var encodedScanDirs = JsonSerializer.Serialize(new[] { normalizedScanDir });
        var sb = new StringBuilder(640);
        sb.Append("{\n");
        sb.Append("  \"$schema\": \"").Append(WatchProfileSchemaUrl).Append("\",\n");
        sb.Append(CultureInfo.InvariantCulture, $"  \"schemaVersion\": {SchemaConstants.CurrentSchemaVersion},\n");
        sb.Append("  // Mod source directories scanned for 24-hex MongoId references (resolved from this file's folder).\n");
        sb.Append("  // Omitting \"excludeDirs\" keeps the defaults: .*, bin, obj, dist, build, out, artifacts, node_modules, schemas, tools, tests, *Tests*.\n");
        sb.Append("  \"scanDirs\": ").Append(encodedScanDirs).Append(",\n");
        sb.Append("  // Template _name values or 24-hex MongoIds whose item subtrees are watched (e.g. [\"Key\", \"ArmorPlate\"]).\n");
        sb.Append("  \"watchedParents\": [],\n");
        sb.Append("  // Extra 24-hex MongoIds to verify and monitor alongside scanned references.\n");
        sb.Append("  \"watchedIds\": [],\n");
        sb.Append("  // Custom mod-defined 24-hex MongoIds suppressed from BrokenId, Reparented, and change alerts.\n");
        sb.Append("  \"ignoredIds\": [],\n");
        sb.Append("  // Item spine or _props fields monitored across scoped items (e.g. [\"Weight\", \"MaximumNumberOfUsage\"]).\n");
        sb.Append("  \"watchedProps\": [],\n");
        sb.Append("  // SPT config files or selectors monitored for changes (e.g. [\"item.json:blacklist\", \"globals.json:RagFair.minUserLevel\", \"bots/core.json\"]).\n");
        sb.Append("  \"watchedConfigs\": []\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static int RunSnapshot(SnapshotCommand cmd, string fullWorkingDir, TextWriter stdout)
    {
        var fullSptDataDir = Path.GetFullPath(cmd.SptDataDirectory, fullWorkingDir);
        var fullOutPath = Path.GetFullPath(cmd.OutputSnapshotPath, fullWorkingDir);
        if (Directory.Exists(fullOutPath))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' is an existing directory; expected a '.json.gz' file path.");
        }

        EnsureOutputDoesNotOverlapInput(fullOutPath, ResolveOverlapGuardTarget(fullSptDataDir));

        var snapshot = SptDataLoader.LoadFromDirectory(fullSptDataDir);
        SnapshotCodec.Save(snapshot, fullOutPath);

        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Saved snapshot (schemaVersion: {snapshot.SchemaVersion}) to '{fullOutPath}' ({snapshot.Items.Count} items, {snapshot.Locations.Count} locations, {snapshot.Quests.Count} quests, {snapshot.Traders.Count} traders)."));
        return 0;
    }

    private static int RunDiff(DiffCommand cmd, string fullWorkingDir, TextWriter stdout)
    {
        var fullBeforePath = Path.GetFullPath(cmd.BeforePath, fullWorkingDir);
        var fullAfterPath = Path.GetFullPath(cmd.AfterPath, fullWorkingDir);
        var fullWatchPath = cmd.Options.WatchProfilePath is { } rawWatchPath
            ? Path.GetFullPath(rawWatchPath, fullWorkingDir)
            : null;
        var resolvedScanDirs = cmd.Options.ScanDirs
            .Select(d => string.IsNullOrWhiteSpace(d) ? d : Path.GetFullPath(d, fullWorkingDir))
            .ToArray();

        string? fullOutPath = null;
        if (cmd.OutputPath is not null)
        {
            fullOutPath = Path.GetFullPath(cmd.OutputPath, fullWorkingDir);
            if (Directory.Exists(fullOutPath))
            {
                throw new CliUsageException(
                    $"Output path '{fullOutPath}' is an existing directory; expected a file path.");
            }

            EnsureOutputDoesNotOverlapInput(fullOutPath, ResolveOverlapGuardTarget(fullBeforePath));
            EnsureOutputDoesNotOverlapInput(fullOutPath, ResolveOverlapGuardTarget(fullAfterPath));
            if (fullWatchPath is not null)
            {
                EnsureOutputDoesNotOverlapInput(fullOutPath, fullWatchPath);
            }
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

        var effectiveOptions = cmd.Options with
        {
            ScanDirs = resolvedScanDirs,
            WatchProfilePath = fullWatchPath,
            WatchProfile = watchProfile,
        };

        var report = SptDiffEngine.Diff(before, after, effectiveOptions);

        var rendered = cmd.Format == OutputFormat.Json
            ? JsonDiffRenderer.Render(report, indented: true) + "\n"
            : MarkdownDiffRenderer.Render(report, effectiveOptions.FullMarkdown);

        if (fullOutPath is not null)
        {
            var parentDir = Path.GetDirectoryName(fullOutPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            File.WriteAllText(fullOutPath, rendered, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        else
        {
            stdout.Write(rendered);
        }

        return cmd.ExitCodeOnDiff && report.HasChangesOrAlerts ? 1 : 0;
    }

    private static string ResolveOverlapGuardTarget(string fullInputPath) =>
        SptDataLoader.TryResolveDataPaths(fullInputPath, out var resolved)
            ? resolved.DataRoot
            : fullInputPath;

    private static void EnsureOutputDoesNotOverlapInput(string fullOutputPath, string rawInputPath)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var fullInput = Path.GetFullPath(rawInputPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(fullOutputPath, fullInput, comparison))
        {
            throw new CliUsageException(
                $"Output path '{fullOutputPath}' must not overwrite input path '{fullInput}'.");
        }

        if (Directory.Exists(fullInput)
            && (fullOutputPath.StartsWith(fullInput + Path.DirectorySeparatorChar, comparison)
                || fullOutputPath.StartsWith(fullInput + Path.AltDirectorySeparatorChar, comparison)))
        {
            throw new CliUsageException(
                $"Output path '{fullOutputPath}' must not write inside input SPT_Data directory '{fullInput}'.");
        }
    }

    private static void WriteUsage(TextWriter writer, string? topic)
    {
        writer.WriteLine($"spt-data-diff (schemaVersion: {SchemaConstants.CurrentSchemaVersion})");
        writer.WriteLine("Usage:");

        if (string.Equals(topic, "init", StringComparison.OrdinalIgnoreCase))
        {
            WriteInitUsage(writer);
            return;
        }

        if (string.Equals(topic, "snapshot", StringComparison.OrdinalIgnoreCase))
        {
            writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> <out.json.gz>");
            writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> --out <out.json.gz>");
            return;
        }

        if (string.Equals(topic, "diff", StringComparison.OrdinalIgnoreCase))
        {
            WriteDiffUsage(writer);
            return;
        }

        writer.WriteLine("  spt-data-diff init [mod-dir] [--out <file>] [--force]");
        writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> <out.json.gz>");
        writer.WriteLine("  spt-data-diff diff <before> <after> [options]");
        writer.WriteLine("  spt-data-diff --help | --version");
        writer.WriteLine();
        WriteDiffUsage(writer);
    }

    private static void WriteInitUsage(TextWriter writer)
    {
        writer.WriteLine("  spt-data-diff init [mod-dir] [--out <file>] [--force]");
        writer.WriteLine();
        writer.WriteLine("Init options:");
        writer.WriteLine("  -o, --out <file>               Output watch profile path (default: <mod-dir>/mod.watch.jsonc)");
        writer.WriteLine("      --force                    Overwrite existing watch profile file");
    }

    private static void WriteDiffUsage(TextWriter writer)
    {
        writer.WriteLine("Diff options (<before> and <after> accept live SPT_Data dirs or .json.gz snapshots):");
        writer.WriteLine("  -f, --format <markdown|json>   Output format (default: markdown)");
        writer.WriteLine("  -o, --out <file>               Write report to file instead of stdout");
        writer.WriteLine("  -s, --section <name>           Filter sections: items,economy,configs,locations,quests,traders,hideout,globals,bots");
        writer.WriteLine("  -p, --parent <idOrNodeName>    Slice cross-section diffs to template subtree (repeatable)");
        writer.WriteLine("      --min-price-pct <num>      Minimum relative price change % for economy diffs");
        writer.WriteLine("      --min-price-rub <num>      Minimum absolute RUB price change for economy diffs");
        writer.WriteLine("      --min-loot-pct <num>       Minimum relative loot change % for location diffs");
        writer.WriteLine("      --scan-dir <dir>           Scan mod folder for referenced 24-hex MongoIds (repeatable)");
        writer.WriteLine("      --include-tests            Include tests/*Tests* directories during mod scans");
        writer.WriteLine("      --full                     Expand bulk property rollups and full loose-loot lists in Markdown");
        writer.WriteLine($"  -w, --watch <file.jsonc>       Load watch profile (.json or .jsonc, schemaVersion: {SchemaConstants.MinSupportedWatchProfileSchemaVersion} or {SchemaConstants.CurrentSchemaVersion})");
        writer.WriteLine("      --exit-code                Exit 1 when rendered diffs or impact alerts exist (0 if clean)");
    }
}
