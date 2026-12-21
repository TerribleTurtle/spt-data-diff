using System.Collections.Frozen;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Impact;

public static partial class ModDirectoryScanner
{
    private static readonly FrozenSet<string> CodeSelfIdPropertyNames = new[]
    {
        "NewId",
        "newId",
        "CustomId",
        "customId",
        "_id",
    }.ToFrozenSet(StringComparer.Ordinal);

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
}
