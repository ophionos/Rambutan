using System.Text.Json.Serialization;
using Rambutan.Core.Spoken;

namespace Rambutan.Spoken;

/// <summary>The listening places, in <c>spoken-places.json</c> in the profile's folder.</summary>
public sealed class SpokenPlaceStore(string dataDirectory) : ISpokenPlaceStore
{
    private readonly VersionedFile<SavedPlaces> _file = new(
        Path.Combine(dataDirectory, "spoken-places.json"), SavedPlaces.CurrentVersion,
        SpokenPlacesJsonContext.Default.SavedPlaces, "spoken");

    public IReadOnlyList<SpokenPlace> Load() =>
        [.. (_file.Load()?.Places ?? []).Select(ToPlace).OfType<SpokenPlace>()];

    public void Save(IReadOnlyList<SpokenPlace> places) => _file.Save(new SavedPlaces
    {
        Places = [.. places.Select(p => new SavedPlace
        {
            Id = p.Id,
            PositionMs = (long)p.Position.TotalMilliseconds,
            DurationMs = (long?)p.Duration?.TotalMilliseconds,
            Finished = p.IsFinished,
            ChangedAt = p.ChangedAt,
            SyncedAt = p.SyncedAt,
            UnsentMs = p.Unsent > TimeSpan.Zero ? (long)p.Unsent.TotalMilliseconds : null,
        })],
    });

    private static SpokenPlace? ToPlace(SavedPlace? p) =>
        p is null || !SpokenIds.IsSpoken(p.Id) || Time(p.PositionMs) is not { } position
            ? null
            : new SpokenPlace(p.Id!, position, Time(p.DurationMs), p.Finished, p.ChangedAt)
            {
                SyncedAt = p.SyncedAt, Unsent = Time(p.UnsentMs) ?? TimeSpan.Zero,
            };

    private static TimeSpan? Time(long? ms) =>
        ms is >= 0 and < 1L << 40 ? TimeSpan.FromMilliseconds(ms.Value) : null;
}

internal sealed class SavedPlaces : IVersioned
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;
    public List<SavedPlace?>? Places { get; set; }
}

internal sealed class SavedPlace
{
    public string? Id { get; set; }
    public long PositionMs { get; set; }
    public long? DurationMs { get; set; }
    public bool Finished { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
    public long? UnsentMs { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SavedPlaces))]
internal sealed partial class SpokenPlacesJsonContext : JsonSerializerContext;
