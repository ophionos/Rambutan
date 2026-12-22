using Rambutan.Core.Appearance;

namespace Rambutan.Core.Tests;

/// <summary>The page background's blur, worked out once on the small cover.</summary>
public class BackdropBlurTests
{
    private static byte[] Picture(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 4;
                (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]) = pixel(x, y);
            }
        }
        return rgba;
    }

    [Fact]
    public void AnEvenCover_KeepsItsColour_UpToItsEdges()
    {
        var blurred = BackdropBlur.Blur(Picture(12, 8, (_, _) => (200, 40, 90, 255)), 12, 8, 2);

        Assert.Equal(12 * 8 * BackdropBlur.Scale * BackdropBlur.Scale * 4, blurred.Length);
        for (var i = 0; i < blurred.Length; i += 4)
            Assert.Equal([200, 40, 90, 255], blurred[i..(i + 4)]);
    }

    [Fact]
    public void ThePicture_IsNotTurnedOrMirrored()
    {
        // Red grows to the right, green grows downwards, on a cover that isn't square.
        var blurred = BackdropBlur.Blur(
            Picture(16, 8, (x, y) => ((byte)(x * 16), (byte)(y * 32), 0, 255)), 16, 8, 1);
        const int width = 16 * BackdropBlur.Scale, height = 8 * BackdropBlur.Scale;
        int At(int x, int y, int channel) => blurred[(y * width + x) * 4 + channel];

        Assert.True(At(width - 1, 0, 0) > At(0, 0, 0) + 150);
        Assert.True(At(0, height - 1, 1) > At(0, 0, 1) + 150);
        Assert.Equal(At(0, 0, 0), At(0, height - 1, 0));
        Assert.Equal(At(0, 0, 1), At(width - 1, 0, 1));
    }

    [Fact]
    public void AHardEdge_SpreadsByTheDeviation()
    {
        const int width = 64;
        const double deviation = 4;
        var blurred = BackdropBlur.Blur(
            Picture(width, 1, (x, _) => x < width / 2 ? ((byte)0, (byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255)),
            width, 1, deviation);

        // One deviation past the edge, a Gaussian blur has reached 84%.
        var past = blurred[(int)((width / 2 + deviation) * BackdropBlur.Scale) * 4] / 255.0;
        Assert.InRange(past, 0.81, 0.88);
    }

    [Fact]
    public void ClearPixels_DontDarkenTheColourBesideThem()
    {
        var blurred = BackdropBlur.Blur(
            Picture(16, 4, (x, _) => x < 8 ? ((byte)0, (byte)0, (byte)0, (byte)0) : ((byte)240, (byte)120, (byte)0, (byte)255)), 16, 4, 2);

        // Premultiplied: the colour over its alpha is still the cover's.
        const int middle = 8 * BackdropBlur.Scale * 4;
        Assert.InRange(blurred[middle + 3], 60, 200);
        Assert.InRange(blurred[middle] * 255.0 / blurred[middle + 3], 236, 244);
    }

    [Fact]
    public void ALargerWindow_NeedsLessBlurOnTheCover()
    {
        // The cover fills the window: its width decides in a wide one, its height in a tall one.
        var wide = BackdropBlur.Deviation(1920, 1200, 96, 96);
        Assert.InRange(wide, BackdropBlur.Spread / 20 / 1.1, BackdropBlur.Spread / 20 * 1.1);
        Assert.Equal(wide, BackdropBlur.Deviation(1200, 1920, 96, 96));
        Assert.True(BackdropBlur.Deviation(3440, 1400, 96, 96) < wide);
        Assert.True(BackdropBlur.Deviation(340, 500, 96, 96) > wide);
    }

    [Fact]
    public void AResize_ChangesTheBlurOnlyAFewTimes()
    {
        var seen = Enumerable.Range(1000, 2441)
            .Select(width => BackdropBlur.Deviation(width, 700, 96, 96)).Distinct().Count();
        Assert.InRange(seen, 2, 9);
    }

    [Theory]
    [InlineData(0, 500, 96, 96)]
    [InlineData(double.NaN, 500, 96, 96)]
    [InlineData(500, 500, 0, 96)]
    public void NoArea_NeedsNoBlur(double areaWidth, double areaHeight, int width, int height) =>
        Assert.Equal(0, BackdropBlur.Deviation(areaWidth, areaHeight, width, height));
}
