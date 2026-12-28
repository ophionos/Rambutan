using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Rambutan.Core.Diagnostics;
using Rambutan.Core.Models;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.App.Services;

/// <summary>The podcasts' parts and their switch: while it is off, none of them asks
/// anything of anyone.</summary>
public sealed class PodcastService(
    PodcastLibrary library, EpisodeDownloads downloads, PodcastDirectory directory, PodcastSource source) : IDisposable
{
    public PodcastLibrary Library { get; } = library;
    public EpisodeDownloads Downloads { get; } = downloads;
    public PodcastDirectory Directory { get; } = directory;
    public PodcastSource Source { get; } = source;

    public bool IsEnabled { get; private set; }

    /// <summary>On the thread that called <see cref="SetEnabled"/>.</summary>
    public event Action? EnabledChanged;

    public static PodcastService Create(
        string dataDirectory, string version, SpokenPlaces places, Func<System.Collections.Generic.IEnumerable<string>> queued,
        Func<EpisodeProblem, string> words, HttpMessageHandler? handler = null,
        Func<string, Core.Podcasts.Episode, System.Threading.CancellationToken, Task<Core.Playback.ResolvedMedia>>? stream = null)
    {
        var agent = $"Rambutan/{version}";
        var web = new PodcastWeb(PodcastWeb.CreateClient(handler), agent);
        var client = new PodcastFeedClient(web);
        var downloads = new EpisodeDownloads(dataDirectory, web, client);
        var library = new PodcastLibrary(new PodcastStore(dataDirectory), client, places, downloads.IsDownloaded, queued);
        return new(library, downloads, new PodcastDirectory(web),
            new PodcastSource(library, downloads, client, agent, words, stream));
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled == IsEnabled)
            return;
        IsEnabled = enabled;
        if (enabled)
        {
            _ = StartAsync();
        }
        else
        {
            Library.Stop();
            Downloads.Stop();
        }
        EnabledChanged?.Invoke();
    }

    private async Task StartAsync()
    {
        try
        {
            await Library.StartAsync();
            if (IsEnabled)
                await Downloads.StartAsync(id => Library.FindEpisode(id)?.Episode);
            // Of a show left as the app closed, whose Undo would have kept them.
            if (Library.ListIsWhole)
            {
                foreach (var show in Downloads.ShowKeys.Where(k => Library.Find(k) is not { IsFollowed: true }))
                    Downloads.RemoveAll(show);
            }
            // Turned off again while the disk was read.
            if (!IsEnabled)
                Downloads.Stop();
        }
        catch (Exception ex)
        {
            AppLog.Write("podcasts", $"couldn't start: {ex.Message}");
        }
    }

    /// <summary>Whether a track's cover must not be asked for: an episode still in the
    /// queue though podcasts are off.</summary>
    public bool HidesCover(string id) => !IsEnabled && SpokenIds.IsPodcast(id);

    /// <summary>The track as other programs may see it (<see cref="HidesCover"/>).</summary>
    public TrackInfo Shown(TrackInfo track) =>
        HidesCover(track.VideoId) ? track with { ThumbnailUrl = null } : track;

    public void Dispose()
    {
        Library.Dispose();
        Downloads.Dispose();
    }
}
