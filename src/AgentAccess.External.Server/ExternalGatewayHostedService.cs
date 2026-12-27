using System.Collections.Concurrent;
using System.IO.Pipes;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.External.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentAccess.External.Server;

public sealed class ExternalGatewayHostedService : BackgroundService
{
    public const string HttpClientName = "AgentAccess.ExternalGateway";

    private readonly ExternalGatewayOptions _options;
    private readonly IExternalNamedPipeFactory _pipeFactory;
    private readonly IExternalWindowsIdentityResolver _identityResolver;
    private readonly AgentAccessAuthorizationService _authorization;
    private readonly AgentAccessAuthenticationLimiter _authenticationLimiter;
    private readonly ExternalGatewayRouteMapper _routeMapper;
    private readonly ExternalGatewayHealth _health;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ExternalGatewayHostedService> _logger;
    private readonly SemaphoreSlim _connectionCapacity;
    private readonly object _clientGate = new();
    private readonly Dictionary<string, int> _clientConnections =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, Task> _connections = new();
    private long _connectionSequence;

    public ExternalGatewayHostedService(
        ExternalGatewayOptions options,
        IExternalNamedPipeFactory pipeFactory,
        IExternalWindowsIdentityResolver identityResolver,
        AgentAccessAuthorizationService authorization,
        AgentAccessAuthenticationLimiter authenticationLimiter,
        ExternalGatewayRouteMapper routeMapper,
        ExternalGatewayHealth health,
        IHttpClientFactory httpClientFactory,
        ILogger<ExternalGatewayHostedService> logger)
    {
        _options = options.Validate();
        _pipeFactory = pipeFactory;
        _identityResolver = identityResolver;
        _authorization = authorization;
        _authenticationLimiter = authenticationLimiter;
        _routeMapper = routeMapper;
        _health = health;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _connectionCapacity = new SemaphoreSlim(
            _options.MaximumConnections,
            _options.MaximumConnections);
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _health.SetState("disabled");
            return;
        }

        _health.SetState("running");
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await _connectionCapacity.WaitAsync(stoppingToken)
                    .ConfigureAwait(false);
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = _pipeFactory.Create();
                    await pipe.WaitForConnectionAsync(stoppingToken)
                        .ConfigureAwait(false);
                    var connectionId = Interlocked.Increment(
                        ref _connectionSequence);
                    var task = HandleConnectionAsync(
                        pipe,
                        stoppingToken);
                    pipe = null;
                    _connections[connectionId] = task;
                    _ = task.ContinueWith(
                        completed =>
                        {
                            _connections.TryRemove(
                                connectionId,
                                out _);
                            _connectionCapacity.Release();
                            _ = completed.Exception;
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    pipe?.Dispose();
                    _connectionCapacity.Release();
                    break;
                }
                catch (Exception ex)
                {
                    pipe?.Dispose();
                    _connectionCapacity.Release();
                    var code = FailureCode(ex);
                    _health.Failure(code);
                    _logger.LogWarning(
                        "External gateway accept failed with {ErrorCode}",
                        code);
                    await Task.Delay(
                        TimeSpan.FromMilliseconds(250),
                        stoppingToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _health.SetState("stopping");
        }
    }

    public override async Task StopAsync(
        CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        var active = _connections.Values.ToArray();
        if (active.Length != 0)
        {
            try
            {
                await Task.WhenAll(active)
                    .WaitAsync(
                        TimeSpan.FromSeconds(10),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Pipe disposal and host cancellation remain authoritative.
            }
        }

        _health.SetState("stopped");
    }

    private async Task HandleConnectionAsync(
        NamedPipeServerStream pipe,
        CancellationToken stoppingToken)
    {
        await using var ownedPipe = pipe;
        var admitted = false;
        var clientEntered = false;
        string? clientId = null;
        ExternalEnvelope? correlation = null;
        ExternalGatewaySession? session = null;
        try
        {
            using var lifetime =
                CancellationTokenSource.CreateLinkedTokenSource(
                    stoppingToken);
            lifetime.CancelAfter(_options.ConnectionLifetime);
            var helloEnvelope = await ReadWithIdleTimeoutAsync(
                pipe,
                lifetime.Token).ConfigureAwait(false)
                ?? throw new ExternalProtocolException(
                    "EXTERNAL_DISCONNECTED",
                    "The external client disconnected before authentication.");
            correlation = helloEnvelope;
            if (helloEnvelope.Kind != ExternalMessageKind.Hello)
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_HELLO_REQUIRED",
                    "The first external message must be a client hello.");
            }

            var hello = ExternalJson.ReadPayload<ExternalHello>(
                helloEnvelope);
            ExternalProtocolValidator.ValidateHello(hello);
            var observed = _identityResolver.Resolve(pipe);
            var revisionBeforeAuthentication =
                _authorization.Snapshot().Revision;
            using var authentication =
                _authenticationLimiter.TryAcquire(
                    hello.ClientId,
                    DateTimeOffset.UtcNow);
            if (!authentication.IsAccepted)
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_ADMISSION_REJECTED",
                    "The external client was not admitted.");
            }

