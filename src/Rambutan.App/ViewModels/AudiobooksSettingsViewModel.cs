using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rambutan.App.Localization;
using Rambutan.App.Services;
using Rambutan.Spoken.Audiobooks;

namespace Rambutan.App.ViewModels;

/// <summary>A connected server's row.</summary>
public sealed record AudiobookServerRow(ConnectedServer Server)
{
    public string Title { get; } = Strings.Format("settings.audiobooks.server",
        ("kind", AudiobookText.KindName(Server.Kind)), ("server", Server.Name));

    public string State { get; } = Strings.Format(
        Server.NeedsSignIn ? "settings.audiobooks.stateSignIn" : "settings.audiobooks.stateSignedIn", ("user", Server.Username));

    public bool NeedsSignIn { get; } = Server.NeedsSignIn;
    public string SignInName { get; } = Strings.Format("settings.audiobooks.signInName", ("server", Server.Name));
    public string DisconnectName { get; } = Strings.Format("settings.audiobooks.disconnectName", ("server", Server.Name));
}

/// <summary>Settings → Audiobooks: the switch and the connected servers.</summary>
public partial class AudiobooksSettingsViewModel : ViewModelBase
{
    private readonly AudiobookFeature _feature;
    private readonly Action _persist;

    [ObservableProperty] private bool _isEnabled;

    [ObservableProperty] private IReadOnlyList<AudiobookServerRow> _servers = [];

    public AudiobooksSettingsViewModel(AudiobookFeature feature, Action persist, Action<Action>? post = null)
    {
        _feature = feature;
        _persist = persist;
        post ??= action => Dispatcher.UIThread.Post(action);
        _isEnabled = feature.IsEnabled;
        WeakListener.Listen(feature, this, static (f, h) => f.ServersChanged += h, static (f, h) => f.ServersChanged -= h,
            vm => post(vm.ShowServers));
        ShowServers();
    }

    /// <summary>Set by the view: opens the connect dialog, for a new server or to sign in
    /// to this one again.</summary>
    public Func<ConnectedServer?, Task>? ShowConnect { get; set; }

    /// <summary>Set by the view: asks to confirm (message, accept label).</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    private void ShowServers() => Servers = [.. _feature.Servers.All.Select(s => new AudiobookServerRow(s))];

    partial void OnIsEnabledChanged(bool value)
    {
        _ = _feature.SetEnabledAsync(value);
        _persist();
    }

    [RelayCommand]
    private Task ConnectAsync() => ShowConnect?.Invoke(null) ?? Task.CompletedTask;

    [RelayCommand]
    private Task SignInAsync(AudiobookServerRow row) => ShowConnect?.Invoke(row.Server) ?? Task.CompletedTask;

    [RelayCommand]
    private async Task DisconnectAsync(AudiobookServerRow row)
    {
        if (Confirm is null || !await Confirm(
                Strings.Format("settings.audiobooks.disconnectConfirm", ("server", row.Server.Name)),
                Strings.Get("settings.audiobooks.disconnect")))
            return;
        await _feature.DisconnectAsync(row.Server);
    }

    public ConnectAudiobooksViewModel NewConnect(ConnectedServer? again) => new(_feature, again);
}
