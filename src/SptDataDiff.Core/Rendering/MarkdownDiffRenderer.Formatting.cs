using System.Globalization;
using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Diffing;
using SptDataDiff.Core.Loading;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Core.Rendering;

public static partial class MarkdownDiffRenderer
{
    private static bool NullableDoublesDiffer(double? left, double? right)
    {
        if (left is null && right is null)
        {
            return false;
        }

        if (left is not { } lv || right is not { } rv)
        {
            return true;
        }

        return Math.Abs(lv - rv) >= 1e-9;
    }

    private static string FormatNullableDoubleRender(double? value) =>
        value is { } v ? NumStr(v) : "null";

    private static string FormatNullableIntRender(int? value) =>
        value is { } v ? IntStr(v) : "null";

    private static void AppendMongoIdSetDiffBullet(
        StringBuilder sb,
        string label,
        MongoIdSetDiff diff,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        if (!diff.HasChanges)
        {
            return;
        }

        var detail = FormatMongoIdSetInlineDetails(diff.Added, diff.Removed, names, fullMarkdown);
        Line(sb, $"- **{label}:** {detail}");
    }

    private static string FormatMongoIdSetInlineDetails(
        IReadOnlyList<MongoId>? added,
        IReadOnlyList<MongoId>? removed,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var parts = new List<string>(2);
        if (added is { Count: > 0 })
        {
            parts.Add($"added: {FormatResolvedIdList(added, names, fullMarkdown)}");
        }

        if (removed is { Count: > 0 })
        {
            parts.Add($"removed: {FormatResolvedIdList(removed, names, fullMarkdown)}");
        }

        return string.Join("; ", parts);
    }

    private static string FormatResolvedIdList(
        IReadOnlyList<MongoId> ids,
        DiffNameResolver? names,
        bool fullMarkdown,
        int inlineCap = DefaultInlineSetPreviewCap)
    {
        var (visible, omitted) = ApplyMarkdownCap(ids, fullMarkdown, cap: inlineCap);
        var rendered = string.Join(", ", visible.Select(id => FormatResolvedMongoId(id, names)));
        return omitted > 0
            ? $"{rendered}, ... +{IntStr(omitted)} more (pass `--full` to expand)"
            : rendered;
    }

    private static string FormatResolvedMongoId(MongoId id, DiffNameResolver? names) =>
        TryResolveEntityName(id, names, out var displayName)
            ? $"{EscapeInlineText(displayName)} (`{id.Value}`)"
            : $"`{id.Value}`";

    private static bool TryResolveEntityName(MongoId id, DiffNameResolver? names, out string displayName)
    {
        if (names is null)
        {
            displayName = string.Empty;
            return false;
        }

        var afterCandidate = names.After.GetConditionTargetName(string.Empty, id.Value);
        if (!string.IsNullOrWhiteSpace(afterCandidate) && !string.Equals(afterCandidate, id.Value, StringComparison.Ordinal))
        {
            displayName = afterCandidate;
            return true;
        }

        var beforeCandidate = names.Before.GetConditionTargetName(string.Empty, id.Value);
        if (!string.IsNullOrWhiteSpace(beforeCandidate) && !string.Equals(beforeCandidate, id.Value, StringComparison.Ordinal))
        {
            displayName = beforeCandidate;
            return true;
        }

        displayName = string.Empty;
        return false;
    }

    private static string FormatScalarValue(string? value, DiffNameResolver? names)
    {
        if (value is null)
        {
            return "`null`";
        }

        if (names is not null
            && MongoId.TryParse(value, out var id)
            && TryResolveEntityName(id, names, out var displayName))
        {
            return $"{EscapeInlineText(displayName)} (`{id.Value}`)";
        }

        return $"`{EscapeInlineCode(value)}`";
    }