            var principal = _authorization.Authenticate(
                hello.ClientId,
                hello.ClientSecret,
                DateTimeOffset.UtcNow)
                ?? throw new ExternalProtocolException(
                    "EXTERNAL_ADMISSION_REJECTED",
                    "The external client was not admitted.");
            authentication.MarkAuthenticated();

            var activeBindings = _authorization
                .ListWindowsIdentityBindings(principal.ClientId)
                .Where(binding =>
                    !binding.Disabled
                    && (binding.ExpiresAtUtc is not DateTimeOffset expiry
                        || expiry > DateTimeOffset.UtcNow))
                .ToArray();
            if (activeBindings.Any(binding =>
                    binding.ExecutableSha256 is not null))
            {
                observed = await _identityResolver
                    .AddExecutableHashAsync(
                        observed,
                        lifetime.Token)
                    .ConfigureAwait(false);
            }

            var identityDecision =
                _authorization.MatchWindowsIdentity(
                    principal,
                    Evidence(observed),
                    DateTimeOffset.UtcNow);
            if (!identityDecision.Allowed
                || string.IsNullOrWhiteSpace(
                    identityDecision.BindingId))
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_ADMISSION_REJECTED",
                    "The external client was not admitted.");
            }

            var authorizationRevision =
                _authorization.Snapshot().Revision;
            ExternalGatewaySessionGuards.EnsureAuthorizationRevision(
                revisionBeforeAuthentication,
                authorizationRevision);

            clientId = principal.ClientId;
            if (!TryEnterClient(clientId))
            {
                throw new ExternalProtocolException(
                    "EXTERNAL_CONNECTION_LIMIT",
                    "The external client connection limit is reached.");
            }

            clientEntered = true;
            admitted = true;
            _health.ConnectionAccepted();
            var sessionId = ExternalRequestId.NewSession();
            var expiresAt = DateTimeOffset.UtcNow
                + _options.ConnectionLifetime;
            session = new ExternalGatewaySession(
                sessionId,
                principal,
                hello.ClientSecret,
                identityDecision.BindingId!,
                authorizationRevision,
                observed,
                expiresAt);
            var ready = ExternalEnvelope.Create(
                ExternalMessageKind.Ready,
                helloEnvelope.RequestId,
                ExternalOperation.None,
                new ExternalReady(
                    sessionId,
                    principal.ClientId,
                    identityDecision.BindingId!,
                    authorizationRevision,
                    AgentAccessVersion.Product,
                    ExternalProtocolConstants.SchemaVersion,
                    _options.MaximumFrameBytes,
                    _options.MaximumResponseBytes,
                    checked((int)_options.RequestTimeout
                        .TotalMilliseconds),
                    _options.ActionsEnabled,
                    expiresAt,
                    hello.Nonce),
                sessionId);
            await WriteWithRequestTimeoutAsync(
                pipe,
                ready,
                lifetime.Token).ConfigureAwait(false);

            await ProcessRequestsAsync(
                pipe,
                session,
                lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
        catch (Exception ex)
        {
            var code = FailureCode(ex);
            if (admitted)
            {
                _health.Failure(code);
            }
            else
            {
                _health.ConnectionRejected(code);
            }

            _logger.LogWarning(
                "External gateway connection ended with {ErrorCode}",
                code);
            await TryWriteErrorAsync(
                pipe,
                code,
                correlation?.RequestId,
                correlation?.Operation ?? ExternalOperation.None,
                session?.SessionId,
                stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            if (clientEntered && clientId is not null)
            {
                ExitClient(clientId);
            }

            if (admitted)
            {
                _health.ConnectionClosed();
            }

            try
            {
                if (pipe.IsConnected)
                {
                    pipe.Disconnect();
                }
            }
            catch
            {
                // Pipe disposal is authoritative.
            }
        }
    }

    private async Task ProcessRequestsAsync(
        NamedPipeServerStream pipe,
        ExternalGatewaySession session,
        CancellationToken cancellationToken)
    {
        var seenRequestIds = new HashSet<string>(StringComparer.Ordinal);
        var client = _httpClientFactory.CreateClient(
            HttpClientName);
        for (var count = 0; ; count++)
        {
            var envelope = await ReadWithIdleTimeoutAsync(
                pipe,
                cancellationToken).ConfigureAwait(false);
            if (envelope is null)
            {
                return;
            }

            try
            {
                if (envelope.Kind == ExternalMessageKind.Goodbye)
                {
                    if (!string.Equals(
                            envelope.SessionId,
                            session.SessionId,
                            StringComparison.Ordinal))
                    {
                        throw new ExternalProtocolException(
                            "EXTERNAL_SESSION_MISMATCH",
                            "The external session did not match the connection.");
                    }

                    return;
                }

                if (envelope.Kind != ExternalMessageKind.Request
                    || !string.Equals(
                        envelope.SessionId,
                        session.SessionId,
                        StringComparison.Ordinal))
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_REQUEST_INVALID",
                        "The external request did not match the authenticated session.");
                }

                if (!seenRequestIds.Add(envelope.RequestId))
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_REQUEST_DUPLICATE",
                        "The external request ID was already used in this connection.");
                }

                if (count >= _options.MaximumRequestsPerConnection)
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_REQUEST_LIMIT",
                        "The external connection request limit is reached.");
                }

                await ValidateSessionAsync(
                    pipe,
                    session,
                    cancellationToken).ConfigureAwait(false);

                using var requestDeadline =
                    CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);
                requestDeadline.CancelAfter(_options.RequestTimeout);
                try
                {
                    var result = await _routeMapper.ForwardAsync(
                        envelope,
                        session,
                        client,
                        requestDeadline.Token).ConfigureAwait(false);
                    var response = ExternalEnvelope.Create(
                        ExternalMessageKind.Response,
                        envelope.RequestId,
                        envelope.Operation,
                        result,
                        session.SessionId);
                    await WriteWithRequestTimeoutAsync(
                        pipe,
                        response,
                        cancellationToken).ConfigureAwait(false);
                    _health.RequestCompleted();
                }
                catch (OperationCanceledException)
                    when (!cancellationToken.IsCancellationRequested)
                {
                    _health.RequestTimedOut();
                    throw new ExternalProtocolException(
                        "EXTERNAL_REQUEST_TIMEOUT",
                        "The external request exceeded its bounded deadline.");
                }
            }
            catch (Exception ex)
                when (ex is not OperationCanceledException
                    || !cancellationToken.IsCancellationRequested)
            {
                var code = FailureCode(ex);
                _health.Failure(code);
                _logger.LogWarning(
                    "External gateway request ended with {ErrorCode}",
                    code);
                await TryWriteErrorAsync(
                    pipe,
                    code,
                    envelope.RequestId,
                    envelope.Operation,
                    session.SessionId,
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }
    }

    private async Task ValidateSessionAsync(
        NamedPipeServerStream pipe,
        ExternalGatewaySession session,
        CancellationToken cancellationToken)
    {
        if (session.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_SESSION_EXPIRED",
                "The external session expired.");
        }

        var revisionBefore = _authorization.Snapshot().Revision;
        ExternalGatewaySessionGuards.EnsureAuthorizationRevision(
            session.AuthorizationRevision,
            revisionBefore);

        var observed = _identityResolver.Resolve(pipe);
        if (session.Identity.ExecutableSha256 is not null)
        {
            observed = await _identityResolver.AddExecutableHashAsync(
                observed,
                cancellationToken).ConfigureAwait(false);
        }

        ExternalGatewaySessionGuards.EnsureIdentityContinuity(
            session.Identity,
            observed);
        var decision = _authorization.MatchWindowsIdentity(
            session.Principal,
            Evidence(observed),
            DateTimeOffset.UtcNow);
        if (!decision.Allowed
            || !string.Equals(
                decision.BindingId,
                session.BindingId,
                StringComparison.Ordinal))
        {
            throw new ExternalProtocolException(
                "EXTERNAL_IDENTITY_BINDING_MISMATCH",
                "The external session identity binding is no longer valid.");
        }

        ExternalGatewaySessionGuards.EnsureAuthorizationRevision(
            session.AuthorizationRevision,
            _authorization.Snapshot().Revision);
    }

    private static AgentAccessWindowsIdentityEvidence Evidence(
        ExternalObservedWindowsIdentity identity) =>
        new(
            identity.UserSid,
            identity.ProcessId,
            identity.ExecutablePath,
            identity.ExecutableSha256);

    private async Task<ExternalEnvelope?> ReadWithIdleTimeoutAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        using var idle =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        idle.CancelAfter(_options.IdleTimeout);
        try
        {
            return await ExternalFrameCodec.ReadAsync(
                stream,
                _options.MaximumFrameBytes,
                idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_IDLE_TIMEOUT",
                "The external connection exceeded its idle deadline.");
        }
    }

    private async Task WriteWithRequestTimeoutAsync(
        Stream stream,
        ExternalEnvelope envelope,
        CancellationToken cancellationToken)
    {
        using var deadline =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        deadline.CancelAfter(_options.RequestTimeout);
        await ExternalFrameCodec.WriteAsync(
            stream,
            envelope,
            _options.MaximumFrameBytes,
            deadline.Token).ConfigureAwait(false);
    }

    private async Task TryWriteErrorAsync(
        NamedPipeServerStream pipe,
        string errorCode,
        string? requestId,
        ExternalOperation operation,
        string? sessionId,
        CancellationToken cancellationToken)
    {
        if (!pipe.IsConnected)
        {
            return;
        }

        var correlatedOperation = sessionId is null
            ? ExternalOperation.None
            : operation;
        if (correlatedOperation == ExternalOperation.None)
        {
            sessionId = null;
        }

        try
        {
            using var deadline =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            deadline.CancelAfter(_options.RequestTimeout);
            await ExternalFrameCodec.WriteAsync(
                pipe,
                ExternalEnvelope.Create(
                    ExternalMessageKind.Error,
                    ExternalProtocolValidator.IsIdentifier(
                        requestId,
                        ExternalProtocolConstants.MaximumRequestIdLength)
                            ? requestId!
                            : ExternalRequestId.New(),
                    correlatedOperation,
                    new { },
                    sessionId,
                    errorCode: ExternalProtocolValidator.IsBoundedCode(
                        errorCode)
                            ? errorCode
                            : "EXTERNAL_FAILURE",
                    errorMessage:
                        "The external gateway rejected the connection or request."),
                _options.MaximumFrameBytes,
                deadline.Token).ConfigureAwait(false);
            await pipe.FlushAsync(deadline.Token)
                .ConfigureAwait(false);
            await Task.Run(
                    pipe.WaitForPipeDrain,
                    CancellationToken.None)
                .WaitAsync(_options.RequestTimeout, deadline.Token)
                .ConfigureAwait(false);
        }
        catch
        {
            // Physical pipe disposal is authoritative.
        }
    }

    private bool TryEnterClient(string clientId)
    {
        lock (_clientGate)
        {
            var count = _clientConnections.GetValueOrDefault(clientId);
            if (count >= _options.MaximumConnectionsPerClient)
            {
                return false;
            }

            _clientConnections[clientId] = count + 1;
            return true;
        }
    }

    private void ExitClient(string clientId)
    {
        lock (_clientGate)
        {
            var count = _clientConnections.GetValueOrDefault(clientId);
            if (count <= 1)
            {
                _clientConnections.Remove(clientId);
            }
            else
            {
                _clientConnections[clientId] = count - 1;
            }
        }
    }

    private static string FailureCode(Exception exception) =>
        exception switch
        {
            ExternalProtocolException protocol => protocol.ErrorCode,
            AuthorizationStoreException =>
                "EXTERNAL_AUTHORIZATION_UNAVAILABLE",
            TimeoutException => "EXTERNAL_REQUEST_TIMEOUT",
            IOException => "EXTERNAL_IO_FAILURE",
            UnauthorizedAccessException =>
                "EXTERNAL_IDENTITY_UNAVAILABLE",
            _ => "EXTERNAL_FAILURE"
        };
}
