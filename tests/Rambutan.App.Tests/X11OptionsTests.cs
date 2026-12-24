namespace Rambutan.App.Tests;

public class X11OptionsTests
{
    [Fact]
    public void SoftwareRendering_KeepsItsFramebufferBetweenFrames() =>
        Assert.True(Program.X11Options().UseRetainedFramebuffer);
}
