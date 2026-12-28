using System.Net;
using System.Net.Sockets;
using System.Text;
using Rambutan.Core.Playback;

namespace Rambutan.Audio.Tests;

/// <summary>Real files over real HTTP; needs the ffmpeg libraries, as <see cref="FfmpegMediaFileReaderTests"/> does.</summary>
public class SpokenDecodeTests
{
    private const string NoLibav = "Needs the ffmpeg shared libraries.";
    private static readonly Dictionary<string, string> Token = new() { ["Authorization"] = "Bearer secret" };

    [Fact]
    public void Files_play_as_one_on_the_listed_timeline()
    {
        Assert.SkipUnless(Libav.Available, NoLibav);
        using var server = new Server();
        // The first file is 0.2 s shorter than listed: the second still starts at 1.2 s.
        MediaSegment[] files =
        [
            new(server.Url("/1.wav"), TimeSpan.Zero, TimeSpan.FromSeconds(1.2)),
            new(server.Url("/2.wav"), TimeSpan.FromSeconds(1.2), TimeSpan.FromSeconds(1)),
        ];

        using var whole = new BufferedTrack("", "book", segments: files, headers: Token);
        Assert.Equal(2.2, PlayOut(whole).TotalSeconds, 1);
        Assert.Null(whole.Error);
        Assert.Equal(TimeSpan.FromSeconds(2.2), whole.Duration);

        using var second = new BufferedTrack("", "book", TimeSpan.FromSeconds(1.7), segments: files, headers: Token);
        Assert.Equal(2.2, PlayOut(second).TotalSeconds, 1);
        Assert.All(server.Requests, r => Assert.Contains("Authorization: Bearer secret", r));
    }

    [Fact]
    public void A_token_never_follows_a_redirect()
    {
        Assert.SkipUnless(Libav.Available, NoLibav);
        using var elsewhere = new Server();
        using var server = new Server { RedirectTo = elsewhere.Url("/1.wav") };

        using var track = new BufferedTrack(server.Url("/1.wav"), "book", headers: Token);
        PlayOut(track);

        Assert.IsType<StreamOpenException>(track.Error);
        Assert.Empty(elsewhere.Requests);

        // A podcast's audio sends only the app's name, and most of it is behind redirects.
        using var open = new BufferedTrack(server.Url("/1.wav"), "episode",
            headers: new Dictionary<string, string> { ["User-Agent"] = "Test/1.0" });
        PlayOut(open);
        Assert.Null(open.Error);
        Assert.Contains("User-Agent: Test/1.0", Assert.Single(elsewhere.Requests));
    }

    /// <summary>On Windows the file it names could be on another computer, which is
    /// then sent the user's sign-in.</summary>
    [Fact]
    public void A_playlist_named_as_audio_opens_no_other_file()
    {
        Assert.SkipUnless(Libav.Available, NoLibav);
        var folder = Directory.CreateTempSubdirectory("rambutan-test-").FullName;
        try
        {
            var other = Path.Combine(folder, "other.wav");
            File.WriteAllBytes(other, Server.Wav());
            var concat = Path.Combine(folder, "concat.mp3");
            File.WriteAllText(concat, "ffconcat version 1.0\nfile other.wav\n");
            var dash = Path.Combine(folder, "dash.mp3");
            File.WriteAllText(dash, $"""
                <?xml version="1.0"?><MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static" mediaPresentationDuration="PT1S" profiles="urn:mpeg:dash:profile:isoff-on-demand:2011"><Period><AdaptationSet mimeType="audio/mp4" contentType="audio"><Representation id="1" bandwidth="64000" codecs="mp4a.40.2"><BaseURL>file://{other}</BaseURL></Representation></AdaptationSet></Period></MPD>
                """);

            foreach (var playlist in (string[])[concat, dash])
            {
                Assert.Throws<FfmpegException>(() => new FfmpegDecoder(playlist).Dispose());
                Assert.Null(new FfmpegMediaFileReader().Read(playlist));
            }
            new FfmpegDecoder(other).Dispose();
            Assert.NotNull(new FfmpegMediaFileReader().Read(other));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static TimeSpan PlayOut(BufferedTrack track)
    {
        var samples = new float[4096];
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!track.Ended && DateTime.UtcNow < deadline)
        {
            if (track.Read(samples) == 0)
                Thread.Sleep(5);
        }
        return track.Position;
    }

    /// <summary>Serves one second of silence at every path, or a redirect.</summary>
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _requests = [];

        public Server()
        {
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public string? RedirectTo { get; init; }

        public IReadOnlyList<string> Requests
        {
            get { lock (_requests) return [.. _requests]; }
        }

        public string Url(string path) => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{path}";

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var request = new StringBuilder();
                    while (await reader.ReadLineAsync() is { Length: > 0 } line)
                        request.AppendLine(line);
                    lock (_requests)
                        _requests.Add(request.ToString());
                    var wav = Wav();
                    var head = RedirectTo is { } to
                        ? $"HTTP/1.1 302 Found\r\nLocation: {to}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                        : $"HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\nContent-Length: {wav.Length}\r\nConnection: close\r\n\r\n";
                    try
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                        if (RedirectTo is null)
                            await stream.WriteAsync(wav);
                    }
                    catch (IOException)
                    {
                        // The decoder hung up: it has what it wants.
                    }
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
            }
        }

        public static byte[] Wav()
        {
            const int rate = 48000, data = rate * 2;
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream);
            w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVEfmt "u8); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(data); w.Write(new byte[data]);
            return stream.ToArray();
        }

        public void Dispose() => _listener.Stop();
    }
}
