using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.SecureApi;

internal sealed class SecureObservationOwnership
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SecureObservationOwner> _owners =
        new(StringComparer.Ordinal);

    public void Bind(
        string sessionId,
        string clientId,
        AgentAccessTarget authorizedTarget,
        int processId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentNullException.ThrowIfNull(authorizedTarget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        lock (_gate)
        {
            _owners[sessionId] = new SecureObservationOwner(
                clientId,
                authorizedTarget,
                processId);
        }
    }

    public bool TryGetOwner(
        string sessionId,
        string clientId,
        out SecureObservationOwner? owner)
    {
        lock (_gate)
        {
            if (_owners.TryGetValue(sessionId, out var found)
                && string.Equals(
                    found.ClientId,
                    clientId,
                    StringComparison.Ordinal))
            {
                owner = found;
                return true;
            }

            owner = null;
            return false;
        }
    }

    public void Prune(IEnumerable<string> retainedSessionIds)
    {
        ArgumentNullException.ThrowIfNull(retainedSessionIds);
        var retained = retainedSessionIds.ToHashSet(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var sessionId in _owners.Keys
                .Where(sessionId => !retained.Contains(sessionId))
                .ToArray())
            {
                _owners.Remove(sessionId);
            }
        }
    }
}

internal sealed record SecureObservationOwner(
    string ClientId,
    AgentAccessTarget AuthorizedTarget,
    int ProcessId);
