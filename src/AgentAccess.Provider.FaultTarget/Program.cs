using System.Buffers.Binary;
using System.Globalization;
using System.IO.Pipes;
using AgentAccess.Core;
using AgentAccess.Provider.Protocol;

var options = FaultOptions.Parse(args);
var mode = (Environment.GetEnvironmentVariable(
    "AGENTACCESS_PROVIDER_FAULT_MODE") ?? "normal")
    .Trim()
    .ToLowerInvariant();

if (mode == "cleanexit")
{
    return;
}

using var pipe = new NamedPipeClientStream(
    ".",
    options.PipeName,
    PipeDirection.InOut,
    PipeOptions.Asynchronous);
using var writeGate = new SemaphoreSlim(1, 1);
await pipe.ConnectAsync(TimeSpan.FromSeconds(10));

if (mode == "exitafterconnect")
{
    return;
}

if (mode == "delayedhandshake")
{
    await Task.Delay(TimeSpan.FromSeconds(30));
}

var hello = ProviderEnvelope.Create(
    ProviderMessageKind.Hello,
    ProviderRequestId.New(),
    options.Generation,
    ProviderOperation.None,
    new ProviderHello(
        options.Nonce,
        Environment.ProcessId,
        options.ParentProcessId,
        AgentAccessVersion.Product,
        mode == "unsupportedprotocol"
            ? "999.0"
            : ProviderProtocolConstants.SchemaVersion),
    options.Nonce);
await WriteEnvelopeAsync(
    pipe,
    writeGate,
    hello,
    options.MaximumFrameBytes);

var ready = await ProviderFrameCodec.ReadAsync(
    pipe,
    options.MaximumFrameBytes);
if (ready?.Kind != ProviderMessageKind.Ready)
{
    return;
}

using var lifetime = new CancellationTokenSource();
var heartbeat = mode is "noheartbeat" or "hungpingnoheartbeat"
    ? Task.CompletedTask
    : EmitHeartbeatsAsync(pipe, writeGate, options, lifetime.Token);
long captureSequence = 0;

