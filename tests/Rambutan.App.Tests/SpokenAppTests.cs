using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rambutan.App.Services;
using Rambutan.Core.Models;
using Rambutan.Core.Playback;
using Rambutan.Integrations;
using Rambutan.Spoken.Audiobooks;
using Xunit;

namespace Rambutan.App.Tests;

public class SpokenAppTests
{
    private static TrackInfo Track(string id) => new() { VideoId = id, Title = id, Artists = [] };

    [Fact]
    public void Music_listeners_never_hear_of_speech()
    {
        var hub = new PlaybackListenerHub();
        var all = new Listener();
        var music = new Listener();
        hub.Add(all);
        hub.AddMusic(music);

        hub.OnNowPlayingChanged(Track("dQw4w9WgXcQ"));
        hub.OnNowPlayingChanged(Track("podcast:a:b"));
        hub.OnStateChanged(PlaybackState.Playing);
        hub.OnProgress(TimeSpan.FromSeconds(5), null);
        hub.OnNowPlayingChanged(Track("audiobook:a:b"));
        hub.OnNowPlayingChanged(Track("dQw4w9WgXcQ"));
        hub.OnProgress(TimeSpan.FromSeconds(1), null);

        Assert.Equal(["dQw4w9WgXcQ", "none", "dQw4w9WgXcQ", "at 1"], music.Heard);
        Assert.Equal(["dQw4w9WgXcQ", "podcast:a:b", "Playing", "at 5", "audiobook:a:b", "dQw4w9WgXcQ", "at 1"], all.Heard);
    }

    [Fact]
    public void Servers_come_back_from_the_vault_and_no_servers_leave_nothing()
    {
        var folder = Directory.CreateTempSubdirectory("rambutan-vault").FullName;
        try
        {
            var vault = new AudiobookServerVault(folder);
            var servers = new[]
            {
                new AudiobookServer(AudiobookServerKind.Audiobookshelf, new Uri("https://a.example/abs"), "me")
                    { AccessToken = "a", RefreshToken = "r" },
                new AudiobookServer(AudiobookServerKind.BookOrbit, new Uri("http://10.0.0.2:3000/"), "me") { ApiKey = "bok_1" },
            };
            Assert.True(vault.Save(servers));
            Assert.Equal(servers, new AudiobookServerVault(folder).Load());

            Assert.True(vault.Save([]));
            Assert.Empty(new AudiobookServerVault(folder).Load());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Listener : IPlaybackListener
    {
        public List<string> Heard { get; } = [];
        public void OnNowPlayingChanged(TrackInfo? track) => Heard.Add(track?.VideoId ?? "none");
        public void OnStateChanged(PlaybackState state) => Heard.Add(state.ToString());
        public void OnProgress(TimeSpan position, TimeSpan? duration) => Heard.Add($"at {position.TotalSeconds:0}");
    }
}
