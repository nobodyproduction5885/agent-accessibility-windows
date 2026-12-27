using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using AgentAccess.External.Protocol;

namespace AgentAccess.External.Client;

public sealed class ExternalGatewayClient : IAsyncDisposable
{
    private readonly ExternalClientOptions _options;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private string? _sessionId;
    private int _connected;
    private int _disposed;

    public ExternalGatewayClient(ExternalClientOptions options)
    {
        _options = (options
            ?? throw new ArgumentNullException(nameof(options))).Validate();
    }

    public bool IsConnected => Volatile.Read(ref _connected) != 0;

    public string? SessionId => Volatile.Read(ref _sessionId);

    public ExternalReady? Ready { get; private set; }

    public async Task<ExternalReady> ConnectAsync(
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
            if (IsConnected
                && Ready is { ExpiresAtUtc: var expiry }
                && expiry > DateTimeOffset.UtcNow)
            {
                return Ready;
            }

            AbortConnectionUnsafe();
            var pipe = new NamedPipeClientStream(
                ".",
                _options.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.WriteThrough,
                TokenImpersonationLevel.Identification);
            try
            {
                using var deadline =
                    CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);
                deadline.CancelAfter(_options.ConnectTimeout);
                await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
                pipe.ReadMode = PipeTransmissionMode.Byte;

                // Authenticate the process that owns the pipe before sending
                // the existing AgentAccess client secret. A protected
                // current-user DACL alone does not prevent same-user pipe-name
                // squatting.
                var serverIdentity = await ExternalServerIdentityVerifier
                    .ObserveAndVerifyAsync(
                        pipe,
                        _options,
                        deadline.Token)
                    .ConfigureAwait(false);

                var requestId = ExternalRequestId.New();
                var nonce = CreateNonce();
                var hello = ExternalEnvelope.Create(
                    ExternalMessageKind.Hello,
                    requestId,
                    ExternalOperation.None,
                    new ExternalHello(
                        _options.ClientId,
                        _options.ClientSecret,
                        nonce,
                        _options.ProductName,
                        _options.ProductVersion));
                await ExternalFrameCodec.WriteAsync(
                    pipe,
                    hello,
                    _options.MaximumFrameBytes,
                    deadline.Token).ConfigureAwait(false);
                var response = await ExternalFrameCodec.ReadAsync(
                    pipe,
                    _options.MaximumFrameBytes,
                    deadline.Token).ConfigureAwait(false)
                    ?? throw new ExternalProtocolException(
                        "EXTERNAL_DISCONNECTED",
                        "The external gateway disconnected during handshake.");
                if (!string.Equals(
                        response.RequestId,
                        requestId,
                        StringComparison.Ordinal))
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_CORRELATION_MISMATCH",
                        "The external ready response did not match the hello request.");
                }

                if (response.Kind == ExternalMessageKind.Error)
                {
                    throw RemoteFailure(response);
                }

                if (response.Kind != ExternalMessageKind.Ready)
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_READY_INVALID",
                        "The external gateway did not return a ready response.");
                }

                var ready = ExternalJson.ReadPayload<ExternalReady>(response);
                ExternalProtocolValidator.ValidateReady(ready);
                if (!string.Equals(
                        ready.Nonce,
                        nonce,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        ready.ClientId,
                        _options.ClientId,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        ready.SessionId,
                        response.SessionId,
                        StringComparison.Ordinal)
                    || ready.MaximumFrameBytes
                        > _options.MaximumFrameBytes)
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_READY_IDENTITY_MISMATCH",
                        "The external ready identity or negotiated bounds did not match the client hello.");
                }

                var currentServerIdentity =
                    await ExternalServerIdentityVerifier
                        .ObserveAndVerifyAsync(
                            pipe,
                            _options,
                            deadline.Token)
                        .ConfigureAwait(false);
                ExternalServerIdentityVerifier.EnsureContinuity(
                    serverIdentity,
                    currentServerIdentity);

                _pipe = pipe;
                Ready = ready;
                Volatile.Write(ref _sessionId, ready.SessionId);
                Volatile.Write(ref _connected, 1);
                return ready;
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                pipe.Dispose();
                throw new TimeoutException(
                    "The external gateway connection exceeded its bounded deadline.");
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<ExternalGatewayResponse> SendAsync<TRequest>(
        ExternalOperation operation,
        TRequest payload,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
            if (!IsConnected
                || _pipe is null
                || SessionId is not { } sessionId
                || Ready is not { } ready)
            {
                throw new InvalidOperationException(
                    "The external gateway client is not connected.");
            }

            if (ready.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                AbortConnectionUnsafe();
                throw new ExternalProtocolException(
                    "EXTERNAL_SESSION_EXPIRED",
                    "The external gateway session expired.");
            }

            using var deadline =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            deadline.CancelAfter(_options.RequestTimeout);
            var requestId = ExternalRequestId.New();
            try
            {
                var request = ExternalEnvelope.Create(
                    ExternalMessageKind.Request,
                    requestId,
                    operation,
                    payload,
                    sessionId,
                    idempotencyKey);
                await ExternalFrameCodec.WriteAsync(
                    _pipe,
                    request,
                    _options.MaximumFrameBytes,
                    deadline.Token).ConfigureAwait(false);
                var response = await ExternalFrameCodec.ReadAsync(
                    _pipe,
                    _options.MaximumFrameBytes,
                    deadline.Token).ConfigureAwait(false)
                    ?? throw new ExternalProtocolException(
                        "EXTERNAL_DISCONNECTED",
                        "The external gateway disconnected before responding.");
                if (!string.Equals(
                        response.RequestId,
                        requestId,
                        StringComparison.Ordinal)
                    || response.Operation != operation
                    || !string.Equals(
                        response.SessionId,
                        sessionId,
                        StringComparison.Ordinal))
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_CORRELATION_MISMATCH",
                        "The external response did not match the exact request and session.");
                }

                if (response.Kind == ExternalMessageKind.Error)
                {
                    throw RemoteFailure(response);
                }

                if (response.Kind != ExternalMessageKind.Response)
                {
                    throw new ExternalProtocolException(
                        "EXTERNAL_RESPONSE_INVALID",
                        "The external gateway returned an unexpected message kind.");
                }

                var result = ExternalJson.ReadPayload<
                    ExternalGatewayResponse>(response);
                ExternalProtocolValidator.ValidateGatewayResponse(result);
                return result;
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                AbortConnectionUnsafe();
                throw new TimeoutException(
                    "The external gateway request exceeded its bounded deadline.");
            }
            catch
            {
                AbortConnectionUnsafe();
                throw;
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private void AbortConnectionUnsafe()
    {
        var pipe = _pipe;
        _pipe = null;
        Ready = null;
        Volatile.Write(ref _sessionId, null);
        Volatile.Write(ref _connected, 0);
        try
        {
            pipe?.Dispose();
        }
        catch
        {
            // The connection is already fail-closed.
        }
    }

    private static ExternalProtocolException RemoteFailure(
        ExternalEnvelope response) =>
        new(
            response.ErrorCode ?? "EXTERNAL_REQUEST_FAILED",
            response.ErrorMessage
                ?? "The external gateway rejected the request.");

    private static string CreateNonce()
    {
        Span<byte> data = stackalloc byte[32];
        RandomNumberGenerator.Fill(data);
        return Convert.ToHexString(data).ToLowerInvariant();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _operationGate.WaitAsync(CancellationToken.None)
            .ConfigureAwait(false);
        try
        {
            var pipe = _pipe;
            var sessionId = _sessionId;
            _pipe = null;
            Ready = null;
            Volatile.Write(ref _sessionId, null);
            Volatile.Write(ref _connected, 0);
            if (pipe is null)
            {
                return;
            }

            if (pipe.IsConnected && sessionId is not null)
            {
                try
                {
                    using var deadline = new CancellationTokenSource(
                        TimeSpan.FromSeconds(1));
                    await ExternalFrameCodec.WriteAsync(
                        pipe,
                        ExternalEnvelope.Create(
                            ExternalMessageKind.Goodbye,
                            ExternalRequestId.New(),
                            ExternalOperation.None,
                            new { },
                            sessionId),
                        _options.MaximumFrameBytes,
                        deadline.Token).ConfigureAwait(false);
                }
                catch
                {
                    // Physical pipe disposal is authoritative.
                }
            }

            pipe.Dispose();
        }
        finally
        {
            _operationGate.Release();
        }
    }
}
