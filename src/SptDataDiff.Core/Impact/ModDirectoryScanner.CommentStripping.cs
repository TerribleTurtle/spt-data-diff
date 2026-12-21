namespace SptDataDiff.Core.Impact;

public static partial class ModDirectoryScanner
{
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
