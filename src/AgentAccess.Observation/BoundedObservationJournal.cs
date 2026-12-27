using AgentAccess.Core;

namespace AgentAccess.Observation;

public sealed class BoundedObservationJournal
{
    private readonly object _gate = new();
    private readonly LinkedList<UiObservationEvent> _events = new();
    private readonly int _capacity;
    private long _nextSequence;
    private TaskCompletionSource<long> _appendSignal = CreateSignal();

    public BoundedObservationJournal(int capacity)
    {
        if (capacity is < 32 or > 10000)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _events.Count;
            }
        }
    }

    public long? EarliestAvailableSequence
    {
        get
        {
            lock (_gate)
            {
                return _events.First?.Value.Sequence;
            }
        }
    }

    public long? LatestSequence
    {
        get
        {
            lock (_gate)
            {
                return _events.Last?.Value.Sequence;
            }
        }
    }

    public UiObservationEvent Append(Func<long, UiObservationEvent> eventFactory)
    {
        ArgumentNullException.ThrowIfNull(eventFactory);

        UiObservationEvent added;
        TaskCompletionSource<long> signal;
        lock (_gate)
        {
            var sequence = checked(++_nextSequence);
            added = eventFactory(sequence);
            if (added.Sequence != sequence)
            {
                throw new InvalidOperationException(
                    "Observation event factory returned an unexpected sequence number.");
            }

            _events.AddLast(added);
            while (_events.Count > _capacity)
            {
                _events.RemoveFirst();
            }

            signal = _appendSignal;
            _appendSignal = CreateSignal();
        }

        signal.TrySetResult(added.Sequence);
        return added;
    }

    public UiObservationEventPage Read(string sessionId, long afterSequence, int limit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (afterSequence < 0)
        {
            throw new UiObservationValidationException(
                "INVALID_EVENT_CURSOR",
                "The observation event cursor must be a non-negative integer.");
        }

        if (limit is < 1 or > 1000)
        {
            throw new UiObservationValidationException(
                "INVALID_EVENT_LIMIT",
                "The observation event page limit must be an integer from 1 through 1000.");
        }

        lock (_gate)
        {
            var earliest = _events.First?.Value.Sequence;
            var latest = _events.Last?.Value.Sequence;
            var cursorGap = earliest is long first && afterSequence < first - 1;
            var selected = _events
                .Where(item => item.Sequence > afterSequence)
                .Take(limit)
                .ToArray();
            var next = selected.Length == 0 ? afterSequence : selected[^1].Sequence;

            return new UiObservationEventPage(
                sessionId,
                afterSequence,
                earliest,
                latest,
                next,
                cursorGap,
                selected);
        }
    }

    public async Task WaitForAppendAsync(
        long afterSequence,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (afterSequence < 0)
        {
            throw new UiObservationValidationException(
                "INVALID_EVENT_CURSOR",
                "The observation event cursor must be a non-negative integer.");
        }

        if (timeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        Task<long> signal;
        lock (_gate)
        {
            if ((_events.Last?.Value.Sequence ?? 0) > afterSequence)
            {
                return;
            }

            signal = _appendSignal.Task;
        }

        if (timeout == TimeSpan.Zero)
        {
            return;
        }

        try
        {
            _ = await signal.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Quiet periods are normal heartbeat boundaries for polling and SSE.
        }
    }

    private static TaskCompletionSource<long> CreateSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
