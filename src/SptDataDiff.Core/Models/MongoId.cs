using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SptDataDiff.Core.Models;

[JsonConverter(typeof(MongoIdJsonConverter))]
public readonly record struct MongoId : IComparable<MongoId>, IComparable
{
    public const int HexLength = 24;

    private readonly string? _value;

    private MongoId(string normalizedValue)
    {
        _value = normalizedValue;
    }

    public string Value => _value ?? string.Empty;

    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public static bool IsValid(ReadOnlySpan<char> candidate)
    {
        if (candidate.Length != HexLength)
        {
            return false;
        }

        foreach (var ch in candidate)
        {
            if (!char.IsAsciiHexDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryParse(ReadOnlySpan<char> candidate, out MongoId result)
    {
        if (!IsValid(candidate))
        {
            result = default;
            return false;
        }

        var hasUpper = false;
        foreach (var ch in candidate)
        {
            if (char.IsAsciiLetterUpper(ch))
            {
                hasUpper = true;
                break;
            }
        }

        if (!hasUpper)
        {
            result = new MongoId(candidate.ToString());
            return true;
        }

        result = new MongoId(string.Create(HexLength, candidate, static (dst, src) =>
        {
            for (var i = 0; i < HexLength; i++)
            {
                dst[i] = char.ToLowerInvariant(src[i]);
            }
        }));
        return true;
    }

    public static bool TryParse([NotNullWhen(true)] string? candidate, out MongoId result)
    {
        if (candidate is null)
        {
            result = default;
            return false;
        }

        if (candidate.Length != HexLength)
        {
            result = default;
            return false;
        }

        var hasUpper = false;
        foreach (var ch in candidate)
        {
            if (!char.IsAsciiHexDigit(ch))
            {
                result = default;
                return false;
            }

            if (char.IsAsciiLetterUpper(ch))
            {
                hasUpper = true;
            }
        }

        result = new MongoId(hasUpper ? candidate.ToLowerInvariant() : candidate);
        return true;
    }

    public static MongoId Parse(ReadOnlySpan<char> candidate)
    {
        if (TryParse(candidate, out var id))
        {
            return id;
        }

        throw new FormatException($"Expected a 24-character hex MongoId, got '{candidate}'.");
    }

    public static MongoId Parse(string candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (TryParse(candidate, out var id))
        {
            return id;
        }

        throw new FormatException($"Expected a 24-character hex MongoId, got '{candidate}'.");
    }

    public int CompareTo(MongoId other) => string.CompareOrdinal(Value, other.Value);

    public int CompareTo(object? obj) => obj switch
    {
        null => 1,
        MongoId other => CompareTo(other),
        _ => throw new ArgumentException($"Object must be of type {nameof(MongoId)}.", nameof(obj)),
    };

    public static bool operator <(MongoId left, MongoId right) => left.CompareTo(right) < 0;

    public static bool operator <=(MongoId left, MongoId right) => left.CompareTo(right) <= 0;

    public static bool operator >(MongoId left, MongoId right) => left.CompareTo(right) > 0;

    public static bool operator >=(MongoId left, MongoId right) => left.CompareTo(right) >= 0;

    public override string ToString() => Value;
}

public sealed class MongoIdJsonConverter : JsonConverter<MongoId>
{
    public override MongoId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString()
            ?? throw new JsonException("Expected string token for MongoId.");
        if (!MongoId.TryParse(raw, out var id))
        {
            throw new JsonException($"Invalid 24-hex MongoId '{raw}'.");
        }

        return id;
    }

    public override void Write(Utf8JsonWriter writer, MongoId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }

    public override MongoId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString()
            ?? throw new JsonException("Expected property name for MongoId.");
        if (!MongoId.TryParse(raw, out var id))
        {
            throw new JsonException($"Invalid 24-hex MongoId key '{raw}'.");
        }

        return id;
    }

    public override void WriteAsPropertyName(Utf8JsonWriter writer, MongoId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WritePropertyName(value.Value);
    }
}
