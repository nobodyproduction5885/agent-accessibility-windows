using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed partial class AgentAccessAuthorizationService
{
    public IReadOnlyList<AgentAccessClientSummary> ListClients() =>
        _store.Snapshot().Clients
            .Select(ToSummary)
            .OrderBy(client => client.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IReadOnlyList<AgentAccessGrantRecord> ListGrants() =>
        _store.Snapshot().Grants
            .OrderBy(grant => grant.ClientId, StringComparer.Ordinal)
            .ThenBy(grant => grant.GrantId, StringComparer.Ordinal)
            .ToArray();

    private static (AgentAccessClientRecord Record, AgentAccessIssuedCredential Issued)
        CreateClientRecord(
            string displayName,
            AgentAccessClientLimits limits,
            DateTimeOffset? expiresAtUtc)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new ArgumentException("Display name is required.", nameof(displayName));
        }

        var normalizedName = displayName.Trim();
        if (normalizedName.Length > 120)
        {
            throw new ArgumentOutOfRangeException(
                nameof(displayName),
                "Display name is limited to 120 characters.");
        }

        var secret = AgentAccessCredentialHasher.GenerateSecret();
        var (salt, hash, iterations) =
            AgentAccessCredentialHasher.HashSecret(secret);
        var now = DateTimeOffset.UtcNow;
        var record = new AgentAccessClientRecord(
            $"client_{Guid.NewGuid():N}",
            normalizedName,
            salt,
            hash,
            iterations,
            now,
            ValidateLimits(limits),
            ExpiresAtUtc: expiresAtUtc);
        return (
            record,
            new AgentAccessIssuedCredential(
                record.ClientId,
                record.DisplayName,
                secret,
                now));
    }

    private static AgentAccessClientLimits ValidateLimits(
        AgentAccessClientLimits limits)
    {
        if (limits.RequestsPerMinute is < 1 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limits),
                "RequestsPerMinute must be from 1 through 100000.");
        }

        if (limits.MaxConcurrentRequests is < 1 or > 1_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limits),
                "MaxConcurrentRequests must be from 1 through 1000.");
        }

        return limits;
    }

    private static string? NormalizeDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var normalized = description.Trim();
        return normalized.Length <= 240
            ? normalized
            : throw new ArgumentOutOfRangeException(
                nameof(description),
                "Grant descriptions are limited to 240 characters.");
    }

    private static AgentAccessScope NormalizeScope(AgentAccessScope scope)
    {
        var processNames = NormalizeStrings(
            scope.ProcessNames,
            nameof(scope.ProcessNames));
        var windowTitles = NormalizeStrings(
            scope.WindowTitlePatterns,
            nameof(scope.WindowTitlePatterns));
        var roles = NormalizeStrings(
            scope.Roles,
            nameof(scope.Roles));
        var automationIds = NormalizeStrings(
            scope.AutomationIds,
            nameof(scope.AutomationIds));
        var classNames = NormalizeStrings(
            scope.ClassNames,
            nameof(scope.ClassNames));

        IReadOnlyList<long>? handles = null;
        if (scope.NativeWindowHandles is not null)
        {
            if (scope.NativeWindowHandles.Count == 0
                || scope.NativeWindowHandles.Any(handle => handle <= 0)
                || scope.NativeWindowHandles.Distinct().Count()
                    != scope.NativeWindowHandles.Count)
            {
                throw new ArgumentException(
                    "NativeWindowHandles must contain unique positive handles when supplied.",
                    nameof(scope));
            }

            if (scope.NativeWindowHandles.Count > 100)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(scope),
                    "NativeWindowHandles supports at most 100 handles.");
            }

            handles = scope.NativeWindowHandles
                .Distinct()
                .ToArray();
        }

        return scope with
        {
            ProcessNames = processNames,
            WindowTitlePatterns = windowTitles,
            NativeWindowHandles = handles,
            Roles = roles,
            AutomationIds = automationIds,
            ClassNames = classNames
        };
    }

    private static IReadOnlyList<string>? NormalizeStrings(
        IReadOnlyList<string>? values,
        string fieldName)
    {
        if (values is null)
        {
            return null;
        }

        if (values.Count == 0
            || values.Any(value =>
                string.IsNullOrWhiteSpace(value)
                || value.Length > 256)
            || values.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != values.Count)
        {
            throw new ArgumentException(
                $"{fieldName} must contain unique nonblank values of at most 256 characters when supplied.",
                fieldName);
        }

        var normalized = values
            .Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalized.Length != values.Count)
        {
            throw new ArgumentException(
                $"{fieldName} must not contain duplicate normalized values.",
                fieldName);
        }

        if (normalized.Length > 100
            || normalized.Any(value => value.Length > 256))
        {
            throw new ArgumentOutOfRangeException(
                fieldName,
                $"{fieldName} supports at most 100 values of at most 256 characters.");
        }

        foreach (var value in normalized)
        {
            _ = GlobMatches(value, value);
        }

        return normalized;
    }

    private static bool ScopeMatches(
        AgentAccessScope scope,
        AgentAccessTarget target) =>
        MatchStrings(scope.ProcessNames, target.ProcessName, exact: true)
        && MatchStrings(scope.WindowTitlePatterns, target.WindowTitle, exact: false)
        && MatchHandles(scope.NativeWindowHandles, target.NativeWindowHandle)
        && MatchStrings(scope.Roles, target.Role, exact: true)
        && MatchStrings(scope.AutomationIds, target.AutomationId, exact: false)
        && MatchStrings(scope.ClassNames, target.ClassName, exact: false);

    private static bool MatchHandles(
        IReadOnlyList<long>? allowed,
        long? actual) =>
        allowed is null
        || allowed.Count == 0
        || actual is long value && allowed.Contains(value);

    private static bool MatchStrings(
        IReadOnlyList<string>? patterns,
        string? actual,
        bool exact)
    {
        if (patterns is null || patterns.Count == 0)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(actual))
        {
            return false;
        }

        return patterns.Any(pattern => exact
            ? string.Equals(pattern, actual, StringComparison.OrdinalIgnoreCase)
            : GlobMatches(pattern, actual));
    }

    public static bool GlobMatches(string pattern, string value)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(value);

        var patternIndex = 0;
        var valueIndex = 0;
        var starIndex = -1;
        var starValueIndex = -1;
        while (valueIndex < value.Length)
        {
            if (patternIndex < pattern.Length
                && (pattern[patternIndex] == '?'
                    || char.ToUpperInvariant(pattern[patternIndex])
                        == char.ToUpperInvariant(value[valueIndex])))
            {
                patternIndex++;
                valueIndex++;
                continue;
            }

            if (patternIndex < pattern.Length
                && pattern[patternIndex] == '*')
            {
                starIndex = patternIndex++;
                starValueIndex = valueIndex;
                continue;
            }

            if (starIndex >= 0)
            {
                patternIndex = starIndex + 1;
                valueIndex = ++starValueIndex;
                continue;
            }

            return false;
        }

        while (patternIndex < pattern.Length
            && pattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private static int ApprovalRank(ApprovalRequirement requirement) =>
        requirement switch
        {
            ApprovalRequirement.AllActions => 3,
            ApprovalRequirement.Sensitive => 2,
            ApprovalRequirement.Mutating => 1,
            _ => 0
        };

    private static bool RequiresApproval(
        ApprovalRequirement requirement,
        UiActionKind? action,
        UiActionRisk? risk)
    {
        if (action is null)
        {
            return false;
        }

        return requirement switch
        {
            ApprovalRequirement.AllActions => true,
            ApprovalRequirement.Sensitive => risk == UiActionRisk.Sensitive,
            ApprovalRequirement.Mutating =>
                risk is UiActionRisk.Mutating or UiActionRisk.Sensitive,
            _ => false
        };
    }

    private static AgentAccessClientSummary ToSummary(
        AgentAccessClientRecord record) =>
        new(
            record.ClientId,
            record.DisplayName,
            record.CreatedAtUtc,
            record.Limits,
            record.Disabled,
            record.ExpiresAtUtc,
            record.DisabledAtUtc,
            record.SecretRotatedAtUtc);

    private static void ValidateSchema(string schemaVersion)
    {
        if (!string.Equals(
                schemaVersion,
                AgentAccessAuthorizationVersion.Schema,
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Unsupported authorization schema '{schemaVersion}'.");
        }
    }

    private static AgentAccessAuthorizationDecision Deny(
        string reasonCode,
        string reason) =>
        new(
            AuthorizationDecisionKind.Deny,
            reasonCode,
            reason,
            ApprovalRequirement.None,
            Array.Empty<string>());
}