try
{
    while (true)
    {
        var request = await ProviderFrameCodec.ReadAsync(
            pipe,
            options.MaximumFrameBytes);
        if (request is null)
        {
            break;
        }

        if (mode == "delayedresponse")
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
        else if (mode == "delayedshutdown"
            && request.Operation == ProviderOperation.Shutdown)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }
        else if (mode == "cancellablelate")
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300));
        }
        else if (mode == "hang"
            || (mode == "hungpingnoheartbeat"
                && request.Operation == ProviderOperation.Ping))
        {
            await Task.Delay(Timeout.InfiniteTimeSpan);
        }
        else if (mode == "crash")
        {
            Environment.Exit(91);
        }
        else if (mode == "malformedframe")
        {
            await WriteInvalidHeaderAsync(
                pipe,
                writeGate,
                invalidMagic: true,
                oversized: false);
            break;
        }
        else if (mode == "oversizedframe")
        {
            await WriteInvalidHeaderAsync(
                pipe,
                writeGate,
                invalidMagic: false,
                oversized: true);
            break;
        }
        else if (mode == "partialresponse")
        {
            await WritePartialFrameAsync(pipe, writeGate, options);
            break;
        }
        else if (mode == "malformedevent")
        {
            await WriteEnvelopeAsync(
                pipe,
                writeGate,
                ProviderEnvelope.Create(
                    ProviderMessageKind.Event,
                    ProviderRequestId.New(),
                    options.Generation,
                    ProviderOperation.StartObservation,
                    new { unexpected = true }),
                options.MaximumFrameBytes);
            break;
        }
        else if (mode == "invaliddropevent")
        {
            await WriteEnvelopeAsync(
                pipe,
                writeGate,
                ProviderEnvelope.Create(
                    ProviderMessageKind.Event,
                    ProviderRequestId.New(),
                    options.Generation,
                    ProviderOperation.StartObservation,
                    new ProviderObservationSignalEvent(
                        "fault-session",
                        new UiObservationSignal(
                            UiObservationSignalKind.PropertyChanged,
                            DateTimeOffset.UtcNow),
                        DroppedBefore: -1)),
                options.MaximumFrameBytes);
            break;
        }
        else if (mode == "nulleventsignal")
        {
            await WriteEnvelopeAsync(
                pipe,
                writeGate,
                ProviderEnvelope.Create(
                    ProviderMessageKind.Event,
                    ProviderRequestId.New(),
                    options.Generation,
                    ProviderOperation.StartObservation,
                    new ProviderObservationSignalEvent(
                        "fault-session",
                        null!)),
                options.MaximumFrameBytes);
            break;
        }
        else if (mode == "actionunknownoutcome"
            && request.Operation == ProviderOperation.ExecuteAction)
        {
            Environment.Exit(92);
        }

        var generation = mode == "stalegeneration"
            ? options.Generation + 1
            : options.Generation;
        var requestId = mode == "wrongrequestid"
            ? ProviderRequestId.New()
            : request.RequestId;
        var response = BuildResponse(
            request,
            requestId,
            generation,
            mode,
            ref captureSequence);
        await WriteEnvelopeAsync(
            pipe,
            writeGate,
            response,
            options.MaximumFrameBytes);
        if (mode == "duplicateresponse")
        {
            await WriteEnvelopeAsync(
                pipe,
                writeGate,
                response,
                options.MaximumFrameBytes);
        }

        if (mode == "exitaftercapture"
            && request.Operation is ProviderOperation.CaptureActiveWindow
                or ProviderOperation.CaptureWindow
                or ProviderOperation.CaptureObservationWindow)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            Environment.Exit(93);
        }

        if (mode == "eventflood")
        {
            for (var index = 0; index < 2_000; index++)
            {
                var item = ProviderEnvelope.Create(
                    ProviderMessageKind.Event,
                    ProviderRequestId.New(),
                    options.Generation,
                    ProviderOperation.StartObservation,
                    new ProviderObservationSignalEvent(
                        "fault-session",
                        new UiObservationSignal(
                            UiObservationSignalKind.PropertyChanged,
                            DateTimeOffset.UtcNow)));
                await WriteEnvelopeAsync(
                    pipe,
                    writeGate,
                    item,
                    options.MaximumFrameBytes);
            }
        }

        if (request.Operation == ProviderOperation.Shutdown)
        {
            break;
        }
    }
}
finally
{
    lifetime.Cancel();
    try
    {
        await heartbeat;
    }
    catch
    {
        // Fault target exits deterministically.
    }
}

static ProviderEnvelope BuildResponse(
    ProviderEnvelope request,
    string requestId,
    long generation,
    string mode,
    ref long captureSequence)
{
    if (mode.StartsWith("native", StringComparison.Ordinal)
        && request.Operation is ProviderOperation.ListWindows
            or ProviderOperation.CaptureWindow
            or ProviderOperation.CaptureObservationWindow
            or ProviderOperation.ExecuteAction)
    {
        return ProviderEnvelope.Create(ProviderMessageKind.Response, requestId,
            generation, request.Operation,
            AgentAccess.Windows.NativeBackgroundProbe.Handle(request, generation, mode));
    }
    object payload = request.Operation switch
    {
        ProviderOperation.Ping => new ProviderPingResponse(
            DateTimeOffset.UtcNow,
            Environment.ProcessId,
            generation,
            0),
        ProviderOperation.ListWindows => new ProviderListWindowsResponse(
            mode == "nullwindowlist"
                ? null!
                : Array.Empty<UiWindowCandidate>()),
        ProviderOperation.CaptureActiveWindow
            or ProviderOperation.CaptureWindow
            or ProviderOperation.CaptureObservationWindow =>
            BuildCaptureResponse(
                request,
                generation,
                mode,
                checked(++captureSequence)),
        ProviderOperation.ExecuteAction => BuildActionResponse(
            request,
            generation,
            mode: mode),
        ProviderOperation.StartObservation => BuildObservationResponse(
            request,
            accepted: true,
            start: true,
            mode: mode),
        ProviderOperation.StopObservation => BuildObservationResponse(
            request,
            accepted: true,
            start: false,
            mode),
        ProviderOperation.IsWindowAlive => new ProviderWindowAliveResponse(
            1,
            true),
        ProviderOperation.Shutdown => new ProviderShutdownResponse(true),
        _ => new { accepted = true }
    };
    return ProviderEnvelope.Create(
        ProviderMessageKind.Response,
        requestId,
        generation,
        request.Operation,
        payload);
}

