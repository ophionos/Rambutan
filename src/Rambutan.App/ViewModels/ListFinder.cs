using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.Core.Lists;

namespace Rambutan.App.ViewModels;

/// <summary>An order in the sort menu.</summary>
public sealed record SortChoice(ListSort Sort, string Name, bool IsCurrent);

/// <summary>
/// The filter and the order of a page's long list, and what the list shows for
/// them (<see cref="ListFinder{T}.Shown"/>). It lives as long as the page's view
/// model and is saved nowhere, so Back finds it and a new visit doesn't.
/// UI thread only, except the matching.
/// </summary>
public abstract partial class ListFinder : ObservableObject
{
    /// <summary>How long the filter rests before the list follows it.</summary>
    internal static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(100);

    private readonly Func<bool> _hasMore;
    private readonly Func<CancellationToken, Task>? _loadRest;
    private CancellationTokenSource? _rest;
    private bool _suspended;
    private Task _run = Task.CompletedTask;
    private int _asked;
    private bool _typed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuery), nameof(IsActive))]
    private string _text = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortName), nameof(IsSorted), nameof(IsActive))]
    private ListSort _sort;

    /// <summary>The list has rows at all, so there is something to find.</summary>
    [ObservableProperty] private bool _hasRows;

    /// <summary>The list shows rows: Play has something to play.</summary>
    [ObservableProperty] private bool _hasShown;

    /// <summary>The pages not loaded yet are being loaded for the filter or the order.</summary>
    [ObservableProperty] private bool _isLoadingRest;

    /// <summary>Nothing matches so far, and pages are still loading.</summary>
    [ObservableProperty] private bool _isLooking;

    /// <summary>Nothing in the whole list matches.</summary>
    [ObservableProperty] private bool _isNothing;

    /// <summary>Nothing matches in what is loaded, and the rest couldn't be.</summary>
    [ObservableProperty] private bool _isNothingLoaded;

    /// <summary>"12 of 340 shown", or that the rest is loading; empty without a
    /// filter. Read out politely, so it doesn't count while pages arrive.</summary>
    [ObservableProperty] private string _status = "";

    /// <summary>The playlist's own number for each row shown, for
    /// <see cref="Rambutan.App.Controls.RowNumber"/>; null when a row's place is its number.</summary>
    [ObservableProperty] private IReadOnlyList<int>? _numbers;

    protected ListFinder(IReadOnlyList<ListSort> sorts, Func<bool>? hasMore, Func<CancellationToken, Task>? loadRest)
    {
        Sorts = sorts;
        _hasMore = hasMore ?? (static () => false);
        _loadRest = loadRest;
        Strings.WhenChanged(this, static f =>
        {
            f.OnPropertyChanged(nameof(SortName));
            f.UpdateOutcome();
        });
    }

    /// <summary>The orders offered, the list's own first.</summary>
    public IReadOnlyList<ListSort> Sorts { get; }

    public bool CanSort => Sorts.Count > 1;

    public bool HasQuery => !string.IsNullOrWhiteSpace(Text);

    public bool IsSorted => Sort != ListSort.Default;

    /// <summary>The list shows something else than its own rows in their own order.</summary>
    public bool IsActive => HasQuery || IsSorted;

    public string SortName => NameOf(Sort);

    /// <summary>The sort menu's entries, as they are now.</summary>
    public IReadOnlyList<SortChoice> Choices => Sorts.Select(s => new SortChoice(s, NameOf(s), s == Sort)).ToList();

    private static string NameOf(ListSort sort) => sort switch
    {
        ListSort.Title => Strings.Get("find.sort.title"),
        ListSort.Artist => Strings.Get("find.sort.artist"),
        ListSort.Album => Strings.Get("find.sort.album"),
        ListSort.Duration => Strings.Get("find.sort.duration"),
        ListSort.Newest => Strings.Get("find.sort.newest"),
        _ => Strings.Get("find.sort.default"),
    };

    /// <summary>The filter, the order, or the rows shown changed.</summary>
    public event Action? Changed;

    /// <summary>The list shows other rows for a new filter or order, so its old
    /// place means nothing: the view goes to the top.</summary>
    public event Action? Replaced;

    protected void RaiseReplaced() => Replaced?.Invoke();

    /// <summary>Ends when the list shows what was asked for last (not when the
    /// pages still loading are in).</summary>
    internal Task Settled => _run;

    [RelayCommand]
    private void Clear() => Text = "";

    partial void OnTextChanged(string value) => Follow(typed: true);

    partial void OnSortChanged(ListSort value) => Follow(typed: false);

    private void Follow(bool typed)
    {
        if (IsActive)
        {
            Ask(typed);
            Continue();
        }
        else
        {
            _asked++;
            StopRest();
            ShowAll();
            RaiseReplaced();
        }
        Changed?.Invoke();
    }

    /// <summary>The source's rows changed.</summary>
    protected void OnRowsChanged()
    {
        HasRows = SourceCount > 0;
        if (IsActive)
            Ask(typed: false);
        else
            UpdateOutcome();
    }

    /// <summary>The page is on screen again: goes on where <see cref="Suspend"/> stopped.</summary>
    public void Resume()
    {
        _suspended = false;
        Continue();
    }

    /// <summary>
    /// Loads the pages not loaded yet, while a filter or an order needs them.
    /// The page calls it too when a page that had failed is in; while it runs,
    /// with nothing to load or off screen, it does nothing.
    /// </summary>
    public void Continue()
    {
        if (IsActive && !_suspended && _rest is null && _loadRest is not null && _hasMore())
            _ = LoadRestAsync(_loadRest);
        UpdateOutcome();
    }

    /// <summary>The page left the screen: no further page is asked for.</summary>
    public void Suspend()
    {
        _suspended = true;
        StopRest();
    }

    private void StopRest()
    {
        _rest?.Cancel();
        _rest = null;
        IsLoadingRest = false;
    }

    private async Task LoadRestAsync(Func<CancellationToken, Task> load)
    {
        using var rest = new CancellationTokenSource();
        _rest = rest;
        IsLoadingRest = true;
        try
        {
            await load(rest.Token);
        }
        finally
        {
            // Stopped, or started again since: this one's end says nothing.
            if (ReferenceEquals(_rest, rest))
            {
                _rest = null;
                IsLoadingRest = false;
                UpdateOutcome();
            }
        }
    }

    private void Ask(bool typed)
    {
        _asked++;
        _typed = typed;
        if (_run.IsCompleted)
            _run = RunAsync();
    }

    // One at a time; whatever is asked meanwhile makes it go round again.
    private async Task RunAsync()
    {
        while (true)
        {
            var asked = _asked;
            // Without a rest, still not at once: a page's rows come one by one.
            if (_typed)
                await Task.Delay(Debounce);
            else
                await Task.Yield();
            if (asked != _asked)
                continue;
            if (IsActive)
            {
                var apply = await FindAsync(Text, Sort);
                if (asked != _asked)
                    continue;
                apply();
            }
            _typed = false;
            if (asked == _asked)
                break;
        }
        // The outcome waits for the run to be over: see UpdateOutcome.
        _settledAt = _asked;
        UpdateOutcome();
        Changed?.Invoke();
    }

    private int _settledAt;

    protected abstract int SourceCount { get; }

    protected abstract int ShownCount { get; }

    protected abstract void ShowAll();

    /// <summary>Matches off the UI thread; what it returns shows the result.</summary>
    protected abstract Task<Action> FindAsync(string text, ListSort sort);

    /// <summary>Says how the find went. While a run is under way the last
    /// outcome stays: the rows of a page just loaded may still match.</summary>
    protected void UpdateOutcome()
    {
        HasRows = SourceCount > 0;
        HasShown = ShownCount > 0;
        if (!IsActive)
            _settledAt = _asked;
        if (_settledAt != _asked)
            return;
        var nothing = HasQuery && HasRows && ShownCount == 0;
        // Left mid-way, it goes on when the page is shown again.
        var more = _loadRest is not null && _hasMore();
        IsLooking = nothing && (IsLoadingRest || (more && _suspended));
        IsNothingLoaded = nothing && !IsLooking && more;
        IsNothing = nothing && !IsLooking && !more;
        Status = IsActive && IsLoadingRest ? Strings.Get("find.loadingRest")
            : HasQuery && HasRows ? Strings.Format("find.shown", ("count", ShownCount), ("total", SourceCount))
            : "";
    }
}

