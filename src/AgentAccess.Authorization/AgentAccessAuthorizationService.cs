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
    private static readonly (string Salt, string Hash, int Iterations)
        DummyCredential = AgentAccessCredentialHasher.HashSecret(
            new string('x', 40));

    private readonly JsonAuthorizationStore _store;

    public AgentAccessAuthorizationService(JsonAuthorizationStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public AgentAccessStoreDocument Snapshot() => _store.Snapshot();

    public AgentAccessIssuedCredential BootstrapOwner(
        string displayName,
        AgentAccessClientLimits? limits = null)
    {
        return _store.Mutate(document =>
        {
            if (document.Clients.Count != 0)
            {
                throw new InvalidOperationException(
                    "Bootstrap is allowed only when the authorization store has no clients.");
            }

            var (record, issued) = CreateClientRecord(
                displayName,
                limits ?? new AgentAccessClientLimits(600, 16),
                expiresAtUtc: null);
            var grant = new AgentAccessGrantRecord(
                $"grant_{Guid.NewGuid():N}",
                record.ClientId,
                AuthorizationEffect.Allow,
                AgentAccessCapability.All,
                new AgentAccessScope(),
                ApprovalRequirement.Sensitive,
                DateTimeOffset.UtcNow,
                Description: "Bootstrap owner grant.");
            var updated = document with
            {
                Clients = new[] { record },
                Grants = new[] { grant }
            };
            return (updated, issued);
        });
    }

    public AgentAccessIssuedCredential CreateClient(
        CreateAgentAccessClientRequest request)
    {
        ValidateSchema(request.SchemaVersion);
        var limits = ValidateLimits(
            request.Limits ?? new AgentAccessClientLimits());
        if (request.ExpiresAtUtc is DateTimeOffset clientExpiry
            && clientExpiry <= DateTimeOffset.UtcNow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Client expiry must be in the future.");
        }

        return _store.Mutate(document =>
        {
            var (record, issued) = CreateClientRecord(
                request.DisplayName,
                limits,
                request.ExpiresAtUtc);
            var updated = document with
            {
                Clients = document.Clients.Append(record).ToArray()
            };
            return (updated, issued);
        });
    }

    public AgentAccessClientSummary DisableClient(
        string clientId,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        return _store.Mutate(document =>
        {
            var found = document.Clients.FirstOrDefault(client =>
                string.Equals(client.ClientId, clientId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException("Client was not found.");
            var replacement = found with
            {
                Disabled = true,
                DisabledAtUtc = now
            };
            var updated = document with
            {
                Clients = document.Clients
                    .Select(client => string.Equals(
                            client.ClientId,
                            clientId,
                            StringComparison.Ordinal)
                        ? replacement
                        : client)
                    .ToArray()
            };
            return (updated, ToSummary(replacement));
        });
    }

    public bool DeleteClient(string clientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        return _store.Mutate(document =>
        {
            var found = document.Clients.FirstOrDefault(client =>
                string.Equals(client.ClientId, clientId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException("Client was not found.");
            if (!found.Disabled
                || document.Grants.Any(grant => string.Equals(
                    grant.ClientId,
                    clientId,
                    StringComparison.Ordinal))
                || (document.WindowsIdentityBindings
                    ?? Array.Empty<AgentAccessWindowsIdentityBindingRecord>())
                    .Any(binding => string.Equals(
                        binding.ClientId,
                        clientId,
                        StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    "A client must be disabled and unreferenced before deletion.");
            }
            var updated = document with
            {
                Clients = document.Clients
                    .Where(client => !string.Equals(
                        client.ClientId,
                        clientId,
                        StringComparison.Ordinal))
                    .ToArray()
            };
            return (updated, true);
        });
    }

    public AgentAccessIssuedCredential RotateClientSecret(
        string clientId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        return _store.Mutate(document =>
        {
            var found = document.Clients.FirstOrDefault(client =>
                string.Equals(client.ClientId, clientId, StringComparison.Ordinal))
                ?? throw new KeyNotFoundException("Client was not found.");
            if (found.Disabled)
            {
                throw new InvalidOperationException(
                    "A disabled client secret cannot be rotated.");
            }

            var secret = AgentAccessCredentialHasher.GenerateSecret();
            var (salt, hash, iterations) =
                AgentAccessCredentialHasher.HashSecret(secret);
            var now = DateTimeOffset.UtcNow;
            var replacement = found with
            {
                SecretSalt = salt,
                SecretHash = hash,
                SecretIterations = iterations,
                SecretRotatedAtUtc = now
            };
            var updated = document with
            {
                Clients = document.Clients
                    .Select(client => string.Equals(
                            client.ClientId,
                            clientId,
                            StringComparison.Ordinal)
                        ? replacement
                        : client)
                    .ToArray()
            };
            return (
                updated,
                new AgentAccessIssuedCredential(
                    replacement.ClientId,
                    replacement.DisplayName,
                    secret,
                    now));
        });
    }
}
