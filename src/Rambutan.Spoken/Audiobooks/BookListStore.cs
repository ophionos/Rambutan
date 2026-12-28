using System.Text.Json.Serialization;
using Rambutan.Core.Audiobooks;

namespace Rambutan.Spoken.Audiobooks;

/// <summary>One server's books as last listed.</summary>
/// <param name="Hidden">Books the user took off the server's own "continue listening".</param>
public sealed record BookListing(IReadOnlyList<BookLibrary> Libraries, IReadOnlyList<BookSummary> Books, IReadOnlySet<string> Hidden)
{
    public static readonly BookListing Empty = new([], [], new HashSet<string>());
}

/// <summary>
/// The last list of one server, in <c>audiobooks/&lt;key&gt;.json</c>: a copy of what the
/// server has, so the page shows at once and works as a list without a network.
/// It holds no address and no credential.
/// </summary>
internal sealed class BookListStore(string directory, string serverKey)
{
    private readonly VersionedFile<SavedBooks> _file = new(
        PathOf(directory, serverKey), SavedBooks.CurrentVersion, AudiobookJsonContext.Default.SavedBooks, "audiobooks");

    public static string PathOf(string directory, string serverKey) => Path.Combine(directory, serverKey + ".json");

    public BookListing? Load() => _file.Load() is not { } saved
        ? null
        : new BookListing(
            [.. (saved.Libraries ?? []).Where(l => l?.Id is not null).Select(l => new BookLibrary(l!.Id!, l.Name ?? ""))],
            [.. (saved.Books ?? []).Where(b => b?.Id is not null && b.Library is not null).Select(b => new BookSummary(b!.Id!, b.Library!, b.Title ?? "")
            {
                Subtitle = b.Subtitle,
                Authors = b.Authors ?? [],
                Narrators = b.Narrators ?? [],
                Series = b.Series,
                Sequence = b.Sequence,
                Duration = b.DurationMs is > 0 and < 1L << 40 and var ms ? TimeSpan.FromMilliseconds(ms) : null,
                CoverTag = b.CoverTag,
                AddedAt = b.AddedAt,
                HeardFraction = b.Heard,
            })],
            (saved.Hidden ?? []).ToHashSet());

    public void Save(BookListing listing) => _file.Save(new SavedBooks
    {
        Libraries = [.. listing.Libraries.Select(l => new SavedLibrary { Id = l.Id, Name = l.Name })],
        Books = [.. listing.Books.Select(b => new SavedBook
        {
            Id = b.Id,
            Library = b.LibraryId,
            Title = b.Title,
            Subtitle = b.Subtitle,
            Authors = b.Authors.Count == 0 ? null : [.. b.Authors],
            Narrators = b.Narrators.Count == 0 ? null : [.. b.Narrators],
            Series = b.Series,
            Sequence = b.Sequence,
            DurationMs = (long?)b.Duration?.TotalMilliseconds,
            CoverTag = b.CoverTag,
            AddedAt = b.AddedAt,
            Heard = b.HeardFraction,
        })],
        Hidden = listing.Hidden.Count == 0 ? null : [.. listing.Hidden],
    });
}

/// <summary>This installation's id for the servers' lists of devices, in
/// <c>audiobooks/device.json</c>: random, so it says nothing of the computer.</summary>
internal static class DeviceIdStore
{
    public static string Load(string directory)
    {
        var file = new VersionedFile<SavedDevice>(
            Path.Combine(directory, "device.json"), SavedDevice.CurrentVersion, AudiobookJsonContext.Default.SavedDevice, "audiobooks");
        if (file.Load()?.DeviceId is { Length: > 0 } known)
            return known;
        var made = Guid.NewGuid().ToString();
        try
        {
            file.Save(new SavedDevice { DeviceId = made });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another one at the next start; the server only lists one more device.
        }
        return made;
    }
}

internal sealed class SavedBooks : IVersioned
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<SavedLibrary?>? Libraries { get; set; }
    public List<SavedBook?>? Books { get; set; }
    public List<string>? Hidden { get; set; }
}

internal sealed class SavedLibrary
{
    public string? Id { get; set; }
    public string? Name { get; set; }
}

internal sealed class SavedBook
{
    public string? Id { get; set; }
    public string? Library { get; set; }
    public string? Title { get; set; }
    public string? Subtitle { get; set; }
    public List<string>? Authors { get; set; }
    public List<string>? Narrators { get; set; }
    public string? Series { get; set; }
    public string? Sequence { get; set; }
    public long? DurationMs { get; set; }
    public string? CoverTag { get; set; }
    public DateTimeOffset? AddedAt { get; set; }
    public double? Heard { get; set; }
}

internal sealed class SavedDevice : IVersioned
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public string? DeviceId { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SavedBooks))]
[JsonSerializable(typeof(SavedDevice))]
internal sealed partial class AudiobookJsonContext : JsonSerializerContext;