/// <summary>A <see cref="ListFinder"/> over a page's rows.</summary>
public sealed class ListFinder<T> : ListFinder where T : class
{
    private readonly ObservableCollection<T> _source;
    private readonly Func<T, ListKeys> _keys;
    private IReadOnlyList<T> _shown;
    private (string Text, ListSort Sort) _showing = ("", ListSort.Default);

    /// <param name="keys">Read off the UI thread, so only from what a row never changes.</param>
    /// <param name="hasMore">Whether pages of the list aren't loaded yet.</param>
    /// <param name="loadRest">Loads them, page by page, until none is left, one
    /// fails or it is cancelled.</param>
    public ListFinder(
        ObservableCollection<T> source, Func<T, ListKeys> keys, IReadOnlyList<ListSort> sorts,
        Func<bool>? hasMore = null, Func<CancellationToken, Task>? loadRest = null)
        : base(sorts, hasMore, loadRest)
    {
        _source = source;
        _keys = keys;
        _shown = source;
        source.CollectionChanged += (_, _) => OnRowsChanged();
        UpdateOutcome();
    }

    /// <summary>What the list shows, and what plays from it: the page's own rows
    /// while nothing is filtered or sorted, so their edits show as ever, else a
    /// list of its own that takes their place in one change.</summary>
    public IReadOnlyList<T> Shown
    {
        get => _shown;
        private set => SetProperty(ref _shown, value);
    }

