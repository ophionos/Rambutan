using Rambutan.Core.Playback;
using Rambutan.Core.Settings;

namespace Rambutan.Streams.Tests;

/// <summary>When a resolution uses the JavaScript runtime, and the wait for its URL.</summary>
public sealed class StreamResolverRuntimeTests
{
    private readonly List<bool> _runs = [];
    private readonly List<TimeSpan> _waits = [];
    private TimeSpan? _servedIn;

    private StreamResolver Resolver(Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new((id, quality, withRuntime, _) =>
        {
            _runs.Add(withRuntime);
            return Task.FromResult(new ResolvedStream
            {
                VideoId = id,
                Url = $"https://example.invalid/{id}/{_runs.Count}",
                Itag = "251",
                AudioCodec = "opus",
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(6),
                AvailableAtUtc = withRuntime ? DateTimeOffset.UtcNow + _servedIn : null,
                Quality = quality,
            });
        })
        {
            Delay = delay ?? ((wait, _) =>
            {
                _waits.Add(wait);
                return Task.CompletedTask;
            }),
        };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_play_goes_without_the_runtime_and_takes_it_to_resolve_again()
    {
        var resolver = Resolver();

        await resolver.ResolveAsync("a", ct: Ct);
        await resolver.ResolveAsync("a", bypassCache: true, Ct);

        Assert.Equal([false, true], _runs);
    }

    [Fact]
    public async Task The_next_track_takes_the_runtime_and_its_play_reuses_the_url()
    {
        var resolver = Resolver();

        var next = await resolver.ResolveNextAsync("a", Ct);

        Assert.Same(next, await resolver.ResolveAsync("a", ct: Ct));
        Assert.Equal([true], _runs);
    }

    [Fact]
    public async Task A_url_is_returned_once_it_is_served()
    {
        _servedIn = TimeSpan.FromSeconds(3);
        await Resolver().ResolveNextAsync("a", Ct);

        Assert.InRange(Assert.Single(_waits), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_url_served_already_costs_no_wait()
    {
        _servedIn = TimeSpan.FromSeconds(-1);
        await Resolver().ResolveNextAsync("a", Ct);

        Assert.Empty(_waits);
    }

    [Fact]
    public async Task A_clock_that_moved_never_holds_a_track_for_long()
    {
        _servedIn = TimeSpan.FromHours(1);
        await Resolver().ResolveNextAsync("a", Ct);

        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Single(_waits));
    }

    [Fact]
    public async Task Giving_up_during_the_wait_keeps_the_url_for_the_play()
    {
        _servedIn = StreamResolver.MaxPlayWait - TimeSpan.FromSeconds(1);
        using var cts = new CancellationTokenSource();
        var resolver = Resolver((_, ct) => ct.CanBeCanceled && ct == cts.Token
            ? Task.Delay(Timeout.Infinite, ct)
            : Task.CompletedTask);

        var preload = resolver.ResolveNextAsync("a", cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preload);
        await resolver.ResolveAsync("a", ct: Ct);

        Assert.Equal([true], _runs);
    }

    [Fact]
    public async Task A_play_does_not_sit_out_a_long_wait()
    {
        _servedIn = StreamResolver.MaxPlayWait + TimeSpan.FromSeconds(10);
        var resolver = Resolver();
        await resolver.ResolveNextAsync("a", Ct);
        _waits.Clear();

        Assert.False(resolver.IsResolved("a"));
        await resolver.ResolveAsync("a", ct: Ct);

        Assert.Equal([true, false], _runs);
        Assert.Empty(_waits);
    }

    [Fact]
    public void Arguments_name_the_runtime_or_turn_every_one_off()
    {
        var without = StreamResolver.Arguments("a", AudioQuality.High, runtime: null);
        var with = StreamResolver.Arguments("a", AudioQuality.High, "/tools/deno");

        Assert.Contains("--no-js-runtimes", without);
        Assert.DoesNotContain("--js-runtimes", without);
        // The option that clears comes first, or it would clear ours too.
        Assert.Equal(["--no-js-runtimes", "--js-runtimes", "deno:/tools/deno"],
            with.SkipWhile(a => a != "--no-js-runtimes").Take(3));
    }

    [Fact]
    public void ParseOutput_reads_when_the_url_is_served()
    {
        var stream = StreamResolver.ParseOutput(
            "a", AudioQuality.High, "https://example.invalid/?expire=1800000000\t251\topus\t129.5\t1790000000\n", -3);

        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1790000000), stream.AvailableAtUtc);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1800000000), stream.ExpiresAtUtc);
        Assert.Equal(129.5, stream.AverageBitrateKbps);
        Assert.Equal(-3, stream.LoudnessDb);
    }

    [Fact]
    public void ParseOutput_takes_NA_for_unknown_and_refuses_what_is_no_url()
    {
        var stream = StreamResolver.ParseOutput("a", AudioQuality.High, "https://example.invalid/\t251\topus\tNA\tNA", null);

        Assert.Null(stream.AvailableAtUtc);
        Assert.Null(stream.AverageBitrateKbps);
        Assert.Throws<StreamResolutionException>(
            () => StreamResolver.ParseOutput("a", AudioQuality.High, "NA\t251\topus", null));
    }

    [Fact]
    public async Task The_source_passes_the_next_track_on_through_the_offline_check()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rambutan-tests", Guid.NewGuid().ToString("N"));
        // Size 0 turns the cache off, so no fill runs.
        using var caching = new CachingStreamSource(Resolver(), new AudioDiskCache(dir) { MaxSizeBytes = 0 });
        IStreamSource source = new OfflineAwareSource(caching, _ => Task.FromResult(Connectivity.Online));

        await source.ResolveNextAsync("a", Ct);

        Assert.Equal([true], _runs);
    }
}
