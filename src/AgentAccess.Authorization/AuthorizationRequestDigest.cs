using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public static class AuthorizationRequestDigest
{
    public static string Compute<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            value,
            AuthorizationJson.CreateOptions());
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static string TargetHash(AgentAccessTarget target)
    {
        var canonical = string.Join(
            "\n",
            target.ProcessName ?? string.Empty,
            target.NativeWindowHandle?.ToString(CultureInfo.InvariantCulture)
                ?? string.Empty,
            target.Role ?? string.Empty,
            target.AutomationId ?? string.Empty,
            target.ClassName ?? string.Empty,
            target.Action?.ToString() ?? string.Empty);
        return AgentAccessCredentialHasher.HashForAudit(canonical);
    }
}
