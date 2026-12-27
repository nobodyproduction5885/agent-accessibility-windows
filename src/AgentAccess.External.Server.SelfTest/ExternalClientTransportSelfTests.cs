using System.IO.Pipes;
using AgentAccess.External.Client;
using AgentAccess.External.Protocol;

internal static class ExternalClientTransportSelfTests
{
    private const int MaximumFrameBytes = 64 * 1024;
    public const int TestCount = 4;

    public static async Task<int> RunAsync()
    {
        var tests = new (string Name, Func<Task> Run)[]
        {
            ("client negotiates revision-bound ready", ReadyNegotiationAsync),
            ("correlated remote error invalidates connection", RemoteErrorAsync),
            ("correlation mismatch invalidates connection", CorrelationMismatchAsync),
            ("request timeout invalidates connection", RequestTimeoutAsync)
        };
        var failures = new List<string>();
        foreach (var test in tests)
        {
            try
            {
                await test.Run().ConfigureAwait(false);
                Console.WriteLine("PASS " + test.Name);
            }
            catch (Exception ex)
            {
                failures.Add(test.Name + ": " + ex.Message);
                Console.Error.WriteLine("FAIL " + test.Name + ": " + ex.Message);
            }
        }

        Console.WriteLine(
            $"External client transport self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
        return failures.Count;
    }

    private static async Task ReadyNegotiationAsync()
    {
        await RunScenarioAsync(
            async pipe =>
            {
                _ = await HandshakeAsync(pipe).ConfigureAwait(false);
            },
            async client =>
            {
                var ready = await client.ConnectAsync().ConfigureAwait(false);
                Equal(7L, ready.AuthorizationRevision);
                Equal(16 * 1024, ready.MaximumResponseBytes);
                True(client.IsConnected);
            }).ConfigureAwait(false);
    }

    private static async Task RemoteErrorAsync()
    {
        await RunScenarioAsync(
            async pipe =>
            {
                var sessionId = await HandshakeAsync(pipe).ConfigureAwait(false);
                var request = await ReadRequiredAsync(pipe).ConfigureAwait(false);
                await ExternalFrameCodec.WriteAsync(
                    pipe,
                    ExternalEnvelope.Create(
                        ExternalMessageKind.Error,
                        request.RequestId,
                        request.Operation,
                        new { },
                        sessionId,
                        errorCode: "EXTERNAL_AUTHORIZATION_REVISION_CHANGED",
                        errorMessage: "Reconnect."),
                    MaximumFrameBytes).ConfigureAwait(false);
            },
            async client =>
            {
                _ = await client.ConnectAsync().ConfigureAwait(false);
                await ExpectCodeAsync(
                    () => client.SendAsync(
                        ExternalOperation.WindowsList,
                        new { }),
                    "EXTERNAL_AUTHORIZATION_REVISION_CHANGED")
                    .ConfigureAwait(false);
                False(client.IsConnected);
            }).ConfigureAwait(false);
    }

    private static async Task CorrelationMismatchAsync()
    {
        await RunScenarioAsync(
            async pipe =>
            {
                var sessionId = await HandshakeAsync(pipe).ConfigureAwait(false);
                var request = await ReadRequiredAsync(pipe).ConfigureAwait(false);
                await ExternalFrameCodec.WriteAsync(
                    pipe,
                    ExternalEnvelope.Create(
                        ExternalMessageKind.Response,
                        request.RequestId + "x",
                        request.Operation,
                        new ExternalGatewayResponse(
                            200,
                            "application/json",
                            System.Text.Json.JsonSerializer.SerializeToElement(
                                new { ok = true })),
                        sessionId),
                    MaximumFrameBytes).ConfigureAwait(false);
            },
            async client =>
            {
                _ = await client.ConnectAsync().ConfigureAwait(false);
                await ExpectCodeAsync(
                    () => client.SendAsync(
                        ExternalOperation.WindowsList,
                        new { }),
                    "EXTERNAL_CORRELATION_MISMATCH")
                    .ConfigureAwait(false);
                False(client.IsConnected);
            }).ConfigureAwait(false);
    }

    private static async Task RequestTimeoutAsync()
    {
        await RunScenarioAsync(
            async pipe =>
            {
                _ = await HandshakeAsync(pipe).ConfigureAwait(false);
                _ = await ReadRequiredAsync(pipe).ConfigureAwait(false);
                await Task.Delay(500).ConfigureAwait(false);
            },
            async client =>
            {
                _ = await client.ConnectAsync().ConfigureAwait(false);
                try
                {
                    _ = await client.SendAsync(
                        ExternalOperation.WindowsList,
                        new { }).ConfigureAwait(false);
                    throw new InvalidOperationException(
                        "Expected request timeout.");
                }
                catch (TimeoutException)
                {
                }

                False(client.IsConnected);
            },
            requestTimeout: TimeSpan.FromMilliseconds(150))
            .ConfigureAwait(false);
    }

    private static async Task RunScenarioAsync(
        Func<NamedPipeServerStream, Task> serverAction,
        Func<ExternalGatewayClient, Task> clientAction,
        TimeSpan? requestTimeout = null)
    {
        var pipeName = "agentaccess-client-test-"
            + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        var serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync().ConfigureAwait(false);
            await serverAction(server).ConfigureAwait(false);
        });
        await using var client = new ExternalGatewayClient(
            new ExternalClientOptions(
                pipeName,
                "client_test",
                "secret_test",
                Environment.ProcessPath!,
                null,
                "AgentAccess.External.Client.SelfTest",
                "0.6.0-dev",
                TimeSpan.FromSeconds(2),
                requestTimeout ?? TimeSpan.FromSeconds(2),
                MaximumFrameBytes));
        await clientAction(client).ConfigureAwait(false);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(5))
            .ConfigureAwait(false);
    }

    private static async Task<string> HandshakeAsync(
        NamedPipeServerStream pipe)
    {
        var helloEnvelope = await ReadRequiredAsync(pipe).ConfigureAwait(false);
        var hello = ExternalJson.ReadPayload<ExternalHello>(helloEnvelope);
        var sessionId = "session_test";
        await ExternalFrameCodec.WriteAsync(
            pipe,
            ExternalEnvelope.Create(
                ExternalMessageKind.Ready,
                helloEnvelope.RequestId,
                ExternalOperation.None,
                new ExternalReady(
                    sessionId,
                    hello.ClientId,
                    "binding_test",
                    AuthorizationRevision: 7,
                    "0.6.0-dev",
                    ExternalProtocolConstants.SchemaVersion,
                    MaximumFrameBytes,
                    MaximumResponseBytes: 16 * 1024,
                    RequestTimeoutMs: 2000,
                    ActionsAvailable: false,
                    DateTimeOffset.UtcNow.AddMinutes(1),
                    hello.Nonce),
                sessionId),
            MaximumFrameBytes).ConfigureAwait(false);
        return sessionId;
    }

    private static async Task<ExternalEnvelope> ReadRequiredAsync(
        Stream stream) =>
        await ExternalFrameCodec.ReadAsync(
            stream,
            MaximumFrameBytes).ConfigureAwait(false)
        ?? throw new InvalidOperationException("Expected external frame.");

    private static async Task ExpectCodeAsync(
        Func<Task> action,
        string expectedCode)
    {
        try
        {
            await action().ConfigureAwait(false);
            throw new InvalidOperationException(
                "Expected error " + expectedCode);
        }
        catch (ExternalProtocolException ex)
        {
            Equal(expectedCode, ex.ErrorCode);
        }
    }

    private static void True(bool value)
    {
        if (!value) throw new InvalidOperationException("Expected true.");
    }

    private static void False(bool value)
    {
        if (value) throw new InvalidOperationException("Expected false.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', received '{actual}'.");
        }
    }
}
