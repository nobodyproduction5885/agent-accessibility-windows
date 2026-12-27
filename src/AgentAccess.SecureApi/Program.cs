using System.Net;
using System.Text.Json;
using AgentAccess.Api;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.External.Server;
using AgentAccess.Observation;
using AgentAccess.Policy;
using AgentAccess.SecureApi;
using AgentAccess.State;
using AgentAccess.Windows;
using Microsoft.AspNetCore.Diagnostics;

var runtime = SecureApiRuntimeOptions.FromEnvironment();
var externalGatewayOptions = ExternalGatewayOptions.FromEnvironment(
    new Uri(runtime.Urls[0]),
    runtime.ActionsEnabled);
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(runtime.Urls);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 64 * 1024;
    options.AddServerHeader = false;
});

builder.Services.ConfigureHttpJsonOptions(options =>
{
    SecureApiJson.Configure(options.SerializerOptions);
});

builder.Services.AddSingleton(runtime);
builder.Services.AddSingleton<SecureApiOperationGate>();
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
    new InMemoryUiStateStore(
        services.GetRequiredService<IUiSnapshotDiffer>(),
        capacity: 100));
builder.Services.AddSingleton<IUiActionPolicy, DefaultUiActionPolicy>();
builder.Services.AddAgentAccessObservation();

builder.Services.AddSingleton(new JsonAuthorizationStore(
    runtime.AuthorizationStorePath));
builder.Services.AddSingleton<AgentAccessAuthorizationService>();
builder.Services.AddSingleton(new AgentAccessApprovalQueue(
    capacity: runtime.ApprovalCapacity,
    lifetime: TimeSpan.FromSeconds(
        runtime.ApprovalLifetimeSeconds)));
builder.Services.AddSingleton<AgentAccessAuthenticationLimiter>();
builder.Services.AddSingleton<AgentAccessRequestLimiter>();
builder.Services.AddSingleton(new BoundedIdempotencyStore(
    capacity: runtime.IdempotencyCapacity,
    lifetime: TimeSpan.FromSeconds(
        runtime.IdempotencyLifetimeSeconds)));
builder.Services.AddSingleton<AuthorizationAuditJournal>(_ =>
{
    RotatingJsonlAuditSink? sink = string.IsNullOrWhiteSpace(
        runtime.AuditPath)
        ? null
        : new RotatingJsonlAuditSink(
            runtime.AuditPath,
            runtime.AuditMaxBytes,
            runtime.AuditRetainedFiles);
    return new AuthorizationAuditJournal(
        runtime.AuditCapacity,
        sink);
});
builder.Services.AddSingleton<SecureObservationOwnership>();
builder.Services.AddAgentAccessExternalGateway(
    externalGatewayOptions);

var app = builder.Build();

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var exception = context.Features
            .Get<IExceptionHandlerFeature>()?.Error;
        var status = exception switch
        {
            BadHttpRequestException or JsonException
                or ArgumentException =>
                StatusCodes.Status400BadRequest,
            KeyNotFoundException => StatusCodes.Status404NotFound,
            AuthorizationStoreException =>
                StatusCodes.Status503ServiceUnavailable,
            InvalidOperationException =>
                StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };

        if (exception is not null)
        {
            app.Logger.LogError(
                exception,
                "Unhandled AgentAccess secure API request failure");
        }

        context.Response.StatusCode = status;
        context.Response.ContentType =
            "application/problem+json";
        await context.Response.WriteAsJsonAsync(new
        {
            type = "about:blank",
            title = status == StatusCodes.Status500InternalServerError
                ? "AgentAccess secure request failed."
                : exception?.Message
                    ?? "AgentAccess secure request failed.",
            status,
            errorCode = status switch
            {
                StatusCodes.Status404NotFound => "NOT_FOUND",
                StatusCodes.Status503ServiceUnavailable =>
                    "AUTHORIZATION_STORE_UNAVAILABLE",
                StatusCodes.Status500InternalServerError =>
                    "INTERNAL_ERROR",
                _ => "INVALID_REQUEST"
            }
        });
    });
});

app.Use(async (context, next) =>
{
    context.Response.Headers["Cache-Control"] = "no-store";
    context.Response.Headers["Pragma"] = "no-cache";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseSecureClientAuthentication();

app.MapGet("/", (
    SecureApiRuntimeOptions options,
    JsonAuthorizationStore store,
    UiaElementRegistry registry,
    ExternalGatewayHealth externalHealth) => Results.Ok(new
    {
        service = "AgentAccess.SecureApi",
        version = AgentAccessVersion.Product,
        authorizationSchema =
            AgentAccessAuthorizationVersion.Schema,
        authorizationStoreSchema =
            AgentAccessAuthorizationVersion.StoreSchema,
        snapshotSchema = AgentAccessVersion.UiSnapshotSchema,
        actionSchema = AgentAccessVersion.UiActionRequestSchema,
        observationSchema = AgentAccessObservationVersion.Schema,
        externalProtocolSchema =
            AgentAccess.External.Protocol
                .ExternalProtocolConstants.SchemaVersion,
        bind = options.Urls,
        authorizationStoreRevision = store.Snapshot().Revision,
        actionsEnabled = options.ActionsEnabled,
        activeRegistrySnapshotId = registry.CurrentSnapshotId,
        externalGateway = externalHealth.Snapshot(),
        headers = new
        {
            clientId = SecureApiHeaders.ClientId,
            clientSecret = SecureApiHeaders.ClientSecret,
            idempotencyKey = SecureApiHeaders.IdempotencyKey
        },
        contract = new
        {
            authenticatedClientsRequired = true,
            denyGrantsPrecedeAllowGrants = true,
            actionsRequireSnapshotBinding = true,
            operatorApprovalIsSeparateFromCallerConfirmation = true,
            mutatingActionsUseIdempotencyKeys = true,
            observationDoesNotReplaceActionRegistry = true,
            remoteBindingSupported = false,
            namedPipeIdentityImplemented = true,
            externalPipeEnabled = externalGatewayOptions.Enabled,
            providerPipeExposed = false
        }
    }));

app.MapGet("/v1/health", (
    SecureApiRuntimeOptions options,
    JsonAuthorizationStore store,
    AuthorizationAuditJournal audit,
    UiaElementRegistry registry,
    ExternalGatewayHealth externalHealth) => Results.Ok(new
    {
        status = "ok",
        version = AgentAccessVersion.Product,
        platform = Environment.OSVersion.ToString(),
        authorizationStoreRevision = store.Snapshot().Revision,
        authorizationStoreSchema =
            AgentAccessAuthorizationVersion.StoreSchema,
        actionsEnabled = options.ActionsEnabled,
        activeRegistrySnapshotId = registry.CurrentSnapshotId,
        registryElementCount = registry.Count,
        externalGateway = externalHealth.Snapshot(),
        durableAudit = new
        {
            enabled = audit.DurableSinkEnabled,
            healthy = audit.DurableSinkHealthy,
            errorCode = audit.DurableSinkErrorCode,
            failedAtUtc = audit.DurableSinkFailureAtUtc
        },
        utc = DateTimeOffset.UtcNow
    }));

app.MapGet("/v1/external/health", (
    ExternalGatewayHealth health) =>
        Results.Ok(health.Snapshot()));

app.MapSecureAgentAccessEndpoints();
app.MapSecureObservationEndpoints();
app.Run();