    protected override int SourceCount => _source.Count;

    protected override int ShownCount => Shown.Count;

    protected override void ShowAll()
    {
        _showing = ("", ListSort.Default);
        Shown = _source;
        Numbers = null;
        UpdateOutcome();
    }

    protected override async Task<Action> FindAsync(string text, ListSort sort)
    {
        var rows = _source.ToArray();
        var found = await Task.Run(() => ListArrangement.Arrange(rows, _keys, text, sort));
        return () => Show(Array.ConvertAll(found, i => rows[i]), Array.ConvertAll(found, i => i + 1), (text, sort));
    }

    private void Show(T[] rows, int[] numbers, (string Text, ListSort Sort) showing)
    {
        var same = _showing == showing;
        _showing = showing;
        // The same find over changed rows (a page more, a row removed) keeps the
        // rows that stay, and with them the focus and the scroll position.
        if (!same || Shown is not AvaloniaList<T> shown || !TryEdit(shown, rows))
        {
            Shown = new AvaloniaList<T>(rows);
            if (!same)
                RaiseReplaced();
        }
        Numbers = numbers;
    }

    /// <summary>Edits <paramref name="shown"/> into <paramref name="wanted"/> by
    /// taking out the rows that went and putting in the new ones, in runs; false,
    /// with nothing changed, when the rows that stay changed places.</summary>
    internal static bool TryEdit(AvaloniaList<T> shown, IReadOnlyList<T> wanted)
    {
        var wantedRows = new HashSet<T>(wanted, ReferenceEqualityComparer.Instance);
        var staying = shown.Where(wantedRows.Contains).ToList();
        var next = 0;
        foreach (var row in wanted)
        {
            if (next < staying.Count && ReferenceEquals(staying[next], row))
                next++;
        }
        if (next < staying.Count)
            return false;

        for (var i = shown.Count - 1; i >= 0; i--)
        {
            if (wantedRows.Contains(shown[i]))
                continue;
            var last = i;
            while (i > 0 && !wantedRows.Contains(shown[i - 1]))
                i--;
            shown.RemoveRange(i, last - i + 1);
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && ReferenceEquals(shown[i], wanted[i]))
                continue;
            var first = i;
            while (i + 1 < wanted.Count && (first >= shown.Count || !ReferenceEquals(shown[first], wanted[i + 1])))
                i++;
            shown.InsertRange(first, wanted.Skip(first).Take(i - first + 1).ToList());
        }
        return true;
    }
}
