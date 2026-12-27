using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class AgentAccessApprovalQueue
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AgentAccessApprovalRecord> _records =
        new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private readonly int _capacity;
    private readonly TimeSpan _lifetime;

    public AgentAccessApprovalQueue(
        int capacity = 256,
        TimeSpan? lifetime = null)
    {
        _capacity = Math.Clamp(capacity, 16, 10_000);
        _lifetime = lifetime ?? TimeSpan.FromMinutes(5);
        if (_lifetime < TimeSpan.FromSeconds(15)
            || _lifetime > TimeSpan.FromHours(24))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }
    }

    public AgentAccessApprovalRecord CreateOrGetPending(
        string requestingClientId,
        AgentAccessCapability capability,
        string requestDigest,
        ApprovalDisplayTarget displayTarget,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestingClientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestDigest);
        ArgumentNullException.ThrowIfNull(displayTarget);
        if (capability == AgentAccessCapability.None
            || (capability & ~AgentAccessCapability.All) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capability));
        }

        var safeDisplayTarget = NormalizeDisplayTarget(displayTarget);
        lock (_gate)
        {
            PruneUnsafe(now);
            var existing = _records.Values.FirstOrDefault(record =>
                record.State == ApprovalState.Pending
                && string.Equals(
                    record.RequestingClientId,
                    requestingClientId,
                    StringComparison.Ordinal)
                && string.Equals(
                    record.RequestDigest,
                    requestDigest,
                    StringComparison.Ordinal));
            if (existing is not null)
            {
                return existing;
            }

            while (_records.Count >= _capacity)
            {
                var evictable = _order.First;
                while (evictable is not null
                    && _records.TryGetValue(evictable.Value, out var retained)
                    && retained.State == ApprovalState.Pending)
                {
                    evictable = evictable.Next;
                }

                if (evictable is null)
                {
                    throw new InvalidOperationException(
                        "The bounded approval queue is full of pending requests.");
                }

                _records.Remove(evictable.Value);
                _order.Remove(evictable);
            }

            var record = new AgentAccessApprovalRecord(
                $"approval_{Guid.NewGuid():N}",
                requestingClientId,
                capability,
                requestDigest,
                safeDisplayTarget,
                now,
                now + _lifetime,
                ApprovalState.Pending);
            _records.Add(record.ApprovalId, record);
            _order.AddLast(record.ApprovalId);
            return record;
        }
    }

    public IReadOnlyList<AgentAccessApprovalRecord> ListPending(
        DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneUnsafe(now);
            return _order
                .Select(id => _records[id])
                .Where(record => record.State == ApprovalState.Pending)
                .OrderBy(record => record.CreatedAtUtc)
                .ToArray();
        }
    }

    public AgentAccessApprovalRecord? Get(
        string approvalId,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneUnsafe(now);
            return _records.GetValueOrDefault(approvalId);
        }
    }

    public AgentAccessApprovalRecord Decide(
        string approvalId,
        string decidingClientId,
        bool approved,
        string? note,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneUnsafe(now);
            if (!_records.TryGetValue(approvalId, out var record))
            {
                throw new KeyNotFoundException("Approval request was not found.");
            }

            if (record.State != ApprovalState.Pending)
            {
                throw new InvalidOperationException(
                    "Only a pending approval can be decided.");
            }

            if (string.Equals(
                record.RequestingClientId,
                decidingClientId,
                StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The requesting client cannot approve or deny its own request.");
            }

            var normalizedNote = string.IsNullOrWhiteSpace(note)
                ? null
                : note.Trim();
            if (normalizedNote?.Length > 240)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(note),
                    "Approval notes are limited to 240 characters.");
            }

            var updated = record with
            {
                State = approved ? ApprovalState.Approved : ApprovalState.Denied,
                DecidedByClientId = decidingClientId,
                DecidedAtUtc = now,
                DecisionNote = normalizedNote
            };
            _records[approvalId] = updated;
            return updated;
        }
    }

    public bool ConsumeApproved(
        string approvalId,
        string requestingClientId,
        string requestDigest,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            PruneUnsafe(now);
            if (!_records.TryGetValue(approvalId, out var record)
                || record.State != ApprovalState.Approved
                || record.ExpiresAtUtc <= now
                || !string.Equals(
                    record.RequestingClientId,
                    requestingClientId,
                    StringComparison.Ordinal)
                || !string.Equals(
                    record.RequestDigest,
                    requestDigest,
                    StringComparison.Ordinal))
            {
                return false;
            }

            _records[approvalId] = record with
            {
                State = ApprovalState.Consumed,
                DecidedAtUtc = record.DecidedAtUtc ?? now
            };
            return true;
        }
    }

    private static ApprovalDisplayTarget NormalizeDisplayTarget(
        ApprovalDisplayTarget target) =>
        target with
        {
            ProcessName = TruncateDisplay(target.ProcessName, 256),
            WindowTitle = TruncateDisplay(target.WindowTitle, 512),
            ElementName = TruncateDisplay(target.ElementName, 512),
            Role = TruncateDisplay(target.Role, 128),
            AutomationId = TruncateDisplay(target.AutomationId, 256)
        };

    private static string? TruncateDisplay(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        return normalized.Length <= maximum
            ? normalized
            : normalized[..maximum];
    }

    private void PruneUnsafe(DateTimeOffset now)
    {
        var node = _order.First;
        while (node is not null)
        {
            var next = node.Next;
            if (_records.TryGetValue(node.Value, out var record))
            {
                if (record.State is ApprovalState.Pending or ApprovalState.Approved
                    && record.ExpiresAtUtc <= now)
                {
                    _records[node.Value] = record with
                    {
                        State = ApprovalState.Expired
                    };
                }

                if (record.ExpiresAtUtc + TimeSpan.FromMinutes(30) <= now)
                {
                    _records.Remove(node.Value);
                    _order.Remove(node);
                }
            }
            else
            {
                _order.Remove(node);
            }

            node = next;
        }
    }
}
