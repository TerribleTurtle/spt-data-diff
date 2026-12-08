using System.Globalization;
using SptDataDiff.Core.Diffing;

namespace SptDataDiff.Cli;

public enum OutputFormat
{
    Markdown,
    Json,
    Sarif,
    GitHub,
}

internal enum DiffExitGate
{
    None,
    AnyChangeOrAlert,
    AlertsOnly,
}

internal sealed class CliUsageException : Exception
{
    public CliUsageException(string message, string? topic = null, bool isMissingCommand = false)
        : base(message)
    {
        Topic = topic;
        IsMissingCommand = isMissingCommand;
    }

    public string? Topic { get; }

    public bool IsMissingCommand { get; }
}

internal abstract record ParsedCommand;

internal sealed record HelpCommand(string? Topic = null) : ParsedCommand;

internal sealed record VersionCommand : ParsedCommand;

internal sealed record InitCommand(
    string? ModDirectory,
    string? OutputPath,
    bool Force,
    bool Detect = false,
    string? FromPath = null) : ParsedCommand;

internal sealed record SnapshotCommand(
    string SptDataDirectory,
    string OutputSnapshotPath) : ParsedCommand;

internal sealed record DiffCommand(
    string BeforePath,
    string AfterPath,
    OutputFormat Format,
    string? OutputPath,
    string? SarifOutputPath,
    DiffExitGate ExitGate,
    AlertFailThreshold FailThreshold,
    DiffOptions Options) : ParsedCommand;

internal sealed record CheckCommand(
    string BeforePath,
    string AfterPath,
    string? ModDirectory,
    OutputFormat Format,
    string? OutputPath,
    string? SarifOutputPath,
    bool ExitOnAlerts,
    AlertFailThreshold FailThreshold,
    DiffOptions Options) : ParsedCommand;

