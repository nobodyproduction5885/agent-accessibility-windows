namespace AgentAccess.Provider.Supervisor;

public sealed class ProviderRestartBudget
{
    private readonly object _gate = new();
    private readonly Queue<DateTimeOffset> _restarts = new();
    private readonly int _maximumRestarts;
    private readonly TimeSpan _window;
    private readonly TimeSpan _minimumBackoff;
    private readonly TimeSpan _maximumBackoff;

    public ProviderRestartBudget(
        int maximumRestarts,
        TimeSpan window,
        TimeSpan minimumBackoff,
        TimeSpan maximumBackoff)
    {
        if (maximumRestarts is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumRestarts));
        }

        if (window <= TimeSpan.Zero
            || minimumBackoff < TimeSpan.Zero
            || maximumBackoff < minimumBackoff)
        {
            throw new ArgumentOutOfRangeException(nameof(window));
        }

        _maximumRestarts = maximumRestarts;
        _window = window;
        _minimumBackoff = minimumBackoff;
        _maximumBackoff = maximumBackoff;
    }

    public int Remaining(DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneUnsafe(now);
            return Math.Max(0, _maximumRestarts - _restarts.Count);
        }
    }

    public bool TryConsume(
        DateTimeOffset now,
        out TimeSpan backoff)
    {
        lock (_gate)
        {
            PruneUnsafe(now);
            if (_restarts.Count >= _maximumRestarts)
            {
                backoff = TimeSpan.Zero;
                return false;
            }

            _restarts.Enqueue(now);
            var multiplier = Math.Pow(2, Math.Max(0, _restarts.Count - 1));
            var scaledTicks = _minimumBackoff.Ticks * multiplier;
            var ticks = scaledTicks >= _maximumBackoff.Ticks
                ? _maximumBackoff.Ticks
                : (long)scaledTicks;
            backoff = TimeSpan.FromTicks(ticks);
            return true;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _restarts.Clear();
        }
    }

    private void PruneUnsafe(DateTimeOffset now)
    {
        var cutoff = now - _window;
        while (_restarts.TryPeek(out var restart)
            && restart <= cutoff)
        {
            _restarts.Dequeue();
        }
    }
}
