using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AgentAccess.Core;

namespace AgentAccess.Provider.Protocol;

public sealed class ProviderObservationEventQueue
{
    private static readonly TimeSpan RetiredSessionRetention =
        TimeSpan.FromSeconds(5);
    private readonly object _gate = new();
    private readonly int _ordinaryCapacity;
    private readonly LinkedList<QueuedEvent> _ordinary = new();
    private readonly LinkedList<QueuedEvent> _terminal = new();
    private readonly Dictionary<string, SessionState> _sessions =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenSessionIds =
        new(StringComparer.Ordinal);
    private readonly Channel<byte> _wake;
    private long _droppedEvents;
    private int _completed;

    public ProviderObservationEventQueue(int ordinaryCapacity)
    {
        if (ordinaryCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ordinaryCapacity));
        }

        _ordinaryCapacity = ordinaryCapacity;
        _wake = Channel.CreateBounded<byte>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
    }

    public long DroppedEvents => Interlocked.Read(ref _droppedEvents);

    public bool IsTerminalSession(string sessionId)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(sessionId, out var session)
                && session.TerminalQueued;
        }
    }

    public bool TryRegisterSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        lock (_gate)
        {
            PruneRetiredSessions();
            if (Volatile.Read(ref _completed) != 0
                || _sessions.ContainsKey(sessionId)
                || _seenSessionIds.Contains(sessionId))
            {
                return false;
            }

            var activeSessions = _sessions.Count(
                pair => !pair.Value.Retired);
            if (activeSessions
                    >= ProviderProtocolConstants.MaximumObservationSessions
                || _sessions.Count
                    >= ProviderProtocolConstants.MaximumObservationSessions * 2
                || _seenSessionIds.Count
                    >= ProviderProtocolConstants.MaximumObservationSessionHistory)
            {
                return false;
            }

            _seenSessionIds.Add(sessionId);
            _sessions.Add(sessionId, new SessionState());
            return true;
        }
    }

    public bool TryReserveSessionId(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        lock (_gate)
        {
            if (Volatile.Read(ref _completed) != 0)
            {
                return false;
            }

            if (_seenSessionIds.Contains(sessionId))
            {
                return true;
            }

            if (_seenSessionIds.Count
                >= ProviderProtocolConstants.MaximumObservationSessionHistory)
            {
                return false;
            }

            _seenSessionIds.Add(sessionId);
            return true;
        }
    }

    public bool HasSeenSessionId(string sessionId)
    {
        lock (_gate)
        {
            return _seenSessionIds.Contains(sessionId);
        }
    }

    public bool TryEnqueue(
        ProviderEnvelope envelope,
        ProviderObservationSignalEvent item)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(item);
        lock (_gate)
        {
            PruneRetiredSessions();
            if (Volatile.Read(ref _completed) != 0
                || !_sessions.TryGetValue(item.SessionId, out var session))
            {
                return false;
            }

            if (session.Retired)
            {
                IncrementDroppedEvents();
                return true;
            }

            if (session.TerminalQueued)
            {
                return false;
            }

            var carried = SaturatingAdd(
                session.DroppedBefore,
                item.DroppedBefore);
            session.DroppedBefore = 0;
            if (item.Signal.Kind is UiObservationSignalKind.WindowClosed)
            {
                var purged = 0L;
                for (var node = _ordinary.First;
                    node is not null;)
                {
                    var next = node.Next;
                    if (string.Equals(
                            node.Value.Item.SessionId,
                            item.SessionId,
                            StringComparison.Ordinal))
                    {
                        carried = SaturatingAdd(
                            carried,
                            SaturatingAdd(
                                node.Value.Item.DroppedBefore,
                                1));
                        _ordinary.Remove(node);
                        purged++;
                    }

                    node = next;
                }

                AddDroppedEvents(purged);
                if (_terminal.Count
                    >= ProviderProtocolConstants.MaximumObservationSessions)
                {
                    session.DroppedBefore = carried;
                    return false;
                }

                var adjusted = AdjustEnvelope(envelope, item, carried);
                _terminal.AddLast(new QueuedEvent(
                    adjusted,
                    item with { DroppedBefore = carried }));
                session.TerminalQueued = true;
                _wake.Writer.TryWrite(0);
                return true;
            }

            if (_ordinary.Count >= _ordinaryCapacity)
            {
                IncrementDroppedEvents();
                session.DroppedBefore = SaturatingAdd(carried, 1);
                return true;
            }

            var ordinary = AdjustEnvelope(envelope, item, carried);
            _ordinary.AddLast(new QueuedEvent(
                ordinary,
                item with { DroppedBefore = carried }));
            _wake.Writer.TryWrite(0);
            return true;
        }
    }

    public void RemoveSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            _sessions.Remove(sessionId);
            RemoveQueuedSession(_ordinary, sessionId);
            RemoveQueuedSession(_terminal, sessionId);
        }
    }

    public void RetireSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var session))
            {
                session.DroppedBefore = 0;
                session.TerminalQueued = false;
                session.Retired = true;
                session.RetiredAtTimestamp = Environment.TickCount64;
                RemoveQueuedSession(_ordinary, sessionId);
                RemoveQueuedSession(_terminal, sessionId);
                TrimRetiredSessions();
            }
        }
    }

    public bool RecordUndelivered(
        ProviderObservationSignalEvent item)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(item.SessionId, out var session))
            {
                return false;
            }

            if (session.Retired)
            {
                IncrementDroppedEvents();
                return true;
            }

            if (session.TerminalQueued)
            {
                var terminal = _terminal.First;
                while (terminal is not null
                    && !string.Equals(
                        terminal.Value.Item.SessionId,
                        item.SessionId,
                        StringComparison.Ordinal))
                {
                    terminal = terminal.Next;
                }

                if (terminal is null)
                {
                    return false;
                }

                var originalTerminalItem = terminal.Value.Item;
                var carried = SaturatingAdd(
                    originalTerminalItem.DroppedBefore,
                    SaturatingAdd(item.DroppedBefore, 1));
                var terminalItem = originalTerminalItem with
                {
                    DroppedBefore = carried
                };
                terminal.Value = new QueuedEvent(
                    AdjustEnvelope(
                        terminal.Value.Envelope,
                        originalTerminalItem,
                        carried),
                    terminalItem);
                IncrementDroppedEvents();
                return true;
            }

            IncrementDroppedEvents();
            session.DroppedBefore = SaturatingAdd(
                session.DroppedBefore,
                SaturatingAdd(item.DroppedBefore, 1));
            return true;
        }
    }

    public void Complete()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }

        _wake.Writer.TryWrite(0);
        _wake.Writer.TryComplete();
    }

    public async IAsyncEnumerable<ProviderEnvelope> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (true)
        {
            if (TryRead(out var envelope))
            {
                yield return envelope;
                continue;
            }

            if (Volatile.Read(ref _completed) != 0)
            {
                yield break;
            }

            try
            {
                _ = await _wake.Reader.ReadAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                // Completion is re-evaluated at the top after draining.
            }
        }
    }

    private bool TryRead(out ProviderEnvelope envelope)
    {
        lock (_gate)
        {
            var node = _terminal.First ?? _ordinary.First;
            if (node is null)
            {
                envelope = null!;
                return false;
            }

            envelope = node.Value.Envelope;
            if (ReferenceEquals(node.List, _terminal))
            {
                _terminal.Remove(node);
            }
            else
            {
                _ordinary.Remove(node);
            }

            return true;
        }
    }

    private static ProviderEnvelope AdjustEnvelope(
        ProviderEnvelope envelope,
        ProviderObservationSignalEvent item,
        long droppedBefore) =>
        droppedBefore == item.DroppedBefore
            ? envelope
            : ProviderEnvelope.Create(
                ProviderMessageKind.Event,
                envelope.RequestId,
                envelope.Generation,
                envelope.Operation,
                item with { DroppedBefore = droppedBefore },
                envelope.Nonce);

    private static void RemoveQueuedSession(
        LinkedList<QueuedEvent> queue,
        string sessionId)
    {
        for (var node = queue.First; node is not null;)
        {
            var next = node.Next;
            if (string.Equals(
                    node.Value.Item.SessionId,
                    sessionId,
                    StringComparison.Ordinal))
            {
                queue.Remove(node);
            }

            node = next;
        }
    }

    private void PruneRetiredSessions()
    {
        var now = Environment.TickCount64;
        var retentionMilliseconds = checked((long)
            RetiredSessionRetention.TotalMilliseconds);
        foreach (var pair in _sessions
            .Where(pair => pair.Value.Retired
                && now - pair.Value.RetiredAtTimestamp
                    >= retentionMilliseconds)
            .ToArray())
        {
            _sessions.Remove(pair.Key);
        }
    }

    private void TrimRetiredSessions()
    {
        var excess = _sessions.Count(pair => pair.Value.Retired)
            - ProviderProtocolConstants.MaximumObservationSessions;
        if (excess <= 0)
        {
            return;
        }

        foreach (var sessionId in _sessions
            .Where(pair => pair.Value.Retired)
            .OrderBy(pair => pair.Value.RetiredAtTimestamp)
            .Take(excess)
            .Select(pair => pair.Key)
            .ToArray())
        {
            _sessions.Remove(sessionId);
        }
    }

    private void IncrementDroppedEvents() => AddDroppedEvents(1);

    private void AddDroppedEvents(long count)
    {
        while (count > 0)
        {
            var current = Volatile.Read(ref _droppedEvents);
            if (current == long.MaxValue)
            {
                return;
            }

            var next = count > long.MaxValue - current
                ? long.MaxValue
                : current + count;
            if (Interlocked.CompareExchange(
                    ref _droppedEvents,
                    next,
                    current) == current)
            {
                return;
            }
        }
    }

    private static long SaturatingAdd(long left, long right)
    {
        var maximum = ProviderProtocolConstants
            .MaximumDroppedObservationSignals;
        if (left >= maximum
            || right >= maximum
            || right > maximum - left)
        {
            return maximum;
        }

        return Math.Max(0, left) + Math.Max(0, right);
    }

    private sealed class SessionState
    {
        public long DroppedBefore { get; set; }

        public bool TerminalQueued { get; set; }

        public bool Retired { get; set; }

        public long RetiredAtTimestamp { get; set; }
    }

    private sealed record QueuedEvent(
        ProviderEnvelope Envelope,
        ProviderObservationSignalEvent Item);
}
