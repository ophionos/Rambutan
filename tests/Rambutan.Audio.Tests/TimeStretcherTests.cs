namespace Rambutan.Audio.Tests;

public class TimeStretcherTests
{
    private const int Rate = MixerTestKit.Rate;

    private static float[] Sine(double hz, double seconds, float level = 0.5f)
    {
        var samples = new float[(int)(seconds * Rate) * 2];
        for (var n = 0; n < samples.Length / 2; n++)
            samples[n * 2] = samples[n * 2 + 1] = (float)Math.Sin(2 * Math.PI * hz * n / Rate) * level;
        return samples;
    }

    /// <summary>Reads as the device does, 10 ms at a time, to the end.</summary>
    private static float[] ReadAll(BufferedTrack track)
    {
        var all = new List<float>();
        var chunk = new float[MixerTestKit.CallbackFrames * 2];
        while (!track.Ended)
        {
            var read = track.Read(chunk);
            Assert.True(read > 0, "a complete track gave nothing before its end");
            all.AddRange(chunk.AsSpan(0, read));
        }
        return [.. all];
    }

    private static double Pitch(float[] stereo)
    {
        var left = MixerTestKit.Left(stereo);
        var crossings = 0;
        for (var i = 1; i < left.Length; i++)
            if (left[i - 1] < 0 && left[i] >= 0)
                crossings++;
        return crossings / (left.Length / (double)Rate);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.8)]
    [InlineData(1.25)]
    [InlineData(2.0)]
    [InlineData(3.0)]
    public void ChangesTheLength_AndKeepsThePitch(double speed)
    {
        using var track = new BufferedTrack("tone", Sine(220, 6)) { Speed = speed };

        var output = ReadAll(track);

        Assert.InRange(output.Length / 2.0 / Rate, 6 / speed - 0.06, 6 / speed + 0.06);
        Assert.InRange(Pitch(output), 217, 223);
        Assert.InRange(track.Position.TotalSeconds, 5.999, 6.001);
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void JoinsASteadyToneWithoutClicks(double speed)
    {
        using var track = new BufferedTrack("tone", Sine(220, 4)) { Speed = speed };

        var left = MixerTestKit.Left(ReadAll(track));

        // The tone's own steepest step, with a little for the joins.
        var steepest = 0.5 * 2 * Math.PI * 220 / Rate * 1.3;
        for (var i = 1; i < left.Length; i++)
            Assert.True(Math.Abs(left[i] - left[i - 1]) < steepest, $"a step of {left[i] - left[i - 1]} at {i}");
    }

    [Fact]
    public void ThePositionFollowsTheRecording_NotTheClock()
    {
        using var track = new BufferedTrack("tone", Sine(220, 8)) { Speed = 2 };
        var second = new float[Rate * 2];

        Assert.Equal(second.Length, track.Read(second));

        Assert.InRange(track.Position.TotalSeconds, 1.9, 2.1);
    }

    [Fact]
    public void ASpeedChangeInTheMiddle_LosesNothing()
    {
        using var track = new BufferedTrack("tone", Sine(220, 8));
        var second = new float[Rate * 2];
        track.Read(second);
        track.Speed = 2;
        track.Read(second);
        track.Speed = 1;

        var rest = ReadAll(track);

        Assert.InRange(rest.Length / 2.0 / Rate, 4.9, 5.1);
        Assert.InRange(Pitch(rest), 217, 223);
        Assert.Equal(8, track.Position.TotalSeconds, 3);
    }

    [Fact]
    public void AtNormalSpeed_TheSamplesAreUntouched()
    {
        var samples = Sine(220, 1);
        using var track = new BufferedTrack("tone", samples);

        Assert.Equal(samples, ReadAll(track));
    }

    [Fact]
    public void AStalledStream_WaitsWithoutEnding()
    {
        using var track = new BufferedTrack("stalled", Sine(220, 1), complete: false) { Speed = 2 };
        var chunk = new float[Rate * 2];

        var read = track.Read(chunk);

        Assert.InRange(read / 2.0 / Rate, 0.4, 0.52);
        Assert.Equal(0, track.Read(chunk));
        Assert.False(track.Ended);
    }

    [Fact]
    public void AllocatesNothingInTheCallback()
    {
        using var track = new BufferedTrack("tone", Sine(220, 9)) { Speed = 1.7 };
        var chunk = new float[960 * 2];
        track.Read(chunk);

        // While other tests run, the runtime's count for this thread now and then jumps
        // by up to 8 KB with nothing allocated on it (a loop of plain arithmetic shows
        // the same). What the callback itself allocates shows in every pass.
        var least = Enumerable.Range(0, 3).Min(_ =>
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 60; i++)
                track.Read(chunk);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        });

        Assert.Equal(0, least);
    }

    [Theory]
    [InlineData("X-Token", "a\r\nHost: evil")]
    [InlineData("X\n", "a")]
    public void AHeaderWithALineBreak_IsRefused(string name, string value) =>
        Assert.Throws<ArgumentException>(() => FfmpegDecoder.HeaderLines(new Dictionary<string, string> { [name] = value }));
}
