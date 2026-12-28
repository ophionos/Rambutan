using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Rambutan.App.Converters;
using Rambutan.App.Localization;
using Rambutan.Core.Audiobooks;
using Rambutan.Core.Models;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.ViewModels;

/// <summary>One book in the grid. Its cover is asked for when the card is first shown.</summary>
public sealed class BookCardViewModel(AudiobookActions actions, ConnectedServer server, BookSummary book) : ObservableObject
{
    private bool _isAsked;

    public AudiobookActions Actions => actions;
    public ConnectedServer Server => server;
    public BookSummary Book => book;
    public string Id { get; } = server.IdOf(book.Id);
    public string Title => book.Title;
    public string Authors => book.AuthorLine;
    public TrackInfo Track => BookTracks.ToTrack(server.Key, book);

    private SpokenPlace? Place => actions.Feature.Places.Find(Id);

    /// <summary>The cover's file, never its address on the server; null draws the placeholder.</summary>
    public string? CoverUrl
    {
        get
        {
            if (!_isAsked)
            {
                _isAsked = true;
                actions.Feature.Covers.Request(Id);
            }
            return actions.Feature.Covers.PathFor(Id) is { } path ? new Uri(path).AbsoluteUri : null;
        }
    }

    public bool IsFinished => Place?.IsFinished ?? book.HeardFraction >= 1;

    /// <summary>The bar under the cover: shown for a book begun and not finished.</summary>
    public double Fraction =>
        Place is { } place ? place.IsStarted ? WithLength(place).Fraction : 0
        : IsFinished ? 0 : book.HeardFraction ?? 0;

    public bool IsBegun => Fraction > 0;

    /// <summary>What is left of a book begun, "Finished", or its length.</summary>
    public string Status =>
        IsFinished ? Strings.Get("audiobooks.finished")
        : Place is { IsStarted: true } place && WithLength(place).Remaining is { } left ? Strings.Format("audiobooks.left", ("time", DurationFormat.Total(left)))
        : book.Duration is { } length ? DurationFormat.Total(length)
        : "";

    public string Name => string.Join(", ", new[] { Title, Authors, Status }.WhereNotEmpty());

    public string PlayName => Strings.Format("common.playNamed", ("value", Title));

    private SpokenPlace WithLength(SpokenPlace place) => place.Duration is null ? place with { Duration = book.Duration } : place;

    /// <summary>The place or the cover changed.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);
}

internal static class TextLists
{
    public static System.Collections.Generic.IEnumerable<string> WhereNotEmpty(this System.Collections.Generic.IEnumerable<string?> texts)
    {
        foreach (var text in texts)
        {
            if (!string.IsNullOrEmpty(text))
                yield return text;
        }
    }
}
