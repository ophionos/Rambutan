namespace Rambutan.Audio.Tests;

public class RealFftTests
{
    /// <summary>The transform by its definition.</summary>
    private static double[] Expected(float[] samples)
    {
        var power = new double[samples.Length / 2];
        for (var k = 0; k < power.Length; k++)
        {
            double re = 0, im = 0;
            for (var n = 0; n < samples.Length; n++)
            {
                var (sin, cos) = Math.SinCos(-2 * Math.PI * k * n / samples.Length);
                re += samples[n] * cos;
                im += samples[n] * sin;
            }
            power[k] = re * re + im * im;
        }
        return power;
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(64)]
    [InlineData(FftAnalyzer.WindowSize)]
    public void Power_IsTheTransformsSquaredMagnitude(int size)
    {
        var random = new Random(size);
        var fft = new RealFft(size);
        var power = new float[size / 2];

        // Twice, so nothing of a transform is left in the buffers for the next.
        for (var run = 0; run < 2; run++)
        {
            var samples = new float[size];
            for (var i = 0; i < size; i++)
                samples[i] = (float)(random.NextDouble() * 2 - 1);

            fft.Power(samples, power);

            var expected = Expected(samples);
            var tolerance = 1e-5 * expected.Max();
            for (var k = 0; k < power.Length; k++)
                Assert.Equal(expected[k], power[k], tolerance);
        }
    }

    [Fact]
    public void ASineOnABin_ShowsInThatBinOnly()
    {
        const int size = 1024, bin = 37;
        var samples = new float[size];
        for (var i = 0; i < size; i++)
            samples[i] = (float)Math.Sin(2 * Math.PI * bin * i / size);
        var power = new float[size / 2];

        new RealFft(size).Power(samples, power);

        // A full-scale sine's bin holds half the window.
        Assert.Equal(size / 2.0, Math.Sqrt(power[bin]), 0.01);
        Assert.All(power.Where((_, k) => k != bin), p => Assert.True(Math.Sqrt(p) < 0.01));
    }

    [Fact]
    public void Power_AllocatesNothing()
    {
        var fft = new RealFft(FftAnalyzer.WindowSize);
        var samples = new float[FftAnalyzer.WindowSize];
        var power = new float[FftAnalyzer.WindowSize / 2];
        fft.Power(samples, power);

        var before = GC.GetAllocatedBytesForCurrentThread();
        fft.Power(samples, power);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(1000)]
    public void ASizeThatIsNoPowerOfTwo_IsRefused(int size) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RealFft(size));
}
