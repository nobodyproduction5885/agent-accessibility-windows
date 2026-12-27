using System.Text.Json;

namespace AgentAccess.Authorization;

public sealed partial class JsonAuthorizationStore
{
    private static void ValidateRequiredJson(string json)
    {
        using var parsed = JsonDocument.Parse(
            json,
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (parsed.RootElement.ValueKind != JsonValueKind.Object
            || !parsed.RootElement.TryGetProperty("clients", out var clients)
            || clients.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var client in clients.EnumerateArray())
        {
            if (client.ValueKind != JsonValueKind.Object
                || !client.TryGetProperty("limits", out var limits)
                || limits.ValueKind != JsonValueKind.Object
                || !limits.TryGetProperty("requestsPerMinute", out _)
                || !limits.TryGetProperty("maxConcurrentRequests", out _))
            {
                throw new AuthorizationStoreException(
                    "Authorization store client limits are incomplete.");
            }
        }
    }

    private static AgentAccessStoreDocument Empty() =>
        new(
            Array.Empty<AgentAccessClientRecord>(),
            Array.Empty<AgentAccessGrantRecord>(),
            Revision: 0,
            WindowsIdentityBindings: Array.Empty<
                AgentAccessWindowsIdentityBindingRecord>());

    private static AgentAccessStoreDocument Clone(
        AgentAccessStoreDocument source) =>
        source with
        {
            Clients = source.Clients.ToArray(),
            Grants = source.Grants.ToArray(),
            WindowsIdentityBindings =
                source.WindowsIdentityBindings?.ToArray()
                ?? Array.Empty<AgentAccessWindowsIdentityBindingRecord>()
        };

    private static void Validate(AgentAccessStoreDocument document)
    {
        if (!string.Equals(
                document.SchemaVersion,
                AgentAccessAuthorizationVersion.StoreSchema,
                StringComparison.Ordinal))
        {
            throw new AuthorizationStoreException(
                $"Unsupported authorization store schema '{document.SchemaVersion}'.");
        }

        if (document.Revision < 0)
        {
            throw new AuthorizationStoreException(
                "Authorization store revision cannot be negative.");
        }

        if (document.Clients is null
            || document.Grants is null
            || document.WindowsIdentityBindings is null)
        {
            throw new AuthorizationStoreException(
                "Authorization store client, grant, and Windows identity binding collections are required.");
        }

        if (document.Clients.Count > 1_000)
        {
            throw new AuthorizationStoreException(
                "Authorization store exceeds the maximum of 1000 clients.");
        }

        if (document.Grants.Count > 10_000)
        {
            throw new AuthorizationStoreException(
                "Authorization store exceeds the maximum of 10000 grants.");
        }

        if (document.WindowsIdentityBindings.Count > 10_000)
        {
            throw new AuthorizationStoreException(
                "Authorization store exceeds the maximum of 10000 Windows identity bindings.");
        }

        if (document.Clients
            .GroupBy(client => client.ClientId, StringComparer.Ordinal)
            .Any(group => group.Count() != 1))
        {
            throw new AuthorizationStoreException(
                "Authorization store contains duplicate client IDs.");
        }

        if (document.Grants
            .GroupBy(grant => grant.GrantId, StringComparer.Ordinal)
            .Any(group => group.Count() != 1))
        {
            throw new AuthorizationStoreException(
                "Authorization store contains duplicate grant IDs.");
        }

        if (document.WindowsIdentityBindings
            .GroupBy(binding => binding.BindingId, StringComparer.Ordinal)
            .Any(group => group.Count() != 1))
        {
            throw new AuthorizationStoreException(
                "Authorization store contains duplicate Windows identity binding IDs.");
        }

        var clientIds = document.Clients
            .Select(client => client.ClientId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var client in document.Clients)
        {
            if (!IsPrefixedGuid(client.ClientId, "client_")
                || string.IsNullOrWhiteSpace(client.DisplayName)
                || client.DisplayName.Length > 120
                || string.IsNullOrWhiteSpace(client.SecretSalt)
                || string.IsNullOrWhiteSpace(client.SecretHash)
                || !IsBase64Length(client.SecretSalt, 16)
                || !IsBase64Length(client.SecretHash, 32)
                || client.SecretIterations is < 100_000
                    or > AgentAccessCredentialHasher.MaximumIterations
                || client.Limits is null
                || client.Limits.RequestsPerMinute is < 1 or > 100_000
                || client.Limits.MaxConcurrentRequests is < 1 or > 1_000)
            {
                throw new AuthorizationStoreException(
                    $"Authorization store client '{client.ClientId}' is invalid.");
            }
        }

        foreach (var grant in document.Grants)
        {
            if (!IsPrefixedGuid(grant.GrantId, "grant_")
                || !clientIds.Contains(grant.ClientId)
                || !Enum.IsDefined(grant.Effect)
                || !Enum.IsDefined(grant.ApprovalRequirement)
                || grant.Scope is null
                || !IsValidScope(grant.Scope)
                || grant.Description?.Length > 240
                || grant.Capabilities == AgentAccessCapability.None
                || (grant.Capabilities & ~AgentAccessCapability.All) != 0)
            {
                throw new AuthorizationStoreException(
                    $"Authorization store grant '{grant.GrantId}' is invalid.");
            }
        }

        foreach (var binding in document.WindowsIdentityBindings)
        {
            if (!IsPrefixedGuid(binding.BindingId, "binding_")
                || !clientIds.Contains(binding.ClientId)
                || !IsValidSid(binding.UserSid)
                || binding.Description?.Length > 240
                || binding.ExecutablePath?.Length > 1024
                || binding.ExecutablePath is { } executablePath
                    && !System.IO.Path.IsPathFullyQualified(executablePath)
                || binding.ExecutableSha256 is { } executableSha256
                    && !IsSha256(executableSha256)
                || binding.Disabled && binding.DisabledAtUtc is null
                || !binding.Disabled && binding.DisabledAtUtc is not null)
            {
                throw new AuthorizationStoreException(
                    $"Authorization store Windows identity binding '{binding.BindingId}' is invalid.");
            }
        }

        var semanticDuplicates = document.WindowsIdentityBindings
            .Where(binding => !binding.Disabled)
            .GroupBy(
                binding => string.Join(
                    "|",
                    binding.ClientId,
                    binding.UserSid.ToUpperInvariant(),
                    binding.ExecutablePath?.ToUpperInvariant() ?? string.Empty,
                    binding.ExecutableSha256?.ToUpperInvariant()
                        ?? string.Empty),
                StringComparer.Ordinal)
            .Any(group => group.Count() != 1);
        if (semanticDuplicates)
        {
            throw new AuthorizationStoreException(
                "Authorization store contains duplicate active Windows identity bindings.");
        }
    }

    internal static bool IsValidSid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 184
            || !value.StartsWith("S-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = value.Split('-');
        return parts.Length >= 4
            && string.Equals(parts[0], "S", StringComparison.OrdinalIgnoreCase)
            && parts.Skip(1).All(part =>
                part.Length is >= 1 and <= 20
                && part.All(char.IsAsciiDigit));
    }

    internal static bool IsSha256(string? value) =>
        value is { Length: 64 }
        && value.All(character =>
            char.IsAsciiHexDigit(character));

    private static bool IsValidScope(AgentAccessScope scope) =>
        IsValidStringList(scope.ProcessNames)
        && IsValidStringList(scope.WindowTitlePatterns)
        && IsValidHandleList(scope.NativeWindowHandles)
        && IsValidStringList(scope.Roles)
        && IsValidStringList(scope.AutomationIds)
        && IsValidStringList(scope.ClassNames);

    private static bool IsValidStringList(IReadOnlyList<string>? values) =>
        values is null
        || (values.Count is >= 1 and <= 100
            && values.All(value =>
                !string.IsNullOrWhiteSpace(value)
                && value.Length <= 256)
            && values.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                == values.Count);

    private static bool IsValidHandleList(IReadOnlyList<long>? values) =>
        values is null
        || (values.Count is >= 1 and <= 100
            && values.All(value => value > 0)
            && values.Distinct().Count() == values.Count);

    private static bool IsPrefixedGuid(string? value, string prefix) =>
        value is not null
        && value.StartsWith(prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(value[prefix.Length..], "N", out _);

    private static bool IsBase64Length(string value, int expectedLength)
    {
        try
        {
            return Convert.FromBase64String(value).Length == expectedLength;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
