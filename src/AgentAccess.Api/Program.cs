using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentAccess.Api;
using AgentAccess.Core;
using AgentAccess.Policy;
using AgentAccess.State;
using AgentAccess.Windows;
using Microsoft.AspNetCore.Diagnostics;

var runtime = AgentAccessRuntimeOptions.FromEnvironment();
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(runtime.Urls);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 64 * 1024;
    options.AddServerHeader = false;
});

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    options.SerializerOptions.Converters.Add(
        new JsonStringEnumConverter(
            JsonNamingPolicy.CamelCase,
            allowIntegerValues: false));
});

builder.Services.AddSingleton(runtime);
builder.Services.AddSingleton<AgentAccessOperationGate>();
builder.Services.AddSingleton<UiaOperationExecutor>();
builder.Services.AddSingleton<UiaElementRegistry>();
builder.Services.AddSingleton(new UiaSnapshotOptions());
builder.Services.AddSingleton<UiaSnapshotSource>();
builder.Services.AddSingleton<IUiSnapshotSource>(services =>
    services.GetRequiredService<UiaSnapshotSource>());
builder.Services.AddSingleton<IUiWindowSource>(services =>
    services.GetRequiredService<UiaSnapshotSource>());
// AddAgentAccessObservation below registers the isolated provider action facade.
builder.Services.AddSingleton<IUiSnapshotDiffer, SnapshotDiffer>();
builder.Services.AddSingleton<IUiStateStore>(services =>
    new InMemoryUiStateStore(services.GetRequiredService<IUiSnapshotDiffer>()));
builder.Services.AddSingleton<IUiActionPolicy, DefaultUiActionPolicy>();
builder.Services.AddAgentAccessObservation();

var app = builder.Build();

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var exception = feature?.Error;
        var statusCode = exception switch
        {
            BadHttpRequestException or JsonException or ArgumentException =>
                StatusCodes.Status400BadRequest,
            InvalidOperationException => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };

        if (exception is not null)
        {
            app.Logger.LogError(exception, "Unhandled AgentAccess API request failure");
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";
        var body = new
        {
            type = "about:blank",
            title = statusCode == StatusCodes.Status500InternalServerError
                ? "AgentAccess request failed."
                : exception?.Message ?? "AgentAccess request failed.",
            status = statusCode,
            errorCode = statusCode == StatusCodes.Status500InternalServerError
                ? "INTERNAL_ERROR"
                : "INVALID_REQUEST"
        };
        await context.Response.WriteAsJsonAsync(body);
    });
});

app.Use(async (context, next) =>
{
    context.Response.Headers["Cache-Control"] = "no-store";
    context.Response.Headers["Pragma"] = "no-cache";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    await next();
});

app.MapGet("/", (UiaElementRegistry registry) => Results.Ok(new
{
    service = "AgentAccess.Api",
    version = AgentAccessVersion.Product,
    snapshotSchema = AgentAccessVersion.UiSnapshotSchema,
    actionSchema = AgentAccessVersion.UiActionRequestSchema,
    observationSchema = AgentAccessObservationVersion.Schema,
    bind = runtime.Urls,
    actionsEnabled = runtime.ActionsEnabled,
    activeRegistrySnapshotId = registry.CurrentSnapshotId,
    contract = new
    {
        structuredAccessibilityFirst = true,
        actionsRequireSnapshotBinding = true,
        actionsDisabledByDefault = true,
        observationDoesNotReplaceActionRegistry = true,
        remoteBindingSupported = false
    }
}));

app.MapGet("/v1/health", (UiaElementRegistry registry) => Results.Ok(new
{
    status = "ok",
    version = AgentAccessVersion.Product,
    platform = Environment.OSVersion.ToString(),
    actionsEnabled = runtime.ActionsEnabled,
    activeRegistrySnapshotId = registry.CurrentSnapshotId,
    registryElementCount = registry.Count,
    utc = DateTimeOffset.UtcNow
}));

app.MapGet("/v1/windows", async (IUiWindowSource source, CancellationToken ct) =>
    Results.Ok(await source.ListWindowsAsync(ct)));

app.MapPost("/v1/snapshots/active", async (
    IUiSnapshotSource source,
    IUiStateStore store,
    AgentAccessOperationGate operationGate,
    CancellationToken ct) =>
{
    await operationGate.WaitAsync(ct);
    try
    {
        var snapshot = await source.CaptureActiveWindowAsync(ct);
        var diff = store.Add(snapshot);
        return Results.Ok(new { snapshot, diff });
    }
    finally
    {
        operationGate.Release();
    }
});

