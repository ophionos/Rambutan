using System.Text.Json;
using Rambutan.Core.Podcasts;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken.Podcasts;

/// <summary>The Podcasting 2.0 chapters file (<c>podcast:chapters</c>).</summary>
public static class ChaptersFile
{
    public const long MaxBytes = 2L * 1024 * 1024;
    private const int MaxChapters = 1000;

    /// <summary>In order of their start; empty when it isn't one or has none. A chapter
    /// marked as not for the list (<c>toc: false</c>) is left out.</summary>
    public static IReadOnlyList<Chapter> Parse(ReadOnlyMemory<byte> json)
    {
        if (json.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            json = json[3..];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("chapters", out var list) || list.ValueKind != JsonValueKind.Array)
                return [];
            var chapters = new List<Chapter>();
            foreach (var item in list.EnumerateArray())
            {
                if (chapters.Count == MaxChapters)
                    break;
                if (item.ValueKind != JsonValueKind.Object ||
                    (item.TryGetProperty("toc", out var toc) && toc.ValueKind == JsonValueKind.False) ||
                    !item.TryGetProperty("startTime", out var start) || start.ValueKind != JsonValueKind.Number ||
                    !start.TryGetDouble(out var seconds) || seconds is not (>= 0 and < 1000 * 3600) ||
                    !item.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
                    NotesText.OneLine(title.GetString(), 300) is not { } name)
                    continue;
                chapters.Add(new(TimeSpan.FromSeconds(seconds), name));
            }
            return [.. chapters.OrderBy(c => c.Start).DistinctBy(c => c.Start)];
        }
        // A lone surrogate in a title throws the second.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return [];
        }
    }
}
