using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Rambutan.Core.Spoken;
using Rambutan.Spoken.Podcasts;

namespace Rambutan.Spoken.Tests;

/// <summary>Answers by address and records what was asked.</summary>
internal sealed class FakeWeb : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _answers = [];
    private readonly List<HttpRequestMessage> _requests = [];

    /// <summary>Awaited before each answer.</summary>
    public Func<string, CancellationToken, Task> Before { get; set; } = (_, _) => Task.CompletedTask;

    public IReadOnlyList<HttpRequestMessage> Requests
    {
        get
        {
            lock (_requests)
                return [.. _requests];
        }
    }

    public Func<HttpRequestMessage, HttpResponseMessage> this[string url]
    {
        set
        {
            lock (_requests)
                _answers[url] = value;
        }
    }

    public PodcastWeb Web(TimeSpan? timeout = null) => new(PodcastWeb.CreateClient(this), "Rambutan/1.0", timeout);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!.AbsoluteUri;
        Func<HttpRequestMessage, HttpResponseMessage>? answer;
        lock (_requests)
        {
            _requests.Add(request);
            answer = _answers.GetValueOrDefault(url);
        }
        await Before(url, ct);
        ct.ThrowIfCancellationRequested();
        return answer?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    public static HttpResponseMessage Text(string text, string type = "application/rss+xml", string? etag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, type) };
        if (etag is not null)
            response.Headers.TryAddWithoutValidation("ETag", etag);
        return response;
    }

    public static HttpResponseMessage Redirect(HttpStatusCode status, string to)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.TryAddWithoutValidation("Location", to);
        return response;
    }

    /// <summary>A server of one file that honours Range.</summary>
    public static HttpResponseMessage Audio(HttpRequestMessage request, byte[] file, string type = "audio/mpeg")
    {
        var from = request.Headers.Range?.Ranges.First().From ?? 0;
        if (from >= file.Length)
            return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
        var response = new HttpResponseMessage(request.Headers.Range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(file, (int)from, file.Length - (int)from),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        if (request.Headers.Range is not null)
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, file.Length - 1, file.Length);
        return response;
    }

    /// <summary>Promises <paramref name="length"/> bytes and breaks off after <paramref name="sent"/>.</summary>
    public static HttpResponseMessage Broken(byte[] sent, long length)
    {
        var content = new StreamContent(new BreakingStream(sent));
        content.Headers.ContentLength = length;
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class BreakingStream(byte[] sent) : MemoryStream(sent)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            Position == Length ? throw new IOException("reset") : base.ReadAsync(buffer, ct);
    }
}

internal static class Feeds
{
    public static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A feed whose episodes are named by <paramref name="episodes"/>, the first the newest, a day apart before <see cref="Now"/>.</summary>
    public static string Of(string title, params string[] episodes) =>
        $"<rss><channel><title>{title}</title>" + string.Concat(episodes.Select((e, i) =>
            $"<item><title>{e}</title><guid>{e}</guid><description>Notes of {e}</description><pubDate>{Now.AddDays(-1 - i):r}</pubDate>" +
            $"<enclosure url=\"https://cdn.example/{e}.mp3\" type=\"audio/mpeg\"/></item>")) + "</channel></rss>";

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }
}

/// <summary>A clock moved by hand, whose timers run as it passes them.</summary>
internal sealed class TestClock : TimeProvider
{
    private readonly List<TestTimer> _timers = [];
    private DateTimeOffset _now = Feeds.Now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by)
    {
        _now += by;
        foreach (var timer in _timers.ToList())
            timer.RunIfDue(_now);
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new TestTimer(this, callback, state);
        timer.Change(dueTime, period);
        _timers.Add(timer);
        return timer;
    }

    private sealed class TestTimer(TestClock clock, TimerCallback callback, object? state) : ITimer
    {
        private DateTimeOffset? _due;
        private TimeSpan _period;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
            _period = period;
            return true;
        }

        public void RunIfDue(DateTimeOffset now)
        {
            if (_due is not { } due || due > now)
                return;
            _due = _period > TimeSpan.Zero ? now + _period : null;
            callback(state);
        }

        public void Dispose() => clock._timers.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }
    }
}

internal sealed class MemoryPlaces : ISpokenPlaceStore
{
    public IReadOnlyList<SpokenPlace> Load() => [];

    public void Save(IReadOnlyList<SpokenPlace> places)
    {
    }
}
