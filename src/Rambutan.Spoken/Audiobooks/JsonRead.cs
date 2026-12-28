using System.Globalization;
using System.Text.Json;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>
/// Reads the servers' answers field by field: they come from many versions, and one
/// book with a strange field must not cost the user the whole list. A field that is
/// missing or of another kind reads as nothing.
/// </summary>
internal static class JsonRead
{
    public static JsonElement? Get(this JsonElement element, string name) =>
        element.ValueKind is JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? value
            : null;

    /// <summary>A text or a number as text; null when empty.</summary>
    public static string? Text(this JsonElement element, string name) => element.Get(name)?.AsText();

    public static string? AsText(this JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text : null,
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };

    public static double? Number(this JsonElement element, string name) => element.Get(name) switch
    {
        { ValueKind: JsonValueKind.Number } value when value.TryGetDouble(out var number) && double.IsFinite(number) => number,
        { ValueKind: JsonValueKind.String } value
            when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                 double.IsFinite(number) => number,
        _ => null,
    };

    public static bool Is(this JsonElement element, string name) => element.Get(name)?.ValueKind is JsonValueKind.True;

    public static IEnumerable<JsonElement> List(this JsonElement element, string name) =>
        element.Get(name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];

    public static IReadOnlyList<string> Texts(this JsonElement element, string name) =>
        [.. element.List(name).Select(AsText).OfType<string>()];

    /// <summary>Seconds or milliseconds as a time; null when missing, negative or absurd.</summary>
    public static TimeSpan? Seconds(this JsonElement element, string name) =>
        element.Number(name) is >= 0 and < 1e9 and var seconds ? TimeSpan.FromSeconds(seconds) : null;

    public static TimeSpan? Milliseconds(this JsonElement element, string name) =>
        element.Number(name) is >= 0 and < 1e12 and var ms ? TimeSpan.FromMilliseconds(ms) : null;

    /// <summary>A Unix time in milliseconds, or an ISO 8601 date.</summary>
    public static DateTimeOffset? Date(this JsonElement element, string name) => element.Get(name) switch
    {
        { ValueKind: JsonValueKind.Number } value when value.TryGetDouble(out var ms) && ms is >= 0 and < 1e14 =>
            DateTimeOffset.FromUnixTimeMilliseconds((long)ms),
        { ValueKind: JsonValueKind.String } value
            when DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) => date,
        _ => null,
    };
}
