using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.SecureApi;

internal static class SecureApiValidation
{
    public static bool IsSupportedActionEnvelope(SecureUiActionRequest request) =>
        string.Equals(
            request.SchemaVersion,
            AgentAccessAuthorizationVersion.Schema,
            StringComparison.Ordinal);

    public static bool IsExpectedWindow(
        UiSnapshot snapshot,
        long expectedNativeWindowHandle,
        int expectedProcessId) =>
        snapshot.Window.NativeWindowHandle == expectedNativeWindowHandle
        && snapshot.Window.ProcessId == expectedProcessId;

    public static IdempotencyBeginResult InspectIdempotencyPreflight(
        BoundedIdempotencyStore store,
        string clientId,
        string key,
        string requestDigest,
        DateTimeOffset now) =>
        store.Inspect(clientId, key, requestDigest, now);

    public static AgentAccessAuthorizationDecision Evaluate(
        AgentAccessAuthorizationService service,
        AgentAccessPrincipal principal,
        AgentAccessCapability capability,
        AgentAccessTarget target,
        DateTimeOffset now) =>
        service.Evaluate(
            new AgentAccessAuthorizationContext(
                principal,
                capability,
                target),
            now);

    public static UiElement[] FilterAuthorizedElements(
        AgentAccessAuthorizationService service,
        AgentAccessPrincipal principal,
        UiSnapshot snapshot,
        IEnumerable<UiElement> elements,
        int limit,
        DateTimeOffset now) =>
        elements
            .Where(element => Evaluate(
                service,
                principal,
                AgentAccessCapability.ElementSearch,
                SecureAuthorization.ElementTarget(snapshot, element),
                now).Allowed)
            .Take(limit)
            .ToArray();

    public static bool HasElementSearchAccess(
        AgentAccessAuthorizationService service,
        AgentAccessPrincipal principal,
        UiSnapshot snapshot,
        DateTimeOffset now) =>
        snapshot.Elements.Any(element => Evaluate(
            service,
            principal,
            AgentAccessCapability.ElementSearch,
            SecureAuthorization.ElementTarget(snapshot, element),
            now).Allowed);
}
