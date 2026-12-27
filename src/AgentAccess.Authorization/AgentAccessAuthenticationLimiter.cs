using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class AgentAccessAuthenticationLimiter
{
    private readonly object _gate = new();
    private readonly LinkedList<DateTimeOffset> _globalRequests = new();
    private readonly Dictionary<string, AuthenticationLimiterState> _states =
        new(StringComparer.Ordinal);
    private readonly int _globalRequestsPerMinute;
    private readonly int _perIdentityRequestsPerMinute;
    private readonly int _maxConcurrent;
    private readonly int _maximumIdentities;
    private int _concurrent;

    public AgentAccessAuthenticationLimiter(
        int globalRequestsPerMinute = 300,
        int perIdentityRequestsPerMinute = 30,
        int maxConcurrent = 4,
        int maximumIdentities = 1_024)
    {
        _globalRequestsPerMinute = Math.Clamp(
            globalRequestsPerMinute,
            10,
            100_000);
        _perIdentityRequestsPerMinute = Math.Clamp(
            perIdentityRequestsPerMinute,
            5,
            10_000);
        _maxConcurrent = Math.Clamp(maxConcurrent, 1, 128);
        _maximumIdentities = Math.Clamp(maximumIdentities, 16, 100_000);
    }

    public AuthenticationAttemptLease TryAcquire(
        string? presentedClientId,
        DateTimeOffset now)
    {
        var key = string.IsNullOrWhiteSpace(presentedClientId)
            ? "unknown"
            : AgentAccessCredentialHasher.HashForAudit(presentedClientId);
        lock (_gate)
        {
            var cutoff = now - TimeSpan.FromMinutes(1);
            while (_globalRequests.First is not null
                && _globalRequests.First.Value <= cutoff)
            {
                _globalRequests.RemoveFirst();
            }

            if (_globalRequests.Count >= _globalRequestsPerMinute)
            {
                return AuthenticationAttemptLease.Rejected(
                    "AUTHENTICATION_GLOBAL_RATE_LIMIT",
                    RetryAfter(_globalRequests, now));
            }

            if (_concurrent >= _maxConcurrent)
            {
                return AuthenticationAttemptLease.Rejected(
                    "AUTHENTICATION_CONCURRENCY_LIMIT",
                    TimeSpan.FromSeconds(1));
            }

            if (!_states.TryGetValue(key, out var state))
            {
                PruneIdentitiesUnsafe(cutoff);
                if (_states.Count >= _maximumIdentities)
                {
                    return AuthenticationAttemptLease.Rejected(
                        "AUTHENTICATION_IDENTITY_CAPACITY",
                        TimeSpan.FromSeconds(1));
                }

                state = new AuthenticationLimiterState();
                _states.Add(key, state);
            }

            while (state.Requests.First is not null
                && state.Requests.First.Value <= cutoff)
            {
                state.Requests.RemoveFirst();
            }

            if (state.Requests.Count >= _perIdentityRequestsPerMinute)
            {
                return AuthenticationAttemptLease.Rejected(
                    "AUTHENTICATION_IDENTITY_RATE_LIMIT",
                    RetryAfter(state.Requests, now));
            }

            var globalNode = _globalRequests.AddLast(now);
            var identityNode = state.Requests.AddLast(now);
            state.LastSeenUtc = now;
            state.Concurrent++;
            _concurrent++;
            return AuthenticationAttemptLease.Accepted(
                () =>
                {
                    lock (_gate)
                    {
                        state.Concurrent = Math.Max(0, state.Concurrent - 1);
                        _concurrent = Math.Max(0, _concurrent - 1);
                    }
                },
                () =>
                {
                    lock (_gate)
                    {
                        if (globalNode.List is not null)
                        {
                            _globalRequests.Remove(globalNode);
                        }

                        if (identityNode.List is not null)
                        {
                            state.Requests.Remove(identityNode);
                        }
                    }
                });
        }
    }

    private void PruneIdentitiesUnsafe(DateTimeOffset cutoff)
    {
        foreach (var pair in _states
            .Where(pair =>
                pair.Value.Concurrent == 0
                && pair.Value.LastSeenUtc <= cutoff)
            .OrderBy(pair => pair.Value.LastSeenUtc)
            .Take(Math.Max(0, _states.Count - _maximumIdentities + 1))
            .ToArray())
        {
            _states.Remove(pair.Key);
        }
    }

    private static TimeSpan RetryAfter(
        LinkedList<DateTimeOffset> requests,
        DateTimeOffset now)
    {
        var retry = requests.First is null
            ? TimeSpan.FromSeconds(1)
            : requests.First.Value + TimeSpan.FromMinutes(1) - now;
        return retry <= TimeSpan.Zero
            ? TimeSpan.FromSeconds(1)
            : retry;
    }

    private sealed class AuthenticationLimiterState
    {
        public LinkedList<DateTimeOffset> Requests { get; } = new();
        public DateTimeOffset LastSeenUtc { get; set; }
        public int Concurrent { get; set; }
    }
}
