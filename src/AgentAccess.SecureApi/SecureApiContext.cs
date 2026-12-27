using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.SecureApi;

internal static class SecureApiContext
{
    private const string PrincipalKey = "AgentAccess.Principal";

    public static void SetPrincipal(
        HttpContext context,
        AgentAccessPrincipal principal) =>
        context.Items[PrincipalKey] = principal;

    public static AgentAccessPrincipal Principal(HttpContext context) =>
        context.Items.TryGetValue(PrincipalKey, out var value)
            && value is AgentAccessPrincipal principal
                ? principal
                : throw new InvalidOperationException(
                    "Authenticated AgentAccess principal is unavailable.");
}