app.MapPost("/v1/snapshots/window/{handle:long}", async (
    long handle,
    IUiWindowSource source,
    IUiStateStore store,
    AgentAccessOperationGate operationGate,
    CancellationToken ct) =>
{
    await operationGate.WaitAsync(ct);
    try
    {
        var snapshot = await source.CaptureWindowAsync(handle, ct);
        var diff = store.Add(snapshot);
        return Results.Ok(new { snapshot, diff });
    }
    finally
    {
        operationGate.Release();
    }
});

app.MapPost("/v1/snapshots/match", async (
    string? title,
    string? process,
    IUiWindowSource source,
    IUiStateStore store,
    IUiActionRegistryState registryState,
    AgentAccessOperationGate operationGate,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(process))
    {
        return (IResult)Results.BadRequest(new
        {
            errorCode = "SELECTOR_REQUIRED",
            error = "Provide title and/or process query parameters."
        });
    }

    await operationGate.WaitAsync(ct);
    try
    {
        var windows = await source.ListWindowsAsync(ct);
        var matches = UiWindowSelector.Match(windows, title, process);
        if (matches.Count == 0)
        {
            return (IResult)Results.NotFound(new
            {
                errorCode = "WINDOW_NOT_FOUND",
                error = "No top-level window matched the selector."
            });
        }

        if (matches.Count > 1)
        {
            return (IResult)Results.Json(new
            {
                errorCode = "AMBIGUOUS_WINDOW_SELECTOR",
                error = "More than one top-level window matched. Select one by nativeWindowHandle.",
                candidates = matches.Take(25).ToArray()
            }, statusCode: StatusCodes.Status409Conflict);
        }

        var matchedWindow = matches[0];
        var snapshot = await source.CaptureWindowAsync(matchedWindow.NativeWindowHandle, ct);
        var admission = ProviderSnapshotAdmission.TryCommitExpectedWindow(
            snapshot,
            matchedWindow.NativeWindowHandle,
            matchedWindow.ProcessId,
            store,
            registryState);
        if (admission.Status
            == ProviderSnapshotAdmissionStatus.TargetMismatch)
        {
            return Results.Json(new
            {
                errorCode = "CAPTURE_TARGET_CHANGED",
                error = "The capture provider returned a different window than the selected target."
            }, statusCode: StatusCodes.Status409Conflict);
        }

        return Results.Ok(new
        {
            snapshot,
            diff = admission.Diff,
            matchedWindow
        });
    }
    finally
    {
        operationGate.Release();
    }
});

app.MapGet("/v1/snapshots", (int? limit, IUiStateStore store) =>
{
    var safeLimit = Math.Clamp(limit ?? 20, 1, 100);
    return Results.Ok(store.Recent.Take(safeLimit).ToArray());
});

app.MapGet("/v1/snapshots/latest", (IUiStateStore store) =>
    store.Latest is null
        ? (IResult)Results.NotFound(new
        {
            errorCode = "SNAPSHOT_NOT_FOUND",
            error = "No snapshot has been captured yet."
        })
        : Results.Ok(store.Latest));

app.MapGet("/v1/snapshots/latest/diff", (IUiStateStore store) =>
    store.LatestDiff is null
        ? (IResult)Results.NotFound(new
        {
            errorCode = "DIFF_NOT_FOUND",
            error = "No snapshot diff is available yet."
        })
        : Results.Ok(store.LatestDiff));

app.MapGet("/v1/snapshots/latest/tree", (IUiStateStore store) =>
    store.Latest is null
        ? (IResult)Results.NotFound(new
        {
            errorCode = "SNAPSHOT_NOT_FOUND",
            error = "No snapshot has been captured yet."
        })
        : Results.Text(TreeFormatter.Format(store.Latest), "text/plain; charset=utf-8"));

app.MapGet("/v1/snapshots/{snapshotId}", (string snapshotId, IUiStateStore store) =>
{
    var snapshot = store.Get(snapshotId);
    return snapshot is null
        ? (IResult)Results.NotFound(new
        {
            errorCode = "SNAPSHOT_NOT_FOUND",
            error = "Snapshot not found."
        })
        : Results.Ok(snapshot);
});

app.MapGet("/v1/snapshots/{snapshotId}/tree", (string snapshotId, IUiStateStore store) =>
{
    var snapshot = store.Get(snapshotId);
    return snapshot is null
        ? (IResult)Results.NotFound(new
        {
            errorCode = "SNAPSHOT_NOT_FOUND",
            error = "Snapshot not found."
        })
        : Results.Text(TreeFormatter.Format(snapshot), "text/plain; charset=utf-8");
});