internal static class CliOptionsParser
{
    public static ParsedCommand Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            throw new CliUsageException("Missing command.", topic: "overview", isMissingCommand: true);
        }

        var first = args[0];
        if (first is "-h" or "--help" or "help")
        {
            if (args.Count > 2)
            {
                throw new CliUsageException(
                    $"Unexpected extra argument '{args[2]}' for '{first}'.",
                    topic: "overview");
            }

            var topic = args.Count > 1 ? NormalizeHelpTopic(args[1]) : null;
            return new HelpCommand(topic);
        }

        if (first is "-v" or "--version" or "version")
        {
            if (args.Count > 1)
            {
                throw new CliUsageException(
                    $"Unexpected extra argument '{args[1]}' for '{first}'.",
                    topic: "overview");
            }

            return new VersionCommand();
        }

        return first switch
        {
            "check" => ParseCheck(args),
            "init" => ParseInit(args),
            "snapshot" => ParseSnapshot(args),
            "diff" => ParseDiff(args),
            _ => throw new CliUsageException(
                $"Unknown command: '{first}'. Run 'spt-data-diff --help' for usage.",
                topic: "overview"),
        };
    }

    private static string NormalizeHelpTopic(string rawTopic) =>
        rawTopic.Trim().ToLowerInvariant() switch
        {
            "check" => "check",
            "diff" => "diff",
            "snapshot" => "snapshot",
            "init" => "init",
            _ => throw new CliUsageException(
                $"Unknown help topic '{rawTopic}'. Valid topics: check, diff, snapshot, init.",
                topic: "overview"),
        };

    private static ParsedCommand ParseInit(IReadOnlyList<string> args)
    {
        const string topic = "init";
        var positionals = new List<string>(1);
        string? outputPath = null;
        var force = false;
        var detect = false;
        string? fromPath = null;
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
                return new HelpCommand(topic);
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
                            throw new CliUsageException("Duplicate '--out' option.", topic);
                        }

                        outputPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    case "--force":
                        force = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--detect":
                        detect = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--from":
                    {
                        if (fromPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--from' option.", topic);
                        }

                        fromPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for 'init'.", topic);
                }

                continue;
            }

            positionals.Add(token);
        }

        if (positionals.Count > 1)
        {
            throw new CliUsageException($"Unexpected extra argument '{positionals[1]}' for 'init'.", topic);
        }

        if (fromPath is not null && !detect)
        {
            throw new CliUsageException("Option '--from' requires '--detect'.", topic);
        }

        string? modDirectory = null;
        if (positionals.Count == 1)
        {
            if (string.IsNullOrWhiteSpace(positionals[0]))
            {
                throw new CliUsageException("Argument '[mod-dir]' for 'init' must not be empty or whitespace.", topic);
            }

            modDirectory = positionals[0];
        }

        return new InitCommand(modDirectory, outputPath, force, detect, fromPath);
    }

    private static ParsedCommand ParseSnapshot(IReadOnlyList<string> args)
    {
        const string topic = "snapshot";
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
                return new HelpCommand(topic);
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
                            throw new CliUsageException("Duplicate '--out' option.", topic);
                        }

                        flagOutPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for 'snapshot'.", topic);
                }

                continue;
            }

            positionals.Add(token);
        }

        if (positionals.Count == 0 || string.IsNullOrWhiteSpace(positionals[0]))
        {
            throw new CliUsageException("Missing required '<spt-data-dir>' argument for 'snapshot'.", topic);
        }

        string outputSnapshotPath;
        if (flagOutPath is not null)
        {
            if (positionals.Count > 1)
            {
                throw new CliUsageException("Cannot specify both positional '<out.json.gz>' and '--out'.", topic);
            }

            outputSnapshotPath = flagOutPath;
        }
        else
        {
            if (positionals.Count < 2 || string.IsNullOrWhiteSpace(positionals[1]))
            {
                throw new CliUsageException("Missing required '<out.json.gz>' output path for 'snapshot'.", topic);
            }

            if (positionals.Count > 2)
            {
                throw new CliUsageException($"Unexpected extra argument '{positionals[2]}' for 'snapshot'.", topic);
            }

            outputSnapshotPath = positionals[1];
        }

        return new SnapshotCommand(positionals[0], outputSnapshotPath);
    }

    private static ParsedCommand ParseCheck(IReadOnlyList<string> args)
    {
        const string topic = "check";
        var positionals = new List<string>(3);
        var format = OutputFormat.Markdown;
        var formatSpecified = false;
        string? outputPath = null;
        string? sarifOutputPath = null;
        var sections = new HashSet<DiffSectionKind>();
        var sawImpactSection = false;
        bool? explicitImpactOnly = null;
        var parentFilters = new List<string>();
        double minPricePct = 0.0;
        double minPriceRub = 0.0;
        double minLootPct = 0.0;
        var includeTests = false;
        var fullMarkdown = false;
        string? watchProfilePath = null;
        bool? exitCodeFlag = null;
        bool? exitOnAlertsFlag = null;
        AlertFailThreshold? failOnThreshold = null;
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
                return new HelpCommand(topic);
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
                            throw new CliUsageException("Duplicate '--format' option.", topic);
                        }

                        var rawFmt = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        format = ParseFormat(rawFmt, topic);
                        formatSpecified = true;
                        break;
                    }

                    case "-o":
                    case "--out":
                    {
                        if (outputPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--out' option.", topic);
                        }

                        outputPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    case "--sarif":
                    {
                        if (sarifOutputPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--sarif' option.", topic);
                        }

                        sarifOutputPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    case "-s":
                    case "--section":
                    {
                        var rawSec = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        ParseSectionTokens(rawSec, sections, ref sawImpactSection, topic);
                        break;
                    }

                    case "--impact-only":
                        explicitImpactOnly = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "-p":
                    case "--parent":
                    {
                        var rawParent = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        parentFilters.Add(rawParent.Trim());
                        break;
                    }

                    case "--min-price-pct":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        minPricePct = ParseNonNegativeDouble(raw, optName, topic);
                        break;
                    }

                    case "--min-price-rub":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        minPriceRub = ParseNonNegativeDouble(raw, optName, topic);
                        break;
                    }

                    case "--min-loot-pct":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        minLootPct = ParseNonNegativeDouble(raw, optName, topic);
                        break;
                    }

                    case "--include-tests":
                        includeTests = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--full":
                        fullMarkdown = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "-w":
                    case "--watch":
                    {
                        if (watchProfilePath is not null)
                        {
                            throw new CliUsageException("Duplicate '--watch' option.", topic);
                        }

                        watchProfilePath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    case "--exit-code":
                        exitCodeFlag = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--exit-on-alerts":
                        exitOnAlertsFlag = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--fail-on":
                    {
                        if (failOnThreshold.HasValue)
                        {
                            throw new CliUsageException("Duplicate '--fail-on' option.", topic);
                        }

                        var rawFailOn = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        failOnThreshold = ParseFailThreshold(rawFailOn, topic);
                        break;
                    }

                    case "--scan-dir":
                        throw new CliUsageException(
                            "Pass '[mod-dir]' positionally to 'check' (e.g. 'spt-data-diff check <before> <after> <mod-dir>'), or use 'spt-data-diff diff --scan-dir <dir>'.",
                            topic);

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for 'check'.", topic);
                }

                continue;
            }

            positionals.Add(token);
        }

        if (positionals.Count < 2
            || string.IsNullOrWhiteSpace(positionals[0])
            || string.IsNullOrWhiteSpace(positionals[1]))
        {
            throw new CliUsageException("Command 'check' requires both '<before>' and '<after>' paths.", topic);
        }

        if (positionals.Count > 3)
        {
            throw new CliUsageException($"Unexpected extra argument '{positionals[3]}' for 'check'.", topic);
        }

        string? modDirectory = null;
        if (positionals.Count == 3)
        {
            if (string.IsNullOrWhiteSpace(positionals[2]))
            {
                throw new CliUsageException("Argument '[mod-dir]' for 'check' must not be empty or whitespace.", topic);
            }

            modDirectory = positionals[2];
        }

        if (modDirectory is not null && watchProfilePath is not null)
        {
            throw new CliUsageException(
                "Cannot specify both positional '[mod-dir]' and '--watch' for 'check' (omit '--watch' to auto-discover '<mod-dir>/mod.watch.jsonc', or omit '[mod-dir]' to use '--watch').",
                topic);
        }

        ValidateImpactOnlyAndSectionCombo(explicitImpactOnly, sawImpactSection, sections, topic);
        var impactOnly = explicitImpactOnly ?? (sections.Count == 0);

        if (exitCodeFlag.HasValue && exitOnAlertsFlag.HasValue && exitCodeFlag.Value != exitOnAlertsFlag.Value)
        {
            throw new CliUsageException("Conflicting values for '--exit-code' and '--exit-on-alerts' on 'check'.", topic);
        }

        if (failOnThreshold.HasValue && (exitCodeFlag == false || exitOnAlertsFlag == false))
        {
            throw new CliUsageException(
                "Cannot combine '--fail-on' with '--exit-code=false' or '--exit-on-alerts=false' on 'check'.",
                topic);
        }

        var exitOnAlerts = failOnThreshold.HasValue || (exitCodeFlag ?? false) || (exitOnAlertsFlag ?? false);
        var effectiveFailThreshold = failOnThreshold ?? AlertFailThreshold.Any;

        var options = new DiffOptions
        {
            ImpactOnly = impactOnly,
            Sections = !impactOnly && sections.Count > 0 ? sections : null,
            ParentFilters = parentFilters,
            MinPricePct = minPricePct,
            MinPriceRub = minPriceRub,
            MinLootPct = minLootPct,
            IncludeTests = includeTests,
            FullMarkdown = fullMarkdown,
            WatchProfilePath = watchProfilePath,
        };

        return new CheckCommand(
            BeforePath: positionals[0],
            AfterPath: positionals[1],
            ModDirectory: modDirectory,
            Format: format,
            OutputPath: outputPath,
            SarifOutputPath: sarifOutputPath,
            ExitOnAlerts: exitOnAlerts,
            FailThreshold: effectiveFailThreshold,
            Options: options);
    }

    private static ParsedCommand ParseDiff(IReadOnlyList<string> args)
    {
        const string topic = "diff";
        var positionals = new List<string>(2);
        var format = OutputFormat.Markdown;
        var formatSpecified = false;
        string? outputPath = null;
        string? sarifOutputPath = null;
        var sections = new HashSet<DiffSectionKind>();
        var sawImpactSection = false;
        bool? explicitImpactOnly = null;
        var parentFilters = new List<string>();
        var scanDirs = new List<string>();
        double minPricePct = 0.0;
        double minPriceRub = 0.0;
        double minLootPct = 0.0;
        var includeTests = false;
        var fullMarkdown = false;
        string? watchProfilePath = null;
        bool? exitCodeFlag = null;
        bool? exitOnAlertsFlag = null;
        AlertFailThreshold? failOnThreshold = null;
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
                return new HelpCommand(topic);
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
                            throw new CliUsageException("Duplicate '--format' option.", topic);
                        }

                        var rawFmt = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        format = ParseFormat(rawFmt, topic);
                        formatSpecified = true;
                        break;
                    }

                    case "-o":
                    case "--out":
                    {
                        if (outputPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--out' option.", topic);
                        }

                        outputPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    case "--sarif":
                    {
                        if (sarifOutputPath is not null)
                        {
                            throw new CliUsageException("Duplicate '--sarif' option.", topic);
                        }

                        sarifOutputPath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    case "-s":
                    case "--section":
                    {
                        var rawSec = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        ParseSectionTokens(rawSec, sections, ref sawImpactSection, topic);
                        break;
                    }

                    case "--impact-only":
                        explicitImpactOnly = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "-p":
                    case "--parent":
                    {
                        var rawParent = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        parentFilters.Add(rawParent.Trim());
                        break;
                    }

                    case "--min-price-pct":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        minPricePct = ParseNonNegativeDouble(raw, optName, topic);
                        break;
                    }

                    case "--min-price-rub":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        minPriceRub = ParseNonNegativeDouble(raw, optName, topic);
                        break;
                    }

                    case "--min-loot-pct":
                    {
                        var raw = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        minLootPct = ParseNonNegativeDouble(raw, optName, topic);
                        break;
                    }

                    case "--scan-dir":
                    {
                        var rawDir = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        scanDirs.Add(rawDir);
                        break;
                    }

                    case "--include-tests":
                        includeTests = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--full":
                        fullMarkdown = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "-w":
                    case "--watch":
                    {
                        if (watchProfilePath is not null)
                        {
                            throw new CliUsageException("Duplicate '--watch' option.", topic);
                        }

                        watchProfilePath = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        break;
                    }

                    case "--exit-code":
                        exitCodeFlag = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--exit-on-alerts":
                        exitOnAlertsFlag = ParseFlagBool(optName, inlineVal, topic);
                        break;

                    case "--fail-on":
                    {
                        if (failOnThreshold.HasValue)
                        {
                            throw new CliUsageException("Duplicate '--fail-on' option.", topic);
                        }

                        var rawFailOn = RequireNonWhiteSpaceOptionValue(args, ref i, optName, inlineVal, topic);
                        failOnThreshold = ParseFailThreshold(rawFailOn, topic);
                        break;
                    }

                    default:
                        throw new CliUsageException($"Unknown option '{optName}' for 'diff'.", topic);
                }

                continue;
            }

            positionals.Add(token);
        }

        if (positionals.Count < 2
            || string.IsNullOrWhiteSpace(positionals[0])
            || string.IsNullOrWhiteSpace(positionals[1]))
        {
            throw new CliUsageException("Command 'diff' requires both '<before>' and '<after>' paths.", topic);
        }

        if (positionals.Count > 2)
        {
            throw new CliUsageException($"Unexpected extra argument '{positionals[2]}' for 'diff'.", topic);
        }

        ValidateImpactOnlyAndSectionCombo(explicitImpactOnly, sawImpactSection, sections, topic);
        var impactOnly = (explicitImpactOnly == true) || (sawImpactSection && sections.Count == 0);

        var hasImpactTarget = watchProfilePath is not null || scanDirs.Count > 0;
        if (explicitImpactOnly == true && !hasImpactTarget)
        {
            throw new CliUsageException(
                "Option '--impact-only' requires '--watch' or '--scan-dir' (or use 'spt-data-diff check <before> <after> [mod-dir]').",
                topic);
        }

        if (sawImpactSection && !hasImpactTarget)
        {
            throw new CliUsageException(
                "Section 'impact' requires '--watch' or '--scan-dir' (or use 'spt-data-diff check <before> <after> [mod-dir]').",
                topic);
        }

        if (exitOnAlertsFlag == true && !hasImpactTarget)
        {
            throw new CliUsageException(
                "Option '--exit-on-alerts' requires '--watch' or '--scan-dir' (or use 'spt-data-diff check <before> <after> [mod-dir] --exit-code').",
                topic);
        }

        if (format is OutputFormat.Sarif or OutputFormat.GitHub && !hasImpactTarget)
        {
            var fmtName = format == OutputFormat.Sarif ? "sarif" : "github";
            throw new CliUsageException(
                $"Format '{fmtName}' on 'diff' requires '--watch' or '--scan-dir' (or use 'spt-data-diff check <before> <after> [mod-dir] -f {fmtName}').",
                topic);
        }

        if (sarifOutputPath is not null && !hasImpactTarget)
        {
            throw new CliUsageException(
                "Option '--sarif' on 'diff' requires '--watch' or '--scan-dir' (or use 'spt-data-diff check <before> <after> [mod-dir] --sarif <file>').",
                topic);
        }

        if (failOnThreshold.HasValue && !hasImpactTarget)
        {
            throw new CliUsageException(
                "Option '--fail-on' on 'diff' requires '--watch' or '--scan-dir' (or use 'spt-data-diff check <before> <after> [mod-dir] --fail-on <action|review|any>').",
                topic);
        }

        if (failOnThreshold.HasValue && exitOnAlertsFlag == false)
        {
            throw new CliUsageException(
                "Cannot combine '--fail-on' with '--exit-on-alerts=false' on 'diff'.",
                topic);
        }

        if (exitCodeFlag == true && exitOnAlertsFlag == true)
        {
            throw new CliUsageException(
                "Cannot combine '--exit-code' and '--exit-on-alerts' on 'diff'; choose '--exit-code' (any diff or alert) or '--exit-on-alerts' (mod alerts only).",
                topic);
        }

        if (exitCodeFlag == true && failOnThreshold.HasValue)
        {
            throw new CliUsageException(
                "Cannot combine '--exit-code' and '--fail-on' on 'diff'; choose '--exit-code' (any diff or alert) or '--fail-on' (mod alerts at threshold).",
                topic);
        }

        var exitGate = exitOnAlertsFlag == true || failOnThreshold.HasValue
            ? DiffExitGate.AlertsOnly
            : exitCodeFlag == true
                ? DiffExitGate.AnyChangeOrAlert
                : DiffExitGate.None;
        var effectiveFailThreshold = failOnThreshold ?? AlertFailThreshold.Any;

        var options = new DiffOptions
        {
            ImpactOnly = impactOnly,
            Sections = !impactOnly && sections.Count > 0 ? sections : null,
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
            SarifOutputPath: sarifOutputPath,
            ExitGate: exitGate,
            FailThreshold: effectiveFailThreshold,
            Options: options);
    }

    private static void ParseSectionTokens(
        string rawSec,
        HashSet<DiffSectionKind> sections,
        ref bool sawImpactSection,
        string topic)
    {
        var parts = rawSec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            throw new CliUsageException("Option '--section' requires at least one section name.", topic);
        }

        foreach (var part in parts)
        {
            if (string.Equals(part, "impact", StringComparison.OrdinalIgnoreCase))
            {
                sawImpactSection = true;
            }
            else
            {
                sections.Add(ParseSectionKind(part, topic));
            }
        }
    }

    private static void ValidateImpactOnlyAndSectionCombo(
        bool? explicitImpactOnly,
        bool sawImpactSection,
        HashSet<DiffSectionKind> sections,
        string topic)
    {
        if (explicitImpactOnly == true && sections.Count > 0)
        {
            throw new CliUsageException(
                "Cannot combine '--impact-only' with data sections in '--section' (use '-s impact,<section>' instead).",
                topic);
        }

        if (explicitImpactOnly == false && sawImpactSection && sections.Count == 0)
        {
            throw new CliUsageException(
                "Cannot combine '--impact-only=false' with '-s impact' alone.",
                topic);
        }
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
        string? inlineValue,
        string topic)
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
                throw new CliUsageException($"Missing value for option '{optionName}'.", topic);
            }

            index++;
            val = args[index];
        }

        if (string.IsNullOrWhiteSpace(val))
        {
            throw new CliUsageException($"Option '{optionName}' requires a non-empty value.", topic);
        }

        return val;
    }

    private static bool ParseFlagBool(string optionName, string? inlineValue, string topic)
    {
        if (inlineValue is null)
        {
            return true;
        }

        if (bool.TryParse(inlineValue, out var parsed))
        {
            return parsed;
        }

        throw new CliUsageException($"Invalid boolean value '{inlineValue}' for flag '{optionName}'.", topic);
    }

    private static OutputFormat ParseFormat(string raw, string topic) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "markdown" or "md" => OutputFormat.Markdown,
            "json" => OutputFormat.Json,
            "sarif" => OutputFormat.Sarif,
            "github" => OutputFormat.GitHub,
            _ => throw new CliUsageException(
                $"Unsupported format '{raw}'. Expected 'markdown' (or 'md'), 'json', 'sarif', or 'github'.",
                topic),
        };

    private static AlertFailThreshold ParseFailThreshold(string raw, string topic) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "action" => AlertFailThreshold.Action,
            "review" => AlertFailThreshold.Review,
            "any" => AlertFailThreshold.Any,
            _ => throw new CliUsageException(
                $"Invalid value '{raw}' for '--fail-on'. Expected 'action', 'review', or 'any'.",
                topic),
        };

    private static DiffSectionKind ParseSectionKind(string raw, string topic) =>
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
                $"Unknown section '{raw}'. Valid sections: impact, items, economy, configs, locations, quests, traders, hideout, globals, bots.",
                topic),
        };

    private static double ParseNonNegativeDouble(string raw, string optionName, string topic)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value)
            || value < 0.0)
        {
            throw new CliUsageException(
                $"Invalid value '{raw}' for '{optionName}'. Expected a non-negative finite number.",
                topic);
        }

        return value;
    }
}
