using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.ViewModels;

/// <summary>Settings → Podcasts: the switch, which says what is sent and to whom, and
/// the space the downloaded episodes take.</summary>
public sealed partial class PodcastSettingsViewModel : ViewModelBase
{
    private readonly AppSettings _app;
    private readonly EpisodeDownloads _downloads;
    private readonly Action<bool> _apply;
    private readonly Action _persist;

    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private string _used = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveAllCommand))]
    private bool _hasDownloads;

    /// <summary>What the last Remove all left behind; null when nothing.</summary>
    [ObservableProperty] private string? _removeResult;

    /// <summary>Set by the view: asks to confirm (message, accept label).</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <param name="apply">Turns the feature on or off now.</param>
    /// <param name="post">Runs a refresh on the UI thread; tests pass their own.</param>
    public PodcastSettingsViewModel(
        AppSettings app, EpisodeDownloads downloads, Action<bool> apply, Action persist, Action<Action>? post = null)
    {
        _app = app;
        _downloads = downloads;
        _apply = apply;
        _persist = persist;
        _isEnabled = app.PodcastsEnabled;
        post ??= action => Dispatcher.UIThread.Post(action);
        var weak = new WeakReference<PodcastSettingsViewModel>(this);
        var last = downloads.Used;
        downloads.Changed += OnChanged;
        Refresh();
        // Off since the start, nothing has read the folder yet.
        if (!app.PodcastsEnabled)
            _ = downloads.ScanAsync();

        void OnChanged(string? _)
        {
            if (!weak.TryGetTarget(out var vm))
            {
                downloads.Changed -= OnChanged;
                return;
            }
            // Each per cent of a running download comes here too.
            if (downloads.Used is var used && used == last)
                return;
            last = used;
            post(vm.Refresh);
        }
    }

    private void Refresh()
    {
        var (count, bytes) = _downloads.Used;
        HasDownloads = count > 0;
        Used = count == 0 ? Strings.Get("settings.podcasts.noDownloads")
            : Strings.Format("settings.podcasts.used", ("count", count), ("size", PodcastTexts.Size(bytes)));
    }

    partial void OnIsEnabledChanged(bool value)
    {
        _app.PodcastsEnabled = value;
        _apply(value);
        _persist();
    }

    [RelayCommand(CanExecute = nameof(HasDownloads))]
    private async Task RemoveAllAsync()
    {
        RemoveResult = null;
        if (Confirm is null || !await Confirm(
                Strings.Get("settings.podcasts.removeConfirm"), Strings.Get("settings.podcasts.removeAccept")))
            return;
        var left = await Task.Run(() => _downloads.RemoveAll());
        RemoveResult = left > 0 ? Strings.Format("settings.podcasts.removeFailed", ("count", left)) : null;
        Refresh();
    }
}
