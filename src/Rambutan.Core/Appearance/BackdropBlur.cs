namespace Rambutan.Core.Appearance;

/// <summary>
/// The page background's blur, worked out once on a cover's small decode. Drawn
/// scaled up over the window, the result looks as a blur of <see cref="Spread"/>
/// on the window itself does, without that blur's cost in every frame.
/// </summary>
public static class BackdropBlur
{
    /// <summary>The blur's standard deviation on the window, in DIPs: what
    /// Avalonia's BlurEffect draws for a radius of 90.</summary>
    public const double Spread = 90 * 0.288675 + 0.5;

    /// <summary>The blurred picture has this many pixels a side for each of the
    /// cover's, so that scaling it up shows no facets.</summary>
    public const int Scale = 2;

    /// <summary>How much the window can grow or shrink before the blur is
    /// worked out again: too little to see, and a few times in a whole resize.</summary>
    private const double Step = 1.2;

    // Scaling the cover up between its pixels blurs it a little by itself. This
    // is that blur's variance, in cover pixels.
    private const double ScalingVariance = 1.0 / 6;

    /// <summary>
    /// The standard deviation, in the cover's pixels, that covers
    /// <see cref="Spread"/> once the cover fills an area of
    /// <paramref name="areaWidth"/> by <paramref name="areaHeight"/> DIPs. In
    /// steps, so near sizes give the same value. An empty area or cover gives 0.
    /// </summary>
    public static double Deviation(double areaWidth, double areaHeight, int width, int height)
    {
        if (!(areaWidth > 0) || !(areaHeight > 0) || width <= 0 || height <= 0)
            return 0;
        var dipsPerPixel = Math.Max(areaWidth / width, areaHeight / height);
        var exact = Spread / dipsPerPixel;
        return Math.Pow(Step, Math.Round(Math.Log(exact, Step)));
    }

    /// <summary>
    /// Blurs <paramref name="rgba"/> (4 bytes a pixel: red, green, blue, alpha;
    /// unpremultiplied, rows without padding). The result is
    /// <see cref="Scale"/> times as wide and high, and premultiplied. Past its
    /// edges the cover goes on as its edge pixels do, so no edge darkens.
    /// </summary>
    public static byte[] Blur(ReadOnlySpan<byte> rgba, int width, int height, double deviation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgba.Length != width * height * 4)
            throw new ArgumentException("Not 4 bytes for each pixel.", nameof(rgba));

        var source = new float[rgba.Length];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            var alpha = rgba[i + 3] / 255f;
            source[i] = rgba[i] * alpha;
            source[i + 1] = rgba[i + 1] * alpha;
            source[i + 2] = rgba[i + 2] * alpha;
            source[i + 3] = rgba[i + 3];
        }

        // Across, then down: each pass turns the picture, so both are the same.
        var across = Pass(source, width, height, deviation);
        var blurred = Pass(across, height, width * Scale, deviation);

        var result = new byte[blurred.Length];
        for (var i = 0; i < blurred.Length; i++)
            result[i] = (byte)Math.Clamp(blurred[i] + 0.5f, 0, 255);
        return result;
    }

    /// <summary>Blurs and scales along the rows, and gives the picture turned:
    /// <paramref name="height"/> wide, <paramref name="width"/> × Scale high.</summary>
    private static float[] Pass(float[] source, int width, int height, double deviation)
    {
        var variance = deviation * deviation + ScalingVariance;
        var reach = (int)Math.Ceiling(3 * Math.Sqrt(variance));
        var weights = new float[2 * reach + 1];
        var result = new float[width * Scale * height * 4];
        for (var x = 0; x < width * Scale; x++)
        {
            // Where this pixel's centre lies among the cover's pixel centres.
            var centre = (x + 0.5) / Scale - 0.5;
            var first = (int)Math.Round(centre) - reach;
            var sum = 0.0;
            for (var k = 0; k < weights.Length; k++)
            {
                var distance = first + k - centre;
                var weight = Math.Exp(-distance * distance / (2 * variance));
                weights[k] = (float)weight;
                sum += weight;
            }
            for (var k = 0; k < weights.Length; k++)
                weights[k] = (float)(weights[k] / sum);

            for (var y = 0; y < height; y++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (var k = 0; k < weights.Length; k++)
                {
                    var at = (y * width + Math.Clamp(first + k, 0, width - 1)) * 4;
                    var weight = weights[k];
                    r += source[at] * weight;
                    g += source[at + 1] * weight;
                    b += source[at + 2] * weight;
                    a += source[at + 3] * weight;
                }
                var to = (x * height + y) * 4;
                result[to] = r;
                result[to + 1] = g;
                result[to + 2] = b;
                result[to + 3] = a;
            }
        }
        return result;
    }
}
