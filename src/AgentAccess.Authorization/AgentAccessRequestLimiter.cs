using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class AgentAccessRequestLimiter
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ClientLimiterState> _states =
        new(StringComparer.Ordinal);

    public ClientRequestLease TryAcquire(
        AgentAccessPrincipal principal,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(principal);
        lock (_gate)
        {
            if (!_states.TryGetValue(principal.ClientId, out var state))
            {
                state = new ClientLimiterState();
                _states.Add(principal.ClientId, state);
            }

            var cutoff = now - TimeSpan.FromMinutes(1);
            while (state.Requests.First is not null
                && state.Requests.First.Value <= cutoff)
            {
                state.Requests.RemoveFirst();
            }

            if (state.Requests.Count >= principal.Limits.RequestsPerMinute)
            {
                var retry = state.Requests.First is null
                    ? TimeSpan.FromSeconds(1)
                    : state.Requests.First.Value + TimeSpan.FromMinutes(1) - now;
                return ClientRequestLease.Rejected(
                    "REQUEST_RATE_LIMIT",
                    retry < TimeSpan.Zero ? TimeSpan.Zero : retry);
            }

            if (state.Concurrent >= principal.Limits.MaxConcurrentRequests)
            {
                return ClientRequestLease.Rejected(
                    "REQUEST_CONCURRENCY_LIMIT",
                    TimeSpan.FromSeconds(1));
            }

            state.Requests.AddLast(now);
            state.Concurrent++;
            return ClientRequestLease.Accepted(() =>
            {
                lock (_gate)
                {
                    state.Concurrent = Math.Max(0, state.Concurrent - 1);
                }
            });
        }
    }

    private sealed class ClientLimiterState
    {
        public LinkedList<DateTimeOffset> Requests { get; } = new();
        public int Concurrent { get; set; }
    }
}