static ProviderCaptureResponse BuildCaptureResponse(
    ProviderEnvelope envelope,
    long generation,
    string mode,
    long captureSequence)
{
    var request = ProviderJson.ReadPayload<ProviderCaptureRequest>(envelope);
    var handle = request.NativeWindowHandle ?? 1;
    if (mode == "wrongcapturehandle"
        && request.NativeWindowHandle is not null)
    {
        handle = checked(handle + 1);
    }

    const string elementId = "fault-root";
    var value = mode == "passwordvalue"
        ? "synthetic-redaction-probe"
        : mode == "capturecontentoverflow"
            ? new string('x', checked(request.MaxValueLength + 1))
            : request.MaxValueLength.ToString(CultureInfo.InvariantCulture);
    var element = new UiElement(
        elementId,
        ParentId: null,
        Role: "window",
        Name: "Synthetic provider fault target",
        Value: value,
        AutomationId: "FaultRoot",
        ClassName: "FaultWindow",
        FrameworkId: "Synthetic",
        LocalizedControlType: "window",
        Bounds: new UiBounds(0, 0, 640, 480),
        State: new UiElementState(
            Enabled: true,
            Offscreen: false,
            Focused: false,
            KeyboardFocusable: true,
            Password: mode == "passwordvalue",
            ReadOnly: true),
        SupportedPatterns: Array.Empty<string>(),
        SupportedActions: Array.Empty<UiActionKind>(),
        Children: mode == "danglingsnapshotgraph"
            ? new[] { "missing-child" }
            : Array.Empty<string>(),
        Depth: mode == "capturecontentoverflow"
            ? checked(request.MaxDepth + 1)
            : 0,
        ProcessId: mode == "mismatchedrootidentity"
            ? Environment.ProcessId + 1
            : Environment.ProcessId,
        NativeWindowHandle: mode == "mismatchedrootidentity"
            ? checked(handle + 1)
            : handle,
        RuntimeId: new[] { 1 },
        Fingerprint: "fault-root");
    var snapshot = new UiSnapshot(
        mode == "duplicatesnapshot"
            ? $"fault-duplicate-{generation}"
            : mode == "reusesnapshotaftereviction"
                && captureSequence is 1 or 202
                ? $"fault-reused-after-eviction-{generation}"
            : request.PublishActionRegistry
                ? $"fault-capture-{generation}-{captureSequence}"
                : $"fault-observation-{generation}-{captureSequence}",
        DateTimeOffset.UtcNow,
        new UiWindow(
            elementId,
            "Synthetic provider fault target",
            Environment.ProcessId,
            "AgentAccess.Provider.FaultTarget",
            handle),
        FocusedElementId: mode == "mismatchedfocusidentity"
            ? elementId
            : null,
        Elements: new[] { element },
        Truncated: mode == "mismatchedcapturediagnostics",
        mode == "mismatchedcapturebounds"
            ? checked(request.MaxDepth + 1)
            : request.MaxDepth,
        mode == "mismatchedcapturebounds"
            ? checked(request.MaxElements + 1)
            : request.MaxElements,
        SchemaVersion: mode == "wrongsnapshotschema"
            ? "999.0"
            : AgentAccessVersion.UiSnapshotSchema);
    if (mode == "nullsnapshotwindow")
    {
        snapshot = snapshot with { Window = null! };
    }

    var registryToken = mode switch
    {
        "missingregistrytoken" => null,
        "observationregistrytoken" => "unexpected-registry-token",
        "overlongregistrytoken" => new string(
            'r',
            ProviderProtocolConstants.MaximumRegistryTokenLength + 1),
        _ when request.PublishActionRegistry => "fault-registry-token",
        _ => null
    };
    var response = new ProviderCaptureResponse(
        snapshot,
        generation,
        registryToken,
        new ProviderCaptureDiagnostics(
            DurationMs: mode == "negativecaptureduration" ? -1 : 0,
            ElementCount: 1,
            Truncated: false,
            FailureCode: mode switch
            {
                "invalidcapturefailurecode" => "invalid-code",
                "overlongcapturefailurecode" => new string('A', 97),
                _ => null
            }));
    return mode switch
    {
        "nullsnapshot" => response with { Snapshot = null! },
        "nullcapturediagnostics" => response with
        {
            Diagnostics = null!
        },
        _ => response
    };
}

