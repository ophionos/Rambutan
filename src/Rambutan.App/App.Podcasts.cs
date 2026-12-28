using System;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Rambutan.App.Services;
using Rambutan.App.Services.Demo;
using Rambutan.App.ViewModels;
using Rambutan.Core.Playback;
using Rambutan.Core.Queue;
using Rambutan.Core.Spoken;

namespace Rambutan.App;

// The podcasts' composition, and what their switch turns on and off.
public partial class App
{
    private static void AddPodcasts(IServiceCollection services, string dataDir, string version)
    {
        services.AddSingleton(sp =>
        {
            var queue = sp.GetRequiredService<QueueModel>();
            var demo = Demo is null ? null
                : new DemoPodcastHandler(Demo, Path.Combine(dataDir, "cache", "demo-podcasts"));
            return PodcastService.Create(
                dataDir, version, sp.GetRequiredService<SpokenPlaces>(),
                () => queue.Items.Select(t => t.VideoId), PodcastTexts.Problem,
                demo, demo is null ? null : demo.StreamAsync);
        });
        services.AddSingleton<ISpokenSource>(sp => sp.GetRequiredService<PodcastService>().Source);
        services.AddSingleton(sp => new PodcastActionsViewModel(
            sp.GetRequiredService<PodcastService>(), sp.GetRequiredService<SpokenPlaces>(),
            sp.GetRequiredService<PlaybackCoordinator>(), sp.GetRequiredService<TrackActionsViewModel>(),
            sp.GetRequiredService<NavigationService>()));
        services.AddSingleton<PodcastsPageViewModel>();
    }

    private void SetupPodcasts(MainViewModel main)
    {
        var podcasts = _services!.GetRequiredService<PodcastService>();
        var actions = _services!.GetRequiredService<PodcastActionsViewModel>();
        var coordinator = _services!.GetRequiredService<PlaybackCoordinator>();
        var navigation = _services!.GetRequiredService<NavigationService>();
        var network = _services!.GetRequiredService<NetworkStatus>();
        var queue = _services!.GetRequiredService<QueueViewModel>();
        actions.OpenInBrowser = OpenInBrowserAsync;
        Controls.PodcastMenu.Actions = actions;
        Converters.ArtworkConverter.Hides = podcasts.HidesCover;
        navigation.PodcastsPage = () => _services!.GetRequiredService<PodcastsPageViewModel>();

        // An episode downloaded or removed offline changes what the queue can play.
        podcasts.Downloads.Changed += id =>
        {
            if (network.IsOffline && (id is null || podcasts.Downloads.StateOf(id).Kind
                    is Spoken.Podcasts.EpisodeDownloadKind.Downloaded or Spoken.Podcasts.EpisodeDownloadKind.None))
                Dispatcher.UIThread.Post(() => _ = queue.UpdateAvailabilityAsync());
        };
        podcasts.EnabledChanged += () =>
        {
            main.ShowsPodcasts = podcasts.IsEnabled;
            if (podcasts.IsEnabled)
                return;
            if (coordinator.NowPlaying is { } playing && SpokenIds.IsPodcast(playing.VideoId))
                coordinator.Stop();
            _services!.GetRequiredService<PodcastsPageViewModel>().Leave();
            navigation.RemovePages(p => p is PodcastsPageViewModel or PodcastShowPageViewModel or EpisodePageViewModel);
        };
        podcasts.SetEnabled(_services!.GetRequiredService<AppSettings>().PodcastsEnabled);
    }
}
