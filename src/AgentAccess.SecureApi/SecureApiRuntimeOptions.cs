using System.Net;
using System.IO;

namespace AgentAccess.SecureApi;

internal sealed record SecureApiRuntimeOptions(
    string[] Urls,
    string AuthorizationStorePath,
    string? AuditPath,
    bool ActionsEnabled,
    int ActionSettleDelayMs,
    int ApprovalCapacity,
    int ApprovalLifetimeSeconds,
    int IdempotencyCapacity,
    int IdempotencyLifetimeSeconds,
    int AuditCapacity,
    long AuditMaxBytes,
    int AuditRetainedFiles)
{
    public static SecureApiRuntimeOptions FromEnvironment()
    {
        var urls = ReadUrls(
            Environment.GetEnvironmentVariable("AGENTACCESS_SECURE_URLS")
                ?? "http://127.0.0.1:8766");
        var local = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
        {
            throw new InvalidOperationException(
                "LocalApplicationData is unavailable.");
        }

        var root = Path.Combine(local, "AgentAccess");
        var storePath = Environment.GetEnvironmentVariable(
            "AGENTACCESS_AUTH_STORE");
        if (string.IsNullOrWhiteSpace(storePath))
        {
            storePath = Path.Combine(root, "authorization.json");
        }

        var auditPath = Environment.GetEnvironmentVariable(
            "AGENTACCESS_AUDIT_PATH");
        if (auditPath is null)
        {
            auditPath = Path.Combine(root, "audit", "authorization.jsonl");
        }
        else if (string.IsNullOrWhiteSpace(auditPath))
        {
            auditPath = null;
        }

        var fullStorePath = Path.GetFullPath(storePath);
        var fullAuditPath = auditPath is null
            ? null
            : Path.GetFullPath(auditPath);
        if (fullAuditPath is not null
            && string.Equals(
                fullStorePath,
                fullAuditPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Authorization store and audit paths must be different files.");
        }

        return new SecureApiRuntimeOptions(
            urls,
            fullStorePath,
            fullAuditPath,
            string.Equals(
                Environment.GetEnvironmentVariable(
                    "AGENTACCESS_SECURE_ENABLE_ACTIONS"),
                "1",
                StringComparison.Ordinal),
            ReadInt("AGENTACCESS_ACTION_SETTLE_MS", 100, 0, 5_000),
            ReadInt("AGENTACCESS_APPROVAL_CAPACITY", 256, 16, 10_000),
            ReadInt("AGENTACCESS_APPROVAL_LIFETIME_SECONDS", 300, 15, 86_400),
            ReadInt("AGENTACCESS_IDEMPOTENCY_CAPACITY", 1_000, 32, 100_000),
            ReadInt("AGENTACCESS_IDEMPOTENCY_LIFETIME_SECONDS", 900, 30, 86_400),
            ReadInt("AGENTACCESS_AUDIT_CAPACITY", 5_000, 100, 100_000),
            ReadLong(
                "AGENTACCESS_AUDIT_MAX_BYTES",
                10L * 1024 * 1024,
                64L * 1024,
                1L * 1024 * 1024 * 1024),
            ReadInt("AGENTACCESS_AUDIT_RETAINED_FILES", 5, 1, 50));
    }

    private static string[] ReadUrls(string raw)
    {
        var values = raw.Split(
            ';',
            StringSplitOptions.TrimEntries
                | StringSplitOptions.RemoveEmptyEntries);
        if (values.Length == 0)
        {
            throw new InvalidOperationException(
                "AGENTACCESS_SECURE_URLS must contain a loopback URL.");
        }

        foreach (var value in values)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp
                    && uri.Scheme != Uri.UriSchemeHttps)
                || !IsLoopback(uri))
            {
                throw new InvalidOperationException(
                    $"Secure API accepts loopback HTTP(S) only. Invalid URL: '{value}'.");
            }
        }

        return values;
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

    private static int ReadInt(
        string name,
        int fallback,
        int minimum,
        int maximum)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (raw is null)
        {
            return fallback;
        }

        if (!int.TryParse(raw, out var value)
            || value < minimum
            || value > maximum)
        {
            throw new InvalidOperationException(
                $"{name} must be an integer from {minimum} through {maximum}.");
        }

        return value;
    }

    private static long ReadLong(
        string name,
        long fallback,
        long minimum,
        long maximum)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        if (raw is null)
        {
            return fallback;
        }

        if (!long.TryParse(raw, out var value)
            || value < minimum
            || value > maximum)
        {
            throw new InvalidOperationException(
                $"{name} must be an integer from {minimum} through {maximum}.");
        }

        return value;
    }
}