app.MapGet("/v1/snapshots/{snapshotId}/elements/{elementId}", (
    string snapshotId,
    string elementId,
    IUiStateStore store) =>
{
    var snapshot = store.Get(snapshotId);
    if (snapshot is null)
    {
        return (IResult)Results.NotFound(new
        {
            errorCode = "SNAPSHOT_NOT_FOUND",
            error = "Snapshot not found."
        });
    }

    var element = snapshot.Find(elementId);
    return element is null
        ? (IResult)Results.NotFound(new
        {
            errorCode = "ELEMENT_NOT_FOUND",
            error = "Element not found in the referenced snapshot."
        })
        : Results.Ok(element);
});

app.MapGet("/v1/elements/search", (
    string? snapshotId,
    string? q,
    string? role,
    int? limit,
    IUiStateStore store) =>
{
    var snapshot = string.IsNullOrWhiteSpace(snapshotId)
        ? store.Latest
        : store.Get(snapshotId);
    if (snapshot is null)
    {
        return (IResult)Results.NotFound(new
        {
            errorCode = "SNAPSHOT_NOT_FOUND",
            error = "Capture or reference a valid snapshot first."
        });
    }

    IEnumerable<UiElement> query = snapshot.Elements;
    if (!string.IsNullOrWhiteSpace(role))
    {
        query = query.Where(element =>
            string.Equals(element.Role, role, StringComparison.OrdinalIgnoreCase));
    }

    if (!string.IsNullOrWhiteSpace(q))
    {
        query = query.Where(element =>
            element.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || element.AutomationId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || element.ClassName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (element.Value?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    var safeLimit = Math.Clamp(limit ?? 200, 1, 500);
    return Results.Ok(new
    {
        snapshotId = snapshot.Id,
        elements = query.Take(safeLimit).ToArray()
    });
});

app.MapPost("/v1/actions/preview", async (
    UiActionRequest request,
    IUiStateStore store,
    IUiActionPolicy policy,
    UiaElementRegistry registry,
    AgentAccessOperationGate operationGate,
    CancellationToken ct) =>
{
    await operationGate.WaitAsync(ct);
    try
    {
        var context = BuildActionContext(runtime, request, store, registry);
        var decision = policy.Evaluate(context);
        return Results.Ok(new
        {
            decision,
            snapshotFound = context.Snapshot is not null,
            elementFound = context.Element is not null,
            activeRegistrySnapshotId = registry.CurrentSnapshotId
        });
    }
    finally
    {
        operationGate.Release();
    }
});

app.MapPost("/v1/actions", async (
    HttpRequest http,
    UiActionRequest request,
    IUiStateStore store,
    IUiActionPolicy policy,
    IUiActionBroker broker,
    IUiWindowSource source,
    UiaElementRegistry registry,
    IUiActionRegistryState registryState,
    AgentAccessOperationGate operationGate,
    CancellationToken ct) =>
{
    if (runtime.ActionsEnabled && !TokenMatches(http, runtime.ApiToken))
    {
        return (IResult)Results.Json(new
        {
            errorCode = "UNAUTHORIZED",
            error = "A valid X-AgentAccess-Token header is required."
        }, statusCode: StatusCodes.Status401Unauthorized);
    }

    await operationGate.WaitAsync(ct);
    try
    {
        var context = BuildActionContext(runtime, request, store, registry);
        var decision = policy.Evaluate(context);
        if (decision.Decision == UiPolicyDecisionKind.Deny)
        {
            return Results.Json(
                new { decision, result = (UiActionResult?)null },
                statusCode: StatusCodes.Status403Forbidden);
        }

        if (decision.Decision == UiPolicyDecisionKind.RequireConfirmation)
        {
            return Results.Json(
                new { decision, result = (UiActionResult?)null },
                statusCode: StatusCodes.Status409Conflict);
        }

        UiActionResult result;
        try
        {
            result = await broker.ExecuteAsync(request, ct);
        }
        finally
        {
            // Even a provider failure may happen after partial mutation. Never
            // permit another action against the pre-action registry.
            registryState.Invalidate();
        }

        UiSnapshot? postActionSnapshot = null;
        UiSnapshotDiff? diff = null;
        object? verificationError = null;
        try
        {
            if (runtime.ActionSettleDelayMs > 0)
            {
                await Task.Delay(runtime.ActionSettleDelayMs, ct);
            }

            var preActionSnapshot = context.Snapshot;
            postActionSnapshot = preActionSnapshot is not null
                ? await source.CaptureWindowAsync(
                    preActionSnapshot.Window.NativeWindowHandle,
                    ct)
                : await source.CaptureActiveWindowAsync(ct);
            if (preActionSnapshot is not null)
            {
                var admission =
                    ProviderSnapshotAdmission.TryCommitExpectedWindow(
                        postActionSnapshot,
                        preActionSnapshot.Window.NativeWindowHandle,
                        preActionSnapshot.Window.ProcessId,
                        store,
                        registryState);
                if (admission.Status
                    == ProviderSnapshotAdmissionStatus.TargetMismatch)
                {
                    postActionSnapshot = null;
                    verificationError = new
                    {
                        errorCode = "POST_ACTION_TARGET_CHANGED",
                        error = "The verification provider returned a different window than the action target."
                    };
                }
                else
                {
                    diff = admission.Diff;
                }
            }
            else
            {
                diff = store.Add(postActionSnapshot);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            app.Logger.LogWarning(
                ex,
                "Semantic action attempt completed but post-action verification capture failed");
            verificationError = new
            {
                errorCode = "POST_ACTION_CAPTURE_FAILED",
                error = "The action attempt completed, but the verification snapshot could not be captured. Capture a fresh snapshot before another action."
            };
        }

        return Results.Json(
            new
            {
                decision,
                result,
                snapshot = postActionSnapshot,
                diff,
                verificationError
            },
            statusCode: result.Succeeded
                ? StatusCodes.Status200OK
                : StatusCodes.Status422UnprocessableEntity);
    }
    finally
    {
        operationGate.Release();
    }
});

app.MapAgentAccessObservationEndpoints();
app.Run();

static UiActionContext BuildActionContext(
    AgentAccessRuntimeOptions runtime,
    UiActionRequest request,
    IUiStateStore store,
    UiaElementRegistry registry)
{
    var snapshot = store.Get(request.SnapshotId);
    var element = snapshot?.Find(request.ElementId);
    return new UiActionContext(
        runtime.ActionsEnabled,
        request,
        snapshot,
        element,
        registry.CurrentSnapshotId);
}

static bool TokenMatches(HttpRequest request, string? configuredToken)
{
    if (string.IsNullOrWhiteSpace(configuredToken)
        || !request.Headers.TryGetValue("X-AgentAccess-Token", out var provided)
        || provided.Count != 1)
    {
        return false;
    }

    var configuredHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredToken));
    var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided[0] ?? string.Empty));
    return CryptographicOperations.FixedTimeEquals(configuredHash, providedHash);
}

