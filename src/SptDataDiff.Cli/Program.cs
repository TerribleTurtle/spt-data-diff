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
    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        try
        {
            var command = CliOptionsParser.Parse(args);
            return command switch
            {
                HelpCommand help => RunHelp(help.Topic, stdout),
                VersionCommand => RunVersion(stdout),
                SnapshotCommand snapshot => RunSnapshot(snapshot, stdout),
                DiffCommand diff => RunDiff(diff, stdout),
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

    private static int RunSnapshot(SnapshotCommand cmd, TextWriter stdout)
    {
        var fullOutPath = Path.GetFullPath(cmd.OutputSnapshotPath);
        if (Directory.Exists(fullOutPath))
        {
            throw new CliUsageException(
                $"Output path '{fullOutPath}' is an existing directory; expected a '.json.gz' file path.");
        }

        EnsureOutputDoesNotOverlapInput(fullOutPath, cmd.SptDataDirectory);

        var snapshot = SptDataLoader.LoadFromDirectory(cmd.SptDataDirectory);
        SnapshotCodec.Save(snapshot, fullOutPath);

        stdout.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Saved snapshot (schemaVersion: {snapshot.SchemaVersion}) to '{fullOutPath}' ({snapshot.Items.Count} items, {snapshot.Locations.Count} locations, {snapshot.Quests.Count} quests, {snapshot.Traders.Count} traders)."));
        return 0;
    }

    private static int RunDiff(DiffCommand cmd, TextWriter stdout)
    {
        string? fullOutPath = null;
        if (cmd.OutputPath is not null)
        {
            fullOutPath = Path.GetFullPath(cmd.OutputPath);
            if (Directory.Exists(fullOutPath))
            {
                throw new CliUsageException(
                    $"Output path '{fullOutPath}' is an existing directory; expected a file path.");
            }

            EnsureOutputDoesNotOverlapInput(fullOutPath, cmd.BeforePath);
            EnsureOutputDoesNotOverlapInput(fullOutPath, cmd.AfterPath);
            if (cmd.Options.WatchProfilePath is { } rawWatchPath)
            {
                EnsureOutputDoesNotOverlapInput(fullOutPath, rawWatchPath);
            }
        }

        var watchProfile = cmd.Options.WatchProfilePath is { } wp
            ? WatchProfileLoader.Load(wp)
            : null;

        ModDirectoryScanner.ValidateDirectoriesExist(cmd.Options.ScanDirs);
        if (watchProfile is not null)
        {
            ModDirectoryScanner.ValidateDirectoriesExist(watchProfile.ScanDirs);
        }

        var before = InputSourceResolver.Resolve(cmd.BeforePath);
        var after = InputSourceResolver.Resolve(cmd.AfterPath);

        var effectiveOptions = watchProfile is not null
            ? cmd.Options with { WatchProfile = watchProfile }
            : cmd.Options;

        var report = SptDiffEngine.Diff(before, after, effectiveOptions);

        var rendered = cmd.Format == OutputFormat.Json
            ? JsonDiffRenderer.Render(report, indented: true) + "\n"
            : MarkdownDiffRenderer.Render(report);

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

        writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> <out.json.gz>");
        writer.WriteLine("  spt-data-diff diff <before> <after> [options]");
        writer.WriteLine("  spt-data-diff --help | --version");
        writer.WriteLine();
        WriteDiffUsage(writer);
    }

    private static void WriteDiffUsage(TextWriter writer)
    {
        writer.WriteLine("Diff options (<before> and <after> accept live SPT_Data dirs or .json.gz snapshots):");
        writer.WriteLine("  -f, --format <markdown|json>   Output format (default: markdown)");
        writer.WriteLine("  -o, --out <file>               Write report to file instead of stdout");
        writer.WriteLine("  -s, --section <name>           Filter sections: items,economy,configs,locations,quests,traders");
        writer.WriteLine("  -p, --parent <idOrNodeName>    Slice cross-section diffs to template subtree (repeatable)");
        writer.WriteLine("      --min-price-pct <num>      Minimum relative price change % for economy diffs");
        writer.WriteLine("      --min-price-rub <num>      Minimum absolute RUB price change for economy diffs");
        writer.WriteLine("      --min-loot-pct <num>       Minimum relative loot change % for location diffs");
        writer.WriteLine("      --scan-dir <dir>           Scan mod folder for referenced 24-hex MongoIds (repeatable)");
        writer.WriteLine("      --include-tests            Include tests/*Tests* directories during mod scans");
        writer.WriteLine("  -w, --watch <file.jsonc>       Load watch profile (.json or .jsonc, schemaVersion: 1)");
        writer.WriteLine("      --exit-code                Exit 1 when rendered diffs or impact alerts exist (0 if clean)");
    }
}
