namespace SptDataDiff.Core.Impact;

public static partial class ModDirectoryScanner
{
    private const int MaxStringNestingDepth = 64;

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
}
