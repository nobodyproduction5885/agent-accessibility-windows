using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class AuthorizationAuditJournal
{
    private readonly object _gate = new();
    private readonly LinkedList<AgentAccessAuditEvent> _events = new();
    private readonly int _capacity;
    private readonly RotatingJsonlAuditSink? _sink;
    private readonly string _streamId = $"audit_{Guid.NewGuid():N}";
    private string? _durableSinkErrorCode;
    private DateTimeOffset? _durableSinkFailureAtUtc;
    private long _sequence;

    public AuthorizationAuditJournal(
        int capacity = 5_000,
        RotatingJsonlAuditSink? sink = null)
    {
        _capacity = Math.Clamp(capacity, 100, 100_000);
        _sink = sink;
    }

    public bool DurableSinkEnabled => _sink is not null;

    public bool DurableSinkHealthy
    {
        get
        {
            lock (_gate)
            {
                return _sink is null || _durableSinkErrorCode is null;
            }
        }
    }

    public string? DurableSinkErrorCode
    {
        get
        {
            lock (_gate)
            {
                return _durableSinkErrorCode;
            }
        }
    }

    public DateTimeOffset? DurableSinkFailureAtUtc
    {
        get
        {
            lock (_gate)
            {
                return _durableSinkFailureAtUtc;
            }
        }
    }

    public AgentAccessAuditEvent Append(
        Func<long, AgentAccessAuditEvent> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        AgentAccessAuditEvent value;
        lock (_gate)
        {
            var sequence = checked(++_sequence);
            value = factory(sequence) with
            {
                AuditStreamId = _streamId
            };
            if (value.Sequence != sequence)
            {
                throw new InvalidOperationException(
                    "Audit factory returned an unexpected sequence.");
            }

            _events.AddLast(value);
            while (_events.Count > _capacity)
            {
                _events.RemoveFirst();
            }

            // Preserve durable JSONL ordering with the in-memory sequence.
            // Durable audit is optional: an I/O failure is surfaced through
            // health metadata but cannot erase a one-time credential response
            // after authorization state has already changed.
            if (_sink is not null)
            {
                try
                {
                    _sink.Append(value);
                    _durableSinkErrorCode = null;
                    _durableSinkFailureAtUtc = null;
                }
                catch (Exception ex) when (ex is IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
                {
                    _durableSinkErrorCode = "AUDIT_SINK_WRITE_FAILED";
                    _durableSinkFailureAtUtc = DateTimeOffset.UtcNow;
                }
            }

            return value;
        }
    }

    public AgentAccessAuditPage Read(long afterSequence, int limit)
    {
        if (afterSequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(afterSequence));
        }

        if (limit is < 1 or > 1_000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        lock (_gate)
        {
            var earliest = _events.First?.Value.Sequence;
            var latest = _events.Last?.Value.Sequence;
            var gap = earliest is long first && afterSequence < first - 1;
            var selected = _events
                .Where(item => item.Sequence > afterSequence)
                .Take(limit)
                .ToArray();
            var next = selected.Length == 0
                ? afterSequence
                : selected[^1].Sequence;
            return new AgentAccessAuditPage(
                afterSequence,
                earliest,
                latest,
                next,
                gap,
                selected);
        }
    }
}
