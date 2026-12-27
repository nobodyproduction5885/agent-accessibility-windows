using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class BoundedIdempotencyStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IdempotencyRecord> _records =
        new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private readonly int _capacity;
    private readonly TimeSpan _lifetime;

    public BoundedIdempotencyStore(
        int capacity = 1_000,
        TimeSpan? lifetime = null)
    {
        _capacity = Math.Clamp(capacity, 32, 100_000);
        _lifetime = lifetime ?? TimeSpan.FromMinutes(15);
        if (_lifetime < TimeSpan.FromSeconds(1)
            || _lifetime > TimeSpan.FromHours(24))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }
    }

    public IdempotencyBeginResult Inspect(
        string clientId,
        string key,
        string requestDigest,
        DateTimeOffset now)
    {
        ValidateKey(key);
        var composite = Composite(clientId, key);
        lock (_gate)
        {
            PruneUnsafe(now);
            return InspectUnsafe(composite, requestDigest);
        }
    }

    public IdempotencyBeginResult Begin(
        string clientId,
        string key,
        string requestDigest,
        DateTimeOffset now)
    {
        ValidateKey(key);
        var composite = Composite(clientId, key);
        lock (_gate)
        {
            PruneUnsafe(now);
            var inspected = InspectUnsafe(composite, requestDigest);
            if (inspected.Status != IdempotencyBeginStatus.Started)
            {
                return inspected;
            }

            while (_records.Count >= _capacity)
            {
                var evictable = _order.First;
                while (evictable is not null
                    && _records.TryGetValue(evictable.Value, out var retained)
                    && !retained.Completed)
                {
                    evictable = evictable.Next;
                }

                if (evictable is null)
                {
                    throw new InvalidOperationException(
                        "The bounded idempotency store is full of in-progress requests.");
                }

                _records.Remove(evictable.Value);
                _order.Remove(evictable);
            }

            _records.Add(
                composite,
                new IdempotencyRecord(
                    requestDigest,
                    now + _lifetime,
                    Completed: false,
                    ResponseJson: null,
                    StatusCode: null));
            _order.AddLast(composite);
            return new IdempotencyBeginResult(IdempotencyBeginStatus.Started);
        }
    }

    private IdempotencyBeginResult InspectUnsafe(
        string composite,
        string requestDigest)
    {
        if (!_records.TryGetValue(composite, out var existing))
        {
            return new IdempotencyBeginResult(
                IdempotencyBeginStatus.Started);
        }

        if (!string.Equals(
                existing.RequestDigest,
                requestDigest,
                StringComparison.Ordinal))
        {
            return new IdempotencyBeginResult(
                IdempotencyBeginStatus.Conflict);
        }

        return existing.Completed
            ? new IdempotencyBeginResult(
                IdempotencyBeginStatus.Replay,
                existing.ResponseJson,
                existing.StatusCode)
            : new IdempotencyBeginResult(
                IdempotencyBeginStatus.InProgress);
    }

    public void Complete(
        string clientId,
        string key,
        string requestDigest,
        string responseJson,
        int statusCode,
        DateTimeOffset now)
    {
        var composite = Composite(clientId, key);
        lock (_gate)
        {
            PruneUnsafe(now);
            if (!_records.TryGetValue(composite, out var existing)
                || !string.Equals(
                    existing.RequestDigest,
                    requestDigest,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The idempotency lease is unavailable.");
            }

            _records[composite] = existing with
            {
                Completed = true,
                ResponseJson = responseJson,
                StatusCode = statusCode,
                ExpiresAtUtc = now + _lifetime
            };
        }
    }

    public void Abandon(
        string clientId,
        string key,
        string requestDigest)
    {
        var composite = Composite(clientId, key);
        lock (_gate)
        {
            if (_records.TryGetValue(composite, out var existing)
                && !existing.Completed
                && string.Equals(
                    existing.RequestDigest,
                    requestDigest,
                    StringComparison.Ordinal))
            {
                _records.Remove(composite);
                _order.Remove(composite);
            }
        }
    }

    public static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)
            || key.Length is < 16 or > 128
            || key.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not '-' and not '_' and not '.' and not ':'))
        {
            throw new ArgumentException(
                "Idempotency-Key must contain 16-128 ASCII letters, digits, '-', '_', '.', or ':'.",
                nameof(key));
        }
    }

    private void PruneUnsafe(DateTimeOffset now)
    {
        var node = _order.First;
        while (node is not null)
        {
            var next = node.Next;
            if (!_records.TryGetValue(node.Value, out var record)
                || record.Completed && record.ExpiresAtUtc <= now)
            {
                _records.Remove(node.Value);
                _order.Remove(node);
            }

            node = next;
        }
    }

    private static string Composite(string clientId, string key) =>
        clientId + "\n" + key;

    private sealed record IdempotencyRecord(
        string RequestDigest,
        DateTimeOffset ExpiresAtUtc,
        bool Completed,
        string? ResponseJson,
        int? StatusCode);
}