    private static string FormatJsonValueChange(
        string fullPath,
        JsonValueChange change,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var codePath = $"`{EscapeInlineCode(fullPath)}`";
        return change.Kind switch
        {
            JsonChangeKind.Added =>
                $"{codePath} (**Added**): {FormatJsonValuePreview(change.AfterValue, names)}",
            JsonChangeKind.Removed =>
                $"{codePath} (**Removed**): was {FormatJsonValuePreview(change.BeforeValue, names)}",
            JsonChangeKind.Modified =>
                $"{codePath} (**Modified**): {FormatJsonValuePreview(change.BeforeValue, names)} -> {FormatJsonValuePreview(change.AfterValue, names)}",
            JsonChangeKind.SetChanged => FormatSetChangedValue(codePath, change, names, fullMarkdown),
            JsonChangeKind.MultisetChanged =>
                $"{codePath} (**MultisetChanged**): {FormatMultisetDeltas(change.MultisetDeltas, fullMarkdown)}",
            _ => $"{codePath} (**{change.Kind}**)",
        };
    }

    private static string FormatSetChangedValue(
        string codePath,
        JsonValueChange change,
        DiffNameResolver? names,
        bool fullMarkdown)
    {
        var summary = $"{codePath} (**SetChanged**): +{IntStr(change.SetAdded?.Count ?? 0)} / -{IntStr(change.SetRemoved?.Count ?? 0)}";
        var detail = FormatMongoIdSetInlineDetails(change.SetAdded, change.SetRemoved, names, fullMarkdown);
        return detail.Length > 0 ? $"{summary} ({detail})" : summary;
    }

    private static string FormatJsonValuePreview(JsonElement? element, DiffNameResolver? names)
    {
        var preview = $"`{FormatJsonPreview(element)}`";
        if (names is not null
            && element is { ValueKind: JsonValueKind.String } el
            && MongoId.TryParse(el.GetString(), out var id)
            && TryResolveEntityName(id, names, out var displayName))
        {
            return $"{preview} ({EscapeInlineText(displayName)})";
        }

        return preview;
    }

    private static string FormatMultisetDeltas(IReadOnlyList<MultisetCountDelta>? deltas, bool fullMarkdown)
    {
        if (deltas is null || deltas.Count == 0)
        {
            return "0 deltas";
        }

        var (visible, omitted) = ApplyMarkdownCap(deltas, fullMarkdown, cap: DefaultMultisetPreviewCap);
        var rendered = string.Join(
            ", ",
            visible.Select(static d => $"`{EscapeInlineCode(Truncate(d.Element, 60))}` ({IntStr(d.BeforeCount)} -> {IntStr(d.AfterCount)})"));
        return omitted > 0
            ? $"{rendered}, ... +{IntStr(omitted)} more (pass `--full` to expand)"
            : rendered;
    }

    private static (IEnumerable<T> Visible, int OmittedCount) ApplyMarkdownCap<T>(
        IReadOnlyList<T> items,
        bool fullMarkdown,
        Func<IReadOnlyList<T>, IEnumerable<T>>? topMoversOrder = null,
        int cap = DefaultMarkdownListCap)
    {
        if (fullMarkdown || items.Count <= cap)
        {
            return (items, 0);
        }

        var ordered = topMoversOrder is not null ? topMoversOrder(items) : items;
        return (ordered.Take(cap), items.Count - cap);
    }

    private static void AppendOmittedBullet(StringBuilder sb, int omittedCount, string label, string indent = "")
    {
        if (omittedCount > 0)
        {
            Line(sb, $"{indent}- _... {IntStr(omittedCount)} more {label} omitted (pass `--full` to expand)._");
        }
    }

    private static string FormatJsonPreview(JsonElement? element)
    {
        if (element is not { } el)
        {
            return "null";
        }

        var text = LoaderJsonHelpers.CanonicalJsonText(el);
        return EscapeInlineCode(Truncate(text, 120));
    }

    private static string FormatNullableScalar(string? value) =>
        value is null ? "null" : EscapeInlineCode(value);

    private static string EscapeTableCell(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal);

    private static string EscapeInlineText(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private static string EscapeInlineCode(string text) =>
        text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("`", "'", StringComparison.Ordinal);

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : string.Concat(text.AsSpan(0, maxLength - 3), "...");

    private static string IntStr(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NumStr(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string PctFromRatio(double share) =>
        $"{(share * 100.0).ToString("0.####", CultureInfo.InvariantCulture)}%";

    private static string BoolStr(bool value) => value ? "true" : "false";

    private static void Line(StringBuilder sb, string text = "")
    {
        sb.Append(text);
        sb.Append('\n');
    }
}
