using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace SptDataDiff.Core.Impact;

public static partial class ModDirectoryScanner
{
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

    [GeneratedRegex(@"\b(ItemTpl|BaseClasses|Traders|QuestTpl|HideoutAreas|ConfigTypes)\.([A-Z][A-Za-z0-9_]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolicEnumCandidateRegex();

    [GeneratedRegex(@"(?:^|[;{}])\s*(?:global\s+)?using\s+(?:static\s+)?SPTarkov\.Server\.Core\.Models\.Spt\.Config\s*;", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CSharpSptConfigUsingRegex();

    [GeneratedRegex(@"(?:^|[;{}])\s*global\s+using\s+(?:static\s+)?SPTarkov\.Server\.Core\.Models\.Spt\.Config\s*;", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CSharpGlobalSptConfigUsingRegex();

    [GeneratedRegex(@"\b([A-Z][A-Za-z0-9]*Config)\b", RegexOptions.CultureInvariant)]
    private static partial Regex CSharpConfigTokenRegex();
}
