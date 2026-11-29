using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Acme.Ticketing.Api.Infrastructure;

/// <summary>
/// Shared rules for timestamps at the HTTP boundary (research R5, clarification Q2): ISO 8601 with
/// <c>Z</c> or an explicit offset. A value without an offset would otherwise be read as server-local
/// time, so it is rejected.
/// </summary>
public static partial class StrictTimestamp
{
    public const string ErrorMessage = "The value must be an ISO 8601 timestamp with 'Z' or an explicit offset, for example 2027-03-01T19:00:00+07:00.";

    public static bool TryParse(string? text, out DateTimeOffset value)
    {
        value = default;
        return text is not null
            && IsoWithOffset().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    public static string Format(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoWithOffset();
}

/// <summary>JSON converter for <see cref="DateTimeOffset"/>: strict on read, always UTC with <c>Z</c> on write.</summary>
public sealed class StrictUtcDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && StrictTimestamp.TryParse(reader.GetString(), out var value))
        {
            return value;
        }

        throw new JsonException(StrictTimestamp.ErrorMessage);
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(StrictTimestamp.Format(value));
    }
}
