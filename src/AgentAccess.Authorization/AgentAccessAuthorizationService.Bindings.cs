using System.Security.Cryptography;

namespace AgentAccess.Authorization;

public sealed partial class AgentAccessAuthorizationService
{
    public IReadOnlyList<AgentAccessWindowsIdentityBindingRecord>
        ListWindowsIdentityBindings(string? clientId = null)
    {
        var bindings = Snapshot().WindowsIdentityBindings
            ?? Array.Empty<AgentAccessWindowsIdentityBindingRecord>();
        return bindings
            .Where(binding => clientId is null
                || string.Equals(
                    binding.ClientId,
                    clientId,
                    StringComparison.Ordinal))
            .OrderBy(binding => binding.ClientId, StringComparer.Ordinal)
            .ThenBy(binding => binding.CreatedAtUtc)
            .ToArray();
    }

    public AgentAccessWindowsIdentityBindingRecord
        CreateWindowsIdentityBinding(
            CreateAgentAccessWindowsIdentityBindingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSchema(request.SchemaVersion);
        if (!JsonAuthorizationStore.IsValidSid(request.UserSid))
        {
            throw new ArgumentException(
                "Windows identity binding requires a valid SID string.",
                nameof(request));
        }

        var executablePath = NormalizeExecutablePath(
            request.ExecutablePath);
        var executableSha256 = NormalizeExecutableSha256(
            request.ExecutableSha256);
        var description = NormalizeDescription(request.Description);
        var now = DateTimeOffset.UtcNow;
        if (request.ExpiresAtUtc is DateTimeOffset expiry
            && expiry <= now)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Binding expiry must be in the future.");
        }

        return _store.Mutate(document =>
        {
            var client = document.Clients.FirstOrDefault(candidate =>
                string.Equals(
                    candidate.ClientId,
                    request.ClientId,
                    StringComparison.Ordinal))
                ?? throw new KeyNotFoundException("Client was not found.");
            if (client.Disabled
                || client.ExpiresAtUtc is DateTimeOffset clientExpiry
                    && clientExpiry <= now)
            {
                throw new InvalidOperationException(
                    "An unavailable client cannot receive a Windows identity binding.");
            }

            var bindings = document.WindowsIdentityBindings
                ?? Array.Empty<AgentAccessWindowsIdentityBindingRecord>();
            if (bindings.Any(binding =>
                !binding.Disabled
                && string.Equals(
                    binding.ClientId,
                    request.ClientId,
                    StringComparison.Ordinal)
                && string.Equals(
                    binding.UserSid,
                    request.UserSid,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    binding.ExecutablePath,
                    executablePath,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    binding.ExecutableSha256,
                    executableSha256,
                    StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    "An equivalent active Windows identity binding already exists.");
            }

            var binding = new AgentAccessWindowsIdentityBindingRecord(
                $"binding_{Guid.NewGuid():N}",
                request.ClientId,
                request.UserSid.ToUpperInvariant(),
                now,
                executablePath,
                executableSha256,
                ExpiresAtUtc: request.ExpiresAtUtc,
                Description: description);
            return (
                document with
                {
                    WindowsIdentityBindings = bindings
                        .Append(binding)
                        .ToArray()
                },
                binding);
        });
    }

