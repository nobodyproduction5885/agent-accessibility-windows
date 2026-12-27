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
    public AgentAccessGrantRecord CreateGrant(
        CreateAgentAccessGrantRequest request)
    {
        ValidateSchema(request.SchemaVersion);
        if (!Enum.IsDefined(request.Effect)
            || !Enum.IsDefined(request.ApprovalRequirement))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Grant effect and approval requirement must be defined values.");
        }

        if (request.Capabilities == AgentAccessCapability.None
            || (request.Capabilities & ~AgentAccessCapability.All) != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "At least one known capability is required.");
        }

        if (request.ExpiresAtUtc is DateTimeOffset grantExpiry
            && grantExpiry <= DateTimeOffset.UtcNow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Grant expiry must be in the future.");
        }

        return _store.Mutate(document =>
        {
            if (!document.Clients.Any(client => string.Equals(
                    client.ClientId,
                    request.ClientId,
                    StringComparison.Ordinal)))
            {
                throw new KeyNotFoundException("Client was not found.");
            }

            var grant = new AgentAccessGrantRecord(
                $"grant_{Guid.NewGuid():N}",
                request.ClientId,
                request.Effect,
                request.Capabilities,
                NormalizeScope(request.Scope ?? new AgentAccessScope()),
                request.ApprovalRequirement,
                DateTimeOffset.UtcNow,
                request.ExpiresAtUtc,
                NormalizeDescription(request.Description));
            var updated = document with
            {
                Grants = document.Grants.Append(grant).ToArray()
            };
            return (updated, grant);
        });
    }

    public bool DeleteGrant(string grantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(grantId);
        return _store.Mutate(document =>
        {
            var remaining = document.Grants
                .Where(grant => !string.Equals(
                    grant.GrantId,
                    grantId,
                    StringComparison.Ordinal))
                .ToArray();
            var deleted = remaining.Length != document.Grants.Count;
            return (document with { Grants = remaining }, deleted);
        });
    }

    public AgentAccessPrincipal? Authenticate(
        string? clientId,
        string? secret,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(clientId)
            || string.IsNullOrWhiteSpace(secret))
        {
            return null;
        }

        var client = _store.Snapshot().Clients.FirstOrDefault(candidate =>
            string.Equals(candidate.ClientId, clientId, StringComparison.Ordinal));
        var salt = client?.SecretSalt ?? DummyCredential.Salt;
        var hash = client?.SecretHash ?? DummyCredential.Hash;
        var iterations = client?.SecretIterations ?? DummyCredential.Iterations;
        var verified = AgentAccessCredentialHasher.VerifySecret(
            secret,
            salt,
            hash,
            iterations);
        if (client is null
            || client.Disabled
            || client.ExpiresAtUtc is DateTimeOffset expires && expires <= now
            || !verified)
        {
            return null;
        }

        return new AgentAccessPrincipal(
            client.ClientId,
            client.DisplayName,
            client.Limits,
            now);
    }

    public AgentAccessAuthorizationDecision Evaluate(
        AgentAccessAuthorizationContext context,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(context);
        var document = _store.Snapshot();
        var client = document.Clients.FirstOrDefault(candidate =>
            string.Equals(
                candidate.ClientId,
                context.Principal.ClientId,
                StringComparison.Ordinal));
        if (client is null
            || client.Disabled
            || client.ExpiresAtUtc is DateTimeOffset clientExpiry
                && clientExpiry <= now)
        {
            return Deny("CLIENT_UNAVAILABLE", "The authenticated client is unavailable.");
        }

        var matches = document.Grants
            .Where(grant =>
                string.Equals(
                    grant.ClientId,
                    context.Principal.ClientId,
                    StringComparison.Ordinal)
                && (grant.ExpiresAtUtc is not DateTimeOffset grantExpiry
                    || grantExpiry > now))
            .Where(grant =>
                (grant.Capabilities & context.Capability) == context.Capability
                && ScopeMatches(grant.Scope, context.Target))
            .ToArray();

        var denied = matches
            .Where(grant => grant.Effect == AuthorizationEffect.Deny)
            .ToArray();
        if (denied.Length > 0)
        {
            return new AgentAccessAuthorizationDecision(
                AuthorizationDecisionKind.Deny,
                "DENY_GRANT_MATCHED",
                "A matching deny grant takes precedence.",
                ApprovalRequirement.None,
                denied.Select(grant => grant.GrantId).ToArray());
        }

        var allowed = matches
            .Where(grant => grant.Effect == AuthorizationEffect.Allow)
            .ToArray();
        if (allowed.Length == 0)
        {
            return Deny(
                "NO_ALLOW_GRANT",
                "No active allow grant matches the requested capability and target.");
        }

        var requirement = allowed
            .Select(grant => grant.ApprovalRequirement)
            .OrderByDescending(ApprovalRank)
            .First();
        var requiresApproval = RequiresApproval(
            requirement,
            context.Target.Action,
            context.Target.Risk);
        return new AgentAccessAuthorizationDecision(
            requiresApproval
                ? AuthorizationDecisionKind.RequireApproval
                : AuthorizationDecisionKind.Allow,
            requiresApproval ? "OPERATOR_APPROVAL_REQUIRED" : "ALLOW_GRANT_MATCHED",
            requiresApproval
                ? "A matching grant requires separate operator approval."
                : "A matching allow grant authorizes the request.",
            requirement,
            allowed.Select(grant => grant.GrantId).ToArray());
    }
}