static ProviderExecuteActionResponse BuildActionResponse(
    ProviderEnvelope envelope,
    long generation,
    string mode)
{
    var request = ProviderJson.ReadPayload<
        ProviderExecuteActionRequest>(envelope);
    var snapshotId = mode == "wrongactionsnapshot"
        ? $"{request.Action.SnapshotId}-wrong"
        : request.Action.SnapshotId;
    var elementId = mode == "wrongactionelement"
        ? $"{request.Action.ElementId}-wrong"
        : request.Action.ElementId;
    var action = mode == "wrongactionkind"
        ? request.Action.Action == UiActionKind.Focus
            ? UiActionKind.Invoke
            : UiActionKind.Focus
        : request.Action.Action;
    if (mode == "rawactionfailure")
    {
        Console.Error.WriteLine("SYNTHETIC_PRIVATE_UI_VALUE_PATH_TITLE_SECRET");
        Console.Out.WriteLine("SYNTHETIC_PRIVATE_UI_VALUE_PATH_TITLE_SECRET");
    }
    var succeeded = mode is not "missingactionerror" and not "rawactionfailure";
    var response = new ProviderExecuteActionResponse(
        new UiActionResult(
            succeeded,
            snapshotId,
            elementId,
            action,
            mode == "nullactionmessage"
                ? null!
                : mode == "rawactionfailure"
                    ? "SYNTHETIC_PRIVATE_UI_VALUE_PATH_TITLE_SECRET"
                    : "Synthetic provider action accepted.",
            mode switch
            {
                "rawactionfailure" => "SYNTHETIC_PRIVATE_UI_VALUE_PATH_TITLE_SECRET",
                "actionerroronsuccess" => "SYNTHETIC_ERROR",
                "missingactionerror" => null,
                _ => null
            }),
        RegistryInvalidated: mode != "missingregistryinvalidation",
        generation);
    return mode == "nullactionresult"
        ? response with { Result = null! }
        : response;
}

static ProviderObservationResponse BuildObservationResponse(
    ProviderEnvelope envelope,
    bool accepted,
    bool start,
    string mode)
{
    var sessionId = start
        ? ProviderJson.ReadPayload<ProviderStartObservationRequest>(
            envelope).SessionId
        : ProviderJson.ReadPayload<ProviderStopObservationRequest>(
            envelope).SessionId;
    return new ProviderObservationResponse(
        sessionId,
        accepted && !(mode == "rejectstopobservation" && !start));
}

static async Task EmitHeartbeatsAsync(
    Stream stream,
    SemaphoreSlim writeGate,
    FaultOptions options,
    CancellationToken cancellationToken)
{
    try
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(
                options.HeartbeatInterval,
                cancellationToken);
            var heartbeat = ProviderEnvelope.Create(
                ProviderMessageKind.Heartbeat,
                ProviderRequestId.New(),
                options.Generation,
                ProviderOperation.Ping,
                new ProviderPingResponse(
                    DateTimeOffset.UtcNow,
                    Environment.ProcessId,
                    options.Generation,
                    0));
            await WriteEnvelopeAsync(
                stream,
                writeGate,
                heartbeat,
                options.MaximumFrameBytes,
                cancellationToken);
        }
    }
    catch (OperationCanceledException)
        when (cancellationToken.IsCancellationRequested)
    {
        // Expected.
    }
}

