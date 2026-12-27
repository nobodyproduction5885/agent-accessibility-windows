using AgentAccess.Authorization;
using AgentAccess.External.Protocol;

namespace AgentAccess.External.Server;

public sealed class ExternalGatewayHealth
{
    private readonly object _gate = new();
    private readonly ExternalGatewayOptions _options;
    private readonly AgentAccessAuthorizationService _authorization;
    private string _state;
    private int _activeConnections;
    private long _acceptedConnections;
    private long _rejectedConnections;
    private long _requests;
    private long _timeouts;
    private string? _lastFailureCode;
    private DateTimeOffset? _lastFailureAtUtc;

    public ExternalGatewayHealth(
        ExternalGatewayOptions options,
        AgentAccessAuthorizationService authorization)
    {
        _options = options.Validate();
        _authorization = authorization
            ?? throw new ArgumentNullException(nameof(authorization));
        _state = options.Enabled ? "starting" : "disabled";
    }

    public ExternalGatewayHealthSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new ExternalGatewayHealthSnapshot(
                _state,
                ExternalProtocolConstants.SchemaVersion,
                _options.Enabled,
                _authorization.Snapshot().Revision,
                _activeConnections,
                _acceptedConnections,
                _rejectedConnections,
                _requests,
                _timeouts,
                _lastFailureCode,
                _lastFailureAtUtc,
                _options.MaximumConnections,
                _options.MaximumFrameBytes,
                _options.MaximumResponseBytes,
                checked((int)_options.RequestTimeout.TotalMilliseconds),
                checked((int)_options.IdleTimeout.TotalSeconds),
                checked((int)_options.ConnectionLifetime.TotalSeconds));
        }
    }

    public void SetState(string state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        lock (_gate)
        {
            _state = state;
        }
    }

    public void ConnectionAccepted()
    {
        lock (_gate)
        {
            _activeConnections++;
            _acceptedConnections++;
        }
    }

    public void ConnectionClosed()
    {
        lock (_gate)
        {
            _activeConnections = Math.Max(0, _activeConnections - 1);
        }
    }

    public void ConnectionRejected(string errorCode)
    {
        lock (_gate)
        {
            _rejectedConnections++;
            RecordFailureUnsafe(errorCode);
        }
    }

    public void RequestCompleted()
    {
        lock (_gate)
        {
            _requests++;
        }
    }

    public void RequestTimedOut()
    {
        lock (_gate)
        {
            _timeouts++;
            RecordFailureUnsafe("EXTERNAL_REQUEST_TIMEOUT");
        }
    }

    public void Failure(string errorCode)
    {
        lock (_gate)
        {
            RecordFailureUnsafe(errorCode);
        }
    }

    private void RecordFailureUnsafe(string errorCode)
    {
        _lastFailureCode = ExternalProtocolValidator.IsBoundedCode(errorCode)
            ? errorCode
            : "EXTERNAL_FAILURE";
        _lastFailureAtUtc = DateTimeOffset.UtcNow;
    }
}
