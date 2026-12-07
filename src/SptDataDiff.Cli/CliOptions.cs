using System.Globalization;
using SptDataDiff.Core.Diffing;

namespace SptDataDiff.Cli;

public enum OutputFormat
{
    Markdown,
    Json,
}

internal sealed class CliUsageException : Exception
{
    public CliUsageException(string message)
        : base(message)
    {
    }
}

internal abstract record ParsedCommand;

internal sealed record HelpCommand(string? Topic = null) : ParsedCommand;

internal sealed record VersionCommand : ParsedCommand;

internal sealed record InitCommand(
    string? ModDirectory,
    string? OutputPath,
    bool Force) : ParsedCommand;

internal sealed record SnapshotCommand(
    string SptDataDirectory,
    string OutputSnapshotPath) : ParsedCommand;

internal sealed record DiffCommand(
    string BeforePath,
    string AfterPath,
    OutputFormat Format,
    string? OutputPath,
    bool ExitCodeOnDiff,
    DiffOptions Options) : ParsedCommand;

internal static class CliOptionsParser
{
    public static ParsedCommand Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            throw new CliUsageException("Missing command.");
        }

        var first = args[0];
        if (first is "-h" or "--help" or "help")
        {
            var topic = args.Count > 1 ? args[1] : null;
            return new HelpCommand(topic);
        }

        if (first is "-v" or "--version" or "version")
        {
            return new VersionCommand();
        }

        return first switch
        {
            "init" => ParseInit(args),
            "snapshot" => ParseSnapshot(args),
            "diff" => ParseDiff(args),
            _ => throw new CliUsageException(
                $"Unknown command: '{first}'. Run 'spt-data-diff --help' for usage."),
        };
    }

    private static ParsedCommand ParseInit(IReadOnlyList<string> args)
    {
        var positionals = new List<string>(1);
        string? outputPath = null;
        var force = false;
        var endOfOptions = false;

        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                continue;
            }

            if (!endOfOptions && token is "-h" or "--help")
            {
                return new HelpCommand("init");
            }

            if (!endOfOptions && token.StartsWith('-'))
            {
                var (optName, inlineVal) = SplitOptionToken(token);
                switch (optName)
                {
                    case "-o":
                    case "--out":
                    {
                        if (outputPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--out' option.");
                        }

                        outputPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        break;
                    }

                    case "--force":
                        force = ParseFlagBool(optName, inlineVal);
                        break;

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for 'init'.");
                }

                continue;
            }

            positionals.Add(token);
        }

        if (positionals.Count > 1)
        {
            throw new CliUsageException($"Unexpected extra argument '{positionals[1]}' for 'init'.");
        }

        string? modDirectory = null;
        if (positionals.Count == 1)
        {
            if (string.IsNullOrWhiteSpace(positionals[0]))
            {
                throw new CliUsageException("Argument '[mod-dir]' for 'init' must not be empty or whitespace.");
            }

            modDirectory = positionals[0];
        }

        return new InitCommand(modDirectory, outputPath, force);
    }

    private static ParsedCommand ParseSnapshot(IReadOnlyList<string> args)
    {
        var positionals = new List<string>(2);
        string? flagOutPath = null;
        var endOfOptions = false;

        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                continue;
            }

            if (!endOfOptions && token is "-h" or "--help")
            {
                return new HelpCommand("snapshot");
            }

            if (!endOfOptions && token.StartsWith('-'))
            {
                var (optName, inlineVal) = SplitOptionToken(token);
                switch (optName)
                {
                    case "-o":
                    case "--out":
                    {
                        if (flagOutPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--out' option.");
                        }

                        flagOutPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        break;
                    }

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for 'snapshot'.");
                }

                continue;
            }

            positionals.Add(token);
        }

        if (positionals.Count == 0 || string.IsNullOrWhiteSpace(positionals[0]))
        {
            throw new CliUsageException("Missing required '<spt-data-dir>' argument for 'snapshot'.");
        }

        string outputSnapshotPath;
        if (flagOutPath is not null)
        {
            if (positionals.Count > 1)
            {
                throw new CliUsageException("Cannot specify both positional '<out.json.gz>' and '--out'.");
            }

            outputSnapshotPath = flagOutPath;
        }
        else
        {
            if (positionals.Count < 2 || string.IsNullOrWhiteSpace(positionals[1]))
            {
                throw new CliUsageException("Missing required '<out.json.gz>' output path for 'snapshot'.");
            }

            if (positionals.Count > 2)
            {
                throw new CliUsageException($"Unexpected extra argument '{positionals[2]}' for 'snapshot'.");
            }

            outputSnapshotPath = positionals[1];
        }

        return new SnapshotCommand(positionals[0], outputSnapshotPath);
    }

    private static ParsedCommand ParseDiff(IReadOnlyList<string> args)
    {
        var positionals = new List<string>(2);
        var format = OutputFormat.Markdown;
        var formatSpecified = false;
        string? outputPath = null;
        var sections = new HashSet<DiffSectionKind>();
        var parentFilters = new List<string>();
        var scanDirs = new List<string>();
        double minPricePct = 0.0;
        double minPriceRub = 0.0;
        double minLootPct = 0.0;
        var includeTests = false;
        var fullMarkdown = false;
        string? watchProfilePath = null;
        var exitCodeOnDiff = false;
        var endOfOptions = false;

        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                continue;
            }

            if (!endOfOptions && token is "-h" or "--help")
            {
                return new HelpCommand("diff");
            }

            if (!endOfOptions && token.StartsWith('-'))
            {
                var (optName, inlineVal) = SplitOptionToken(token);
                switch (optName)
                {
                    case "-f":
                    case "--format":
                    {
                        if (formatSpecified)
                        {
                            throw new CliUsageException("Duplicate '--format' option.");
                        }

                        var rawFmt = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        format = ParseFormat(rawFmt);
                        formatSpecified = true;
                        break;
                    }

                    case "-o":
                    case "--out":
                    {
                        if (outputPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--out' option.");
                        }

                        outputPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        break;
                    }

                    case "-s":
                    case "--section":
                    {
                        var rawSec = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        var parts = rawSec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        if (parts.Length == 0)
                        {
                            throw new CliUsageException("Option '--section' requires at least one section name.");
                        }

                        foreach (var part in parts)
                        {
                            sections.Add(ParseSectionKind(part));
                        }

                        break;
                    }

                    case "-p":
                    case "--parent":
                    {
                        var rawParent = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        parentFilters.Add(rawParent.Trim());
                        break;
                    }

                    case "--min-price-pct":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        minPricePct = ParseNonNegativeDouble(raw, optName);
                        break;
                    }

                    case "--min-price-rub":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        minPriceRub = ParseNonNegativeDouble(raw, optName);
                        break;
                    }

                    case "--min-loot-pct":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        minLootPct = ParseNonNegativeDouble(raw, optName);
                        break;
                    }

                    case "--scan-dir":
                    {
                        var rawDir = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        scanDirs.Add(rawDir);
                        break;
                    }

                    case "--include-tests":
                        includeTests = ParseFlagBool(optName, inlineVal);
                        break;

                    case "--full":
                        fullMarkdown = ParseFlagBool(optName, inlineVal);
                        break;

                    case "-w":
                    case "--watch":
                    {
                        if (watchProfilePath is not null)
                        {
                            throw new CliUsageException("Duplicate '--watch' option.");
                        }

                        watchProfilePath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal);
                        break;
                    }

                    case "--exit-code":
                        exitCodeOnDiff = ParseFlagBool(optName, inlineVal);
                        break;

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for 'diff'.");
                }

                continue;
            }

            positionals.Add(token);
        }

        if (positionals.Count < 2
            || string.IsNullOrWhiteSpace(positionals[0])
            || string.IsNullOrWhiteSpace(positionals[1]))
        {
            throw new CliUsageException("Command 'diff' requires both '<before>' and '<after>' paths.");
        }

        if (positionals.Count > 2)
        {
            throw new CliUsageException($"Unexpected extra argument '{positionals[2]}' for 'diff'.");
        }

        var options = new DiffOptions
        {
            Sections = sections.Count > 0 ? sections : null,
            ParentFilters = parentFilters,
            MinPricePct = minPricePct,
            MinPriceRub = minPriceRub,
            MinLootPct = minLootPct,
            ScanDirs = scanDirs,
            IncludeTests = includeTests,
            FullMarkdown = fullMarkdown,
            WatchProfilePath = watchProfilePath,
        };

        return new DiffCommand(
            BeforePath: positionals[0],
            AfterPath: positionals[1],
            Format: format,
            OutputPath: outputPath,
            ExitCodeOnDiff: exitCodeOnDiff,
            Options: options);
    }

    private static (string Name, string? InlineValue) SplitOptionToken(string token)
    {
        var eqIdx = token.IndexOf('=', StringComparison.Ordinal);
        return eqIdx > 0
            ? (token[..eqIdx], token[(eqIdx + 1)..])
            : (token, null);
    }

    private static string RequireNonWhiteSpaceOptionValue(
        IReadOnlyList<string> args,
        ref int index,
        string optionName,
        string? inlineValue)
    {
        string? val;
        if (inlineValue is not null)
        {
            val = inlineValue;
        }
        else
        {
            if (index + 1 >= args.Count)
            {
                throw new CliUsageException($"Missing value for option '{optionName}'.");
            }

            index++;
            val = args[index];
        }

        if (string.IsNullOrWhiteSpace(val))
        {
            throw new CliUsageException($"Option '{optionName}' requires a non-empty value.");
        }

        return val;
    }

    private static bool ParseFlagBool(string optionName, string? inlineValue)
    {
        if (inlineValue is null)
        {
            return true;
        }

        if (bool.TryParse(inlineValue, out var parsed))
        {
            return parsed;
        }

        throw new CliUsageException($"Invalid boolean value '{inlineValue}' for flag '{optionName}'.");
    }

    private static OutputFormat ParseFormat(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "markdown" or "md" => OutputFormat.Markdown,
            "json" => OutputFormat.Json,
            _ => throw new CliUsageException(
                $"Unsupported format '{raw}'. Expected 'markdown' (or 'md') or 'json'."),
        };

    private static DiffSectionKind ParseSectionKind(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "items" => DiffSectionKind.Items,
            "economy" => DiffSectionKind.Economy,
            "configs" => DiffSectionKind.Configs,
            "locations" => DiffSectionKind.Locations,
            "quests" => DiffSectionKind.Quests,
            "traders" => DiffSectionKind.Traders,
            "hideout" => DiffSectionKind.Hideout,
            "globals" => DiffSectionKind.Globals,
            "bots" => DiffSectionKind.Bots,
            _ => throw new CliUsageException(
                $"Unknown section '{raw}'. Valid sections: items, economy, configs, locations, quests, traders, hideout, globals, bots."),
        };

    private static double ParseNonNegativeDouble(string raw, string optionName)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value)
            || value < 0.0)
        {
            throw new CliUsageException(
                $"Invalid value '{raw}' for '{optionName}'. Expected a non-negative finite number.");
        }

        return value;
    }
}
