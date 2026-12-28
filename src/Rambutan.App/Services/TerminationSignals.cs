using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Rambutan.App.Services;

/// <summary>
/// Turns the first signal that asks the process to end (a Linux session's logout,
/// <c>kill</c>, Ctrl+C in a terminal) into a normal quit, which saves everything; by
/// itself the runtime ends the process without that. A second one ends it at once, for
/// a quit that hangs.
/// </summary>
internal sealed class TerminationSignals : IDisposable
{
    private readonly Action _quit;
    private readonly PosixSignalRegistration[] _registrations;
    private int _isAsked;

    /// <param name="quit">Called at most once, on a thread of the runtime's.</param>
    public TerminationSignals(Action quit)
    {
        _quit = quit;
        _registrations =
        [
            PosixSignalRegistration.Create(PosixSignal.SIGTERM, Handle),
            PosixSignalRegistration.Create(PosixSignal.SIGINT, Handle),
            PosixSignalRegistration.Create(PosixSignal.SIGHUP, Handle),
        ];
    }

    internal void Handle(PosixSignalContext context)
    {
        if (Interlocked.Exchange(ref _isAsked, 1) != 0)
            return;
        context.Cancel = true;
        _quit();
    }

    public void Dispose()
    {
        foreach (var registration in _registrations)
            registration.Dispose();
    }
}