internal sealed class AgentAccessOperationGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public Task WaitAsync(CancellationToken cancellationToken) =>
        _semaphore.WaitAsync(cancellationToken);

    public void Release() => _semaphore.Release();

    public void Dispose() => _semaphore.Dispose();
}

internal sealed record AgentAccessRuntimeOptions(
    string[] Urls,
    bool ActionsEnabled,
    string? ApiToken,
    int ActionSettleDelayMs)
{
    public static AgentAccessRuntimeOptions FromEnvironment()
    {
        var rawUrls = Environment.GetEnvironmentVariable("AGENTACCESS_URLS")
            ?? "http://127.0.0.1:8765";
        var urls = rawUrls.Split(
            ';',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (urls.Length == 0)
        {
            throw new InvalidOperationException("AGENTACCESS_URLS must contain at least one loopback URL.");
        }

        foreach (var value in urls)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !IsLoopback(uri))
            {
                throw new InvalidOperationException(
                    $"AgentAccess v0.1 only supports loopback HTTP(S) bindings. Invalid URL: '{value}'.");
            }
        }

        var actionsEnabled = string.Equals(
            Environment.GetEnvironmentVariable("AGENTACCESS_ENABLE_ACTIONS"),
            "1",
            StringComparison.Ordinal);
        var apiToken = Environment.GetEnvironmentVariable("AGENTACCESS_API_TOKEN");
        if (actionsEnabled
            && (string.IsNullOrWhiteSpace(apiToken) || apiToken.Length < 32))
        {
            throw new InvalidOperationException(
                "AGENTACCESS_ENABLE_ACTIONS=1 requires AGENTACCESS_API_TOKEN with at least 32 characters.");
        }

        var settleDelay = 100;
        var rawSettleDelay = Environment.GetEnvironmentVariable("AGENTACCESS_ACTION_SETTLE_MS");
        if (rawSettleDelay is not null
            && (!int.TryParse(rawSettleDelay, out settleDelay)
                || settleDelay is < 0 or > 5000))
        {
            throw new InvalidOperationException(
                "AGENTACCESS_ACTION_SETTLE_MS must be an integer from 0 through 5000.");
        }

        return new AgentAccessRuntimeOptions(urls, actionsEnabled, apiToken, settleDelay);
    }

    private static bool IsLoopback(Uri uri)
    {
        if (uri.IsLoopback)
        {
            return true;
        }

        return IPAddress.TryParse(uri.Host, out var address)
            && IPAddress.IsLoopback(address);
    }
}
