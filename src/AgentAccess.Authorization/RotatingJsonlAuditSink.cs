using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class RotatingJsonlAuditSink
{
    private static readonly HashSet<string> KnownOperations = new(
        StringComparer.Ordinal)
    {
        "actions.execute",
        "authorization.approvals.decide",
        "authorization.approvals.get",
        "authorization.approvals.list",
        "authorization.audit.read",
        "authorization.clients.create",
        "authorization.clients.disable",
        "authorization.clients.list",
        "authorization.clients.rotate-secret",
        "authorization.grants.create",
        "authorization.grants.delete",
        "authorization.grants.list",
        "authentication.request",
        "observations.start",
        "observations.stop",
        "snapshots.capture",
        "snapshots.capture.match",
        "windows.list"
    };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly long _maxBytes;
    private readonly int _retainedFiles;

    public RotatingJsonlAuditSink(
        string path,
        long maxBytes = 10 * 1024 * 1024,
        int retainedFiles = 5)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
        if (!string.Equals(
                System.IO.Path.GetExtension(_path),
                ".jsonl",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Audit path must use the .jsonl extension.",
                nameof(path));
        }

        _maxBytes = Math.Clamp(maxBytes, 64 * 1024, 1L * 1024 * 1024 * 1024);
        _retainedFiles = Math.Clamp(retainedFiles, 1, 50);
    }

    public void Append(AgentAccessAuditEvent value)
    {
        lock (_gate)
        {
            var directory = System.IO.Path.GetDirectoryName(_path)
                ?? throw new IOException("Audit path has no parent directory.");
            Directory.CreateDirectory(directory);
            RotateIfRequired();
            var json = JsonSerializer.Serialize(
                SanitizeForDurableStorage(value),
                AuthorizationJson.CreateOptions());
            File.AppendAllText(
                _path,
                json + Environment.NewLine,
                new UTF8Encoding(false));
        }
    }

    private static AgentAccessAuditEvent SanitizeForDurableStorage(
        AgentAccessAuditEvent value) =>
        value with
        {
            ClientId = SanitizeClientId(value.ClientId),
            Operation = KnownOperations.Contains(value.Operation)
                ? value.Operation
                : "operation.unknown",
            ReasonCode = SanitizeCode(value.ReasonCode, "REASON_REDACTED"),
            ProcessName = SanitizeProcessName(value.ProcessName),
            TargetHash = SanitizeHash(value.TargetHash),
            ErrorCode = value.ErrorCode is null
                ? null
                : SanitizeCode(value.ErrorCode, "ERROR_REDACTED"),
            DurationMs = value.DurationMs is double duration
                && double.IsFinite(duration)
                && duration >= 0
                    ? duration
                    : null,
            IdempotencyKeyHash = SanitizeHash(value.IdempotencyKeyHash),
            SchemaVersion = AgentAccessAuthorizationVersion.Schema,
            AuditStreamId = IsPrefixedHex(value.AuditStreamId, "audit_", 32)
                ? value.AuditStreamId
                : "audit_unknown"
        };

    private static string SanitizeClientId(string value)
    {
        if (IsPrefixedHex(value, "client_", 32)
            || string.Equals(value, "unknown", StringComparison.Ordinal)
            || value.StartsWith("unknown:", StringComparison.Ordinal)
                && IsHex(value.AsSpan("unknown:".Length), 24))
        {
            return value;
        }

        return "unknown:" + AgentAccessCredentialHasher.HashForAudit(value);
    }

    private static string SanitizeCode(string value, string fallback)
    {
        if (value.Length is >= 1 and <= 96
            && value.All(character =>
                char.IsAsciiLetterUpper(character)
                || char.IsAsciiDigit(character)
                || character == '_'))
        {
            return value;
        }

        return fallback;
    }

    private static string? SanitizeProcessName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var sanitized = new string(value
            .Trim()
            .Where(character => !char.IsControl(character))
            .Take(128)
            .ToArray());
        return sanitized.Length == 0 ? null : sanitized;
    }

    private static string? SanitizeHash(string? value) =>
        value is null
            ? null
            : IsHex(value.AsSpan(), 24)
                ? value.ToLowerInvariant()
                : AgentAccessCredentialHasher.HashForAudit(value);

    private static bool IsPrefixedHex(
        string value,
        string prefix,
        int hexLength) =>
        value.StartsWith(prefix, StringComparison.Ordinal)
        && IsHex(value.AsSpan(prefix.Length), hexLength);

    private static bool IsHex(ReadOnlySpan<char> value, int length)
    {
        if (value.Length != length)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }

    private void RotateIfRequired()
    {
        if (!File.Exists(_path)
            || new FileInfo(_path).Length < _maxBytes)
        {
            return;
        }

        for (var index = _retainedFiles - 1; index >= 1; index--)
        {
            var source = _path + "." + index.ToString(
                CultureInfo.InvariantCulture);
            var target = _path + "." + (index + 1).ToString(
                CultureInfo.InvariantCulture);
            if (File.Exists(source))
            {
                File.Move(source, target, overwrite: true);
            }
        }

        File.Move(_path, _path + ".1", overwrite: true);
        var stale = _path + "." + (_retainedFiles + 1).ToString(
            CultureInfo.InvariantCulture);
        if (File.Exists(stale))
        {
            File.Delete(stale);
        }
    }
}
