using System.Text.Json;
using System.Text.Json.Serialization;

namespace VibeUsage.Backend;

/// <summary>
/// The server's 年终总结 switch, a top-level field of the <c>/api/usage</c> reply the
/// panel already reads (<c>"yearReview": {"year": 2026, "show": true}</c>; the backend
/// passes the reply through as it came). The shell sends no request for it, and builds
/// the page address itself from the configured server: the server names no URL.
/// </summary>
public sealed record YearReview(int Year, bool Show)
{
    /// <summary>
    /// The field as the server wrote it, or null when it is not a well-formed switch: not an
    /// object, a year that is not a whole number from 2000 to 2100 (as the Mac), a <c>show</c> that is not
    /// true or false. Null hides the entry, as an older server without the field does.
    /// Other fields are ignored.
    /// </summary>
    public static YearReview? From(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        if (!value.TryGetProperty("year", out var year) || year.ValueKind != JsonValueKind.Number
            || !year.TryGetInt32(out int y) || y is < 2000 or > 2100) return null;
        if (!value.TryGetProperty("show", out var show) || show.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
        return new(y, show.ValueKind == JsonValueKind.True);
    }
}

/// <summary>
/// Reads <see cref="UsageData.YearReview"/> without ever failing the usage reply: whatever
/// the server put there, the buckets still parse, and a value <see cref="YearReview.From"/>
/// does not accept reads as null.
/// </summary>
internal sealed class YearReviewConverter : JsonConverter<YearReview>
{
    public override YearReview? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var value = JsonDocument.ParseValue(ref reader);
        return YearReview.From(value.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, YearReview value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("year", value.Year);
        writer.WriteBoolean("show", value.Show);
        writer.WriteEndObject();
    }
}
