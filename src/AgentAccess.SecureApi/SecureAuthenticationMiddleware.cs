using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.SecureApi;

internal static class SecureAuthenticationMiddleware
{
    public static IApplicationBuilder UseSecureClientAuthentication(
        this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(async (context, next) =>
        {
            if (IsAnonymousPath(context.Request.Path))
            {
                await next();
                return;
            }

            var authorization = context.RequestServices
                .GetRequiredService<AgentAccessAuthorizationService>();
            var authenticationLimiter = context.RequestServices
                .GetRequiredService<AgentAccessAuthenticationLimiter>();
            var limiter = context.RequestServices
                .GetRequiredService<AgentAccessRequestLimiter>();
            var audit = context.RequestServices
                .GetRequiredService<AuthorizationAuditJournal>();
            var clientId = ReadSingleHeader(
                context.Request,
                SecureApiHeaders.ClientId);
            var secret = ReadSingleHeader(
                context.Request,
                SecureApiHeaders.ClientSecret);
            AgentAccessPrincipal? principal;
            using (var authenticationLease = authenticationLimiter.TryAcquire(
                clientId,
                DateTimeOffset.UtcNow))
            {
                if (!authenticationLease.IsAccepted)
                {
                    audit.Append(sequence => new AgentAccessAuditEvent(
                        sequence,
                        DateTimeOffset.UtcNow,
                        string.IsNullOrWhiteSpace(clientId)
                            ? "unknown"
                            : "unknown:"
                                + AgentAccessCredentialHasher.HashForAudit(clientId),
                        "authentication.request",
                        AgentAccessCapability.None,
                        AuthorizationAuditOutcome.RateLimited,
                        authenticationLease.ReasonCode
                            ?? "AUTHENTICATION_LIMIT",
                        null,
                        null,
                        null,
                        null,
                        authenticationLease.ReasonCode,
                        null,
                        null));
                    context.Response.StatusCode =
                        StatusCodes.Status429TooManyRequests;
                    context.Response.Headers["Retry-After"] = Math.Max(
                        1,
                        (int)Math.Ceiling(
                            authenticationLease.RetryAfter.TotalSeconds))
                        .ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                    await context.Response.WriteAsJsonAsync(new
                    {
                        errorCode = authenticationLease.ReasonCode,
                        error = "The authentication attempt limit was exceeded."
                    });
                    return;
                }

                principal = authorization.Authenticate(
                    clientId,
                    secret,
                    DateTimeOffset.UtcNow);
                if (principal is not null)
                {
                    authenticationLease.MarkAuthenticated();
                }
            }

            if (principal is null)
            {
                audit.Append(sequence => new AgentAccessAuditEvent(
                    sequence,
                    DateTimeOffset.UtcNow,
                    string.IsNullOrWhiteSpace(clientId)
                        ? "unknown"
                        : "unknown:"
                            + AgentAccessCredentialHasher.HashForAudit(clientId),
                    "authentication.request",
                    AgentAccessCapability.None,
                    AuthorizationAuditOutcome.Denied,
                    "AUTHENTICATION_FAILED",
                    null,
                    null,
                    null,
                    null,
                    "UNAUTHORIZED",
                    null,
                    null));
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/problem+json";
                await context.Response.WriteAsJsonAsync(new
                {
                    errorCode = "UNAUTHORIZED",
                    error = "Valid AgentAccess client credentials are required."
                });
                return;
            }

            using var lease = limiter.TryAcquire(
                principal,
                DateTimeOffset.UtcNow);
            if (!lease.IsAccepted)
            {
                audit.Append(sequence => new AgentAccessAuditEvent(
                    sequence,
                    DateTimeOffset.UtcNow,
                    principal.ClientId,
                    "authentication.request",
                    AgentAccessCapability.None,
                    AuthorizationAuditOutcome.RateLimited,
                    lease.ReasonCode ?? "REQUEST_LIMIT",
                    null,
                    null,
                    null,
                    null,
                    lease.ReasonCode,
                    null,
                    null));
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.Headers["Retry-After"] = Math.Max(
                    1,
                    (int)Math.Ceiling(lease.RetryAfter.TotalSeconds))
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
                await context.Response.WriteAsJsonAsync(new
                {
                    errorCode = lease.ReasonCode,
                    error = "The client request limit was exceeded."
                });
                return;
            }

            SecureApiContext.SetPrincipal(context, principal);
            await next();
        });
    }

    private static bool IsAnonymousPath(PathString path) =>
        path == "/" || path == "/v1/health";

    private static string? ReadSingleHeader(
        HttpRequest request,
        string name)
    {
        if (!request.Headers.TryGetValue(name, out var values)
            || values.Count != 1)
        {
            return null;
        }

        return values[0];
    }
}
