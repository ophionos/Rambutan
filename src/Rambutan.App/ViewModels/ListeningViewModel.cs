using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Controls;
using Rambutan.App.Localization;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Core.Spoken;

namespace Rambutan.App.ViewModels;

/// <summary>
/// What the player bar and the fullscreen controls offer for an episode or a book in
/// place of the music's (skip, speed, chapters), and the sleep timer, which both have.
/// </summary>
public sealed partial class ListeningViewModel : ViewModelBase
{
    public static readonly TimeSpan SkipBackBy = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan SkipForwardBy = TimeSpan.FromSeconds(30);

    private static readonly double[] Speeds = [0.8, 0.9, 1, 1.1, 1.2, 1.3, 1.4, 1.5, 1.75, 2, 2.5, 3];
    private static readonly int[] SleepMinutes = [5, 15, 30, 45, 60, 90];

    private readonly PlaybackCoordinator? _coordinator;
    private readonly SleepTimer? _sleep;
    private readonly DispatcherTimer? _tick;
    private TrackInfo? _track;
    private TimeSpan _position;
    private int _sleepMinutes;

    /// <summary>The shown track is an episode or a book.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsChapters))]
    private bool _isSpeech;

    /// <summary>The chapter that plays; null without chapters or before the first.</summary>
    [ObservableProperty] private string? _chapter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsChapters))]
    private bool _hasChapters;

    public bool ShowsChapters => IsSpeech && HasChapters;

    public ListeningViewModel(PlaybackCoordinator? coordinator = null, SleepTimer? sleep = null)
    {
        _coordinator = coordinator;
        _sleep = sleep;
        Strings.WhenChanged(this, static vm => vm.OnPropertyChanged(string.Empty));
        if (coordinator is not null)
            coordinator.SpokenSpeedChanged += _ => Dispatcher.UIThread.Post(OnSpeedChanged);
        if (sleep is not null)
        {
            // Only its tip's minutes; it runs only while a time is set.
            _tick = new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) => OnPropertyChanged(nameof(SleepTip)));
            _tick.Stop();
            sleep.Changed += () => Dispatcher.UIThread.Post(OnSleepChanged);
        }
    }

    /// <summary>The user chose another speed, which is kept.</summary>
    public event Action? SpeedEdited;

    // ---- Speed ----

    public string SpeedLabel => Label(_coordinator?.SpokenSpeed ?? 1);

    public string SpeedTip => Strings.Format("player.speed", ("speed", SpeedLabel));

    public IReadOnlyList<Choice> SpeedChoices()
    {
        var now = _coordinator?.SpokenSpeed ?? 1;
        // One set elsewhere, that isn't among ours, still shows as the one that holds.
        return [.. Speeds.Append(now).Distinct().Order().Select(speed => new Choice(Label(speed), speed == now, () =>
        {
            if (_coordinator is null)
                return;
            _coordinator.SpokenSpeed = speed;
            OnSpeedChanged();
            SpeedEdited?.Invoke();
        }))];
    }

    private static string Label(double speed) => speed.ToString("0.##", CultureInfo.CurrentCulture) + "×";

    private void OnSpeedChanged()
    {
        OnPropertyChanged(nameof(SpeedLabel));
        OnPropertyChanged(nameof(SpeedTip));
    }

    // ---- Skipping and chapters ----

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SkipBack() => SkipAsync(-SkipBackBy);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SkipForward() => SkipAsync(SkipForwardBy);

    private Task SkipAsync(TimeSpan by)
    {
        if (_coordinator?.NowPlaying is null)
            return Task.CompletedTask;
        var to = _position + by;
        if (to < TimeSpan.Zero)
            to = TimeSpan.Zero;
        if (_coordinator.NowPlaying.Duration is { } length && to > length)
            to = length;
        // The next press counts from here, not from the last report.
        _position = to;
        return _coordinator.SeekAsync(to);
    }

    public IReadOnlyList<Choice> ChapterChoices()
    {
        if (_track is not { } track || _coordinator is not { } coordinator)
            return [];
        var chapters = coordinator.Spoken?.ChaptersOf(track) ?? [];
        var current = Chapters.IndexAt(chapters, _position);
        return [.. chapters.Select((chapter, i) => new Choice(
            chapter.Title, i == current,
            // Not loaded yet (a queue from the last run): it starts there.
            () => _ = coordinator.NowPlaying is null
                ? coordinator.JumpToAsync(coordinator.Queue.CurrentIndex, chapter.Start)
                : coordinator.SeekAsync(chapter.Start),
            PlayerBarViewModel.FormatTime(chapter.Start)))];
    }

    /// <summary>The track the bar shows changed.</summary>
    public void Show(TrackInfo? track, TimeSpan position)
    {
        _track = track;
        IsSpeech = SpokenIds.IsSpoken(track?.VideoId);
        OnPosition(position);
    }

    public void OnPosition(TimeSpan position)
    {
        _position = position;
        // Asked again each time: they can come after the audio (a chapters file).
        var chapters = IsSpeech && _track is { } track ? _coordinator?.Spoken?.ChaptersOf(track) ?? [] : [];
        HasChapters = chapters.Count > 0;
        var index = Chapters.IndexAt(chapters, position);
        Chapter = index < 0 ? null : chapters[index].Title;
    }

    // ---- Sleep timer ----

    public bool IsSleepOn => _sleep is { Mode: not SleepMode.Off };

    public string SleepTip => _sleep?.Mode switch
    {
        SleepMode.Time => Strings.Format("player.sleep.left",
            ("minutes", (int)Math.Ceiling((_sleep.Remaining ?? TimeSpan.Zero).TotalMinutes))),
        SleepMode.EndOfTrack => Strings.Get("player.sleep.atTrackEnd"),
        SleepMode.EndOfChapter => Strings.Get("player.sleep.atChapterEnd"),
        _ => Strings.Get("player.sleep.off"),
    };

    public IReadOnlyList<Choice> SleepChoices()
    {
        if (_sleep is not { } sleep)
            return [];
        var mode = sleep.Mode;
        var choices = new List<Choice> { new(Strings.Get("player.sleep.chooseOff"), mode is SleepMode.Off, sleep.Off) };
        choices.AddRange(SleepMinutes.Select(minutes => new Choice(
            Strings.Format("player.sleep.minutes", ("minutes", minutes)),
            mode is SleepMode.Time && _sleepMinutes == minutes,
            () =>
            {
                _sleepMinutes = minutes;
                sleep.SleepAfter(TimeSpan.FromMinutes(minutes));
            })));
        if (ShowsChapters)
            choices.Add(new(Strings.Get("player.sleep.endOfChapter"), mode is SleepMode.EndOfChapter, sleep.SleepAtEndOfChapter));
        choices.Add(new(
            Strings.Get(SpokenIds.IsAudiobook(_track?.VideoId) ? "player.sleep.endOfBook"
                : IsSpeech ? "player.sleep.endOfEpisode"
                : "player.sleep.endOfTrack"),
            mode is SleepMode.EndOfTrack, sleep.SleepAtEndOfTrack));
        return choices;
    }

    private void OnSleepChanged()
    {
        if (_sleep?.Mode is SleepMode.Time)
            _tick?.Start();
        else
            _tick?.Stop();
        OnPropertyChanged(nameof(IsSleepOn));
        OnPropertyChanged(nameof(SleepTip));
    }
}
