using AgentAccess.Authorization;
using AgentAccess.Core;

namespace AgentAccess.SecureApi;

internal static class SecureApiHeaders
{
    public const string ClientId = "X-AgentAccess-Client-Id";
    public const string ClientSecret = "X-AgentAccess-Client-Secret";
    public const string IdempotencyKey = "Idempotency-Key";
}
