namespace AgentAccess.Windows;

// Read-only samplers cover launch, native preparation, dispatch and teardown.
internal sealed class ActionWorkerSafetyMonitor : IDisposable
{
    private readonly DesktopSafetyObservation _expected;
    private readonly ForegroundMutationMonitor _foreground;
    private readonly Thread _pointerSampler;
    private int _pointerChanged;
    private int _stopped;

    internal ActionWorkerSafetyMonitor(DesktopSafetyObservation? expected = null)
    {
        _expected = expected ?? DesktopSafetyObservation.Capture();
        _foreground = new ForegroundMutationMonitor(
            DesktopSafetyObservation.ReadForeground, _expected.Foreground);
        _pointerSampler = new Thread(SamplePointer)
        {
            IsBackground = true,
            Name = "AgentAccess action pointer observer"
        };
        _pointerSampler.Start();
    }

    internal DesktopSafetyObservation Witness => _expected;

    internal void EnsureUnchanged()
    {
        _foreground.EnsureUnchanged();
        ObservePointer();
        if (Volatile.Read(ref _pointerChanged) != 0)
        {
            throw new ActionWorkerPointerException();
        }
    }

    private void ObservePointer()
    {
        try
        {
            var current = DesktopSafetyObservation.Capture();
            if (current.PointerX != _expected.PointerX || current.PointerY != _expected.PointerY)
            {
                Interlocked.Exchange(ref _pointerChanged, 1);
            }
        }
        catch
        {
            Interlocked.Exchange(ref _pointerChanged, 1);
        }
    }

    private void SamplePointer()
    {
        while (Volatile.Read(ref _stopped) == 0)
        {
            ObservePointer();
            Thread.Sleep(1);
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _stopped, 1);
        _pointerSampler.Join();
        _foreground.Dispose();
    }
}

internal sealed class ActionWorkerPointerException : Exception;