    public AgentAccessWindowsIdentityBindingRecord
        DisableWindowsIdentityBinding(
            string bindingId,
            DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingId);
        return _store.Mutate(document =>
        {
            var bindings = document.WindowsIdentityBindings
                ?? Array.Empty<AgentAccessWindowsIdentityBindingRecord>();
            var existing = bindings.FirstOrDefault(binding =>
                string.Equals(
                    binding.BindingId,
                    bindingId,
                    StringComparison.Ordinal))
                ?? throw new KeyNotFoundException(
                    "Windows identity binding was not found.");
            var replacement = existing with
            {
                Disabled = true,
                DisabledAtUtc = now
            };
            return (
                document with
                {
                    WindowsIdentityBindings = bindings
                        .Select(binding => string.Equals(
                                binding.BindingId,
                                bindingId,
                                StringComparison.Ordinal)
                            ? replacement
                            : binding)
                        .ToArray()
                },
                replacement);
        });
    }

    public bool DeleteWindowsIdentityBinding(string bindingId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bindingId);
        return _store.Mutate(document =>
        {
            var bindings = document.WindowsIdentityBindings
                ?? Array.Empty<AgentAccessWindowsIdentityBindingRecord>();
            var remaining = bindings
                .Where(binding => !string.Equals(
                    binding.BindingId,
                    bindingId,
                    StringComparison.Ordinal))
                .ToArray();
            return (
                document with { WindowsIdentityBindings = remaining },
                remaining.Length != bindings.Count);
        });
    }

    public AgentAccessWindowsIdentityDecision MatchWindowsIdentity(
        AgentAccessPrincipal principal,
        AgentAccessWindowsIdentityEvidence evidence,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(evidence);
        if (!JsonAuthorizationStore.IsValidSid(evidence.UserSid)
            || evidence.ProcessId <= 0)
        {
            return RejectIdentity("EXTERNAL_IDENTITY_UNAVAILABLE");
        }

        var document = Snapshot();
        var client = document.Clients.FirstOrDefault(candidate =>
            string.Equals(
                candidate.ClientId,
                principal.ClientId,
                StringComparison.Ordinal));
        if (client is null
            || client.Disabled
            || client.ExpiresAtUtc is DateTimeOffset clientExpiry
                && clientExpiry <= now)
        {
            return RejectIdentity("EXTERNAL_IDENTITY_BINDING_REQUIRED");
        }

        var evidencePath = NormalizeExecutablePath(
            evidence.ExecutablePath);
        var evidenceHash = NormalizeExecutableSha256(
            evidence.ExecutableSha256);
        var bindings = document.WindowsIdentityBindings
            ?? Array.Empty<AgentAccessWindowsIdentityBindingRecord>();
        var match = bindings.FirstOrDefault(binding =>
            string.Equals(
                binding.ClientId,
                principal.ClientId,
                StringComparison.Ordinal)
            && !binding.Disabled
            && (binding.ExpiresAtUtc is not DateTimeOffset expiry
                || expiry > now)
            && string.Equals(
                binding.UserSid,
                evidence.UserSid,
                StringComparison.OrdinalIgnoreCase)
            && (binding.ExecutablePath is null
                || string.Equals(
                    binding.ExecutablePath,
                    evidencePath,
                    StringComparison.OrdinalIgnoreCase))
            && (binding.ExecutableSha256 is null
                || FixedTimeSha256Equals(
                    binding.ExecutableSha256,
                    evidenceHash)));

        return match is null
            ? RejectIdentity("EXTERNAL_IDENTITY_BINDING_MISMATCH")
            : new AgentAccessWindowsIdentityDecision(
                true,
                "EXTERNAL_IDENTITY_ACCEPTED",
                "The observed Windows identity matched an active client binding.",
                match.BindingId);
    }

    internal static string? NormalizeExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(path.Trim());
        if (fullPath.Length > 1024)
        {
            throw new ArgumentOutOfRangeException(
                nameof(path),
                "Executable path exceeds the bounded contract.");
        }

        return fullPath;
    }

    internal static string? NormalizeExecutableSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!JsonAuthorizationStore.IsSha256(normalized))
        {
            throw new ArgumentException(
                "Executable SHA-256 must be exactly 64 hexadecimal characters.",
                nameof(value));
        }

        return normalized;
    }

    internal static bool FixedTimeSha256Equals(
        string expected,
        string? actual)
    {
        if (!JsonAuthorizationStore.IsSha256(expected)
            || !JsonAuthorizationStore.IsSha256(actual))
        {
            return false;
        }

        var expectedBytes = Convert.FromHexString(expected);
        var actualBytes = Convert.FromHexString(actual!);
        return CryptographicOperations.FixedTimeEquals(
            expectedBytes,
            actualBytes);
    }

    private static AgentAccessWindowsIdentityDecision RejectIdentity(
        string reasonCode) =>
        new(
            false,
            reasonCode,
            "The observed Windows client identity is not authorized.");
}
