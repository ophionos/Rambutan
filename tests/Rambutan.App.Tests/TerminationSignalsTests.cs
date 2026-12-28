using System.Runtime.InteropServices;
using Rambutan.App.Services;

namespace Rambutan.App.Tests;

public class TerminationSignalsTests
{
    [Fact]
    public void TheFirstSignalQuits_AndASecondEndsTheProcess()
    {
        var quits = 0;
        using var signals = new TerminationSignals(() => quits++);

        var first = new PosixSignalContext(PosixSignal.SIGTERM);
        signals.Handle(first);
        Assert.True(first.Cancel);

        var second = new PosixSignalContext(PosixSignal.SIGINT);
        signals.Handle(second);
        Assert.False(second.Cancel);
        Assert.Equal(1, quits);
    }
}