static async Task WriteInvalidHeaderAsync(
    Stream stream,
    SemaphoreSlim writeGate,
    bool invalidMagic,
    bool oversized)
{
    var header = new byte[ProviderProtocolConstants.HeaderLength];
    BinaryPrimitives.WriteUInt32LittleEndian(
        header.AsSpan(0, 4),
        invalidMagic ? 0xDEADBEEF : ProviderProtocolConstants.FrameMagic);
    BinaryPrimitives.WriteUInt16LittleEndian(
        header.AsSpan(4, 2),
        ProviderProtocolConstants.FrameVersion);
    BinaryPrimitives.WriteInt32LittleEndian(
        header.AsSpan(8, 4),
        oversized
            ? ProviderProtocolConstants.MaximumFrameBytes + 1
            : 4);
    await writeGate.WaitAsync();
    try
    {
        await stream.WriteAsync(header);
        await stream.WriteAsync(new byte[4]);
        await stream.FlushAsync();
    }
    finally
    {
        writeGate.Release();
    }
}

static async Task WritePartialFrameAsync(
    Stream stream,
    SemaphoreSlim writeGate,
    FaultOptions options)
{
    var header = new byte[ProviderProtocolConstants.HeaderLength];
    BinaryPrimitives.WriteUInt32LittleEndian(
        header.AsSpan(0, 4),
        ProviderProtocolConstants.FrameMagic);
    BinaryPrimitives.WriteUInt16LittleEndian(
        header.AsSpan(4, 2),
        ProviderProtocolConstants.FrameVersion);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), 100);
    await writeGate.WaitAsync();
    try
    {
        await stream.WriteAsync(header);
        await stream.WriteAsync(new byte[7]);
        await stream.FlushAsync();
    }
    finally
    {
        writeGate.Release();
    }
}

static async Task WriteEnvelopeAsync(
    Stream stream,
    SemaphoreSlim writeGate,
    ProviderEnvelope envelope,
    int maximumFrameBytes,
    CancellationToken cancellationToken = default)
{
    await writeGate.WaitAsync(cancellationToken);
    try
    {
        await ProviderFrameCodec.WriteAsync(
            stream,
            envelope,
            maximumFrameBytes,
            cancellationToken);
    }
    finally
    {
        writeGate.Release();
    }
}

internal sealed record FaultOptions(
    string PipeName,
    string Nonce,
    long Generation,
    int ParentProcessId,
    int MaximumFrameBytes,
    TimeSpan HeartbeatInterval)
{
    private const int DefaultHeartbeatIntervalMilliseconds = 2000;
    private const int MinimumHeartbeatIntervalMilliseconds = 250;
    private const int MaximumHeartbeatIntervalMilliseconds = 60000;

    public static FaultOptions Parse(string[] args)
    {
        var values = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index += 2)
        {
            if (index + 1 >= args.Length
                || !values.TryAdd(args[index], args[index + 1]))
            {
                throw new ArgumentException("Invalid fault-target options.");
            }
        }

        return new FaultOptions(
            Required("--pipe"),
            Required("--nonce"),
            ParseLong("--generation"),
            checked((int)ParseLong("--parent-pid")),
            checked((int)ParseLong("--max-frame-bytes")),
            TimeSpan.FromMilliseconds(ParseHeartbeatInterval()));

        string Required(string name) =>
            values.TryGetValue(name, out var value)
            && !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException(
                    $"Missing fault-target option '{name}'.");
        long ParseLong(string name) =>
            long.TryParse(
                Required(name),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value)
            && value > 0
                ? value
                : throw new ArgumentException(
                    $"Invalid fault-target option '{name}'.");
        int ParseHeartbeatInterval()
        {
            if (!values.TryGetValue(
                    "--heartbeat-interval-ms",
                    out var raw))
            {
                return DefaultHeartbeatIntervalMilliseconds;
            }

            if (!int.TryParse(
                    raw,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var value)
                || value is < MinimumHeartbeatIntervalMilliseconds
                    or > MaximumHeartbeatIntervalMilliseconds)
            {
                throw new ArgumentOutOfRangeException(
                    "--heartbeat-interval-ms");
            }

            return value;
        }
    }
}
