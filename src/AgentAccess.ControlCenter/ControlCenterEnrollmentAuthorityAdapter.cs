using System.Security.Principal;
using AgentAccess.Authorization;
using AgentAccess.Onboarding;

namespace AgentAccess.ControlCenter;

internal sealed class ControlCenterEnrollmentAuthorityAdapter
    : IAgentAccessEnrollmentAuthority
{
    private static readonly AgentAccessScope SampleTargetScope = new(
        ProcessNames: ["AgentAccess.SampleTarget"]);
    private readonly AgentAccessAuthorizationService _authorization;

    public ControlCenterEnrollmentAuthorityAdapter(string authorizationStorePath)
    {
        _authorization = new AgentAccessAuthorizationService(
            new JsonAuthorizationStore(authorizationStorePath));
    }

    public long CurrentRevision => _authorization.Snapshot().Revision;

    public AgentAccessIssuedClient CreateClient(
        string displayName,
        DateTimeOffset? expiresAtUtc)
    {
        var issued = _authorization.CreateClient(
            new CreateAgentAccessClientRequest(
                displayName,
                new AgentAccessClientLimits(120, 4),
                expiresAtUtc));
        return new AgentAccessIssuedClient(issued.ClientId, issued.Secret);
    }

    public string CreateWindowsIdentityBinding(
        string clientId,
        string executablePath,
        string? executableSha256,
        string description,
        DateTimeOffset? expiresAtUtc)
    {
        if (executableSha256 is null)
        {
            throw new InvalidOperationException(
                "Installed MCP identity requires an exact executable hash.");
        }
        using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        var sid = identity.User?.Value
            ?? throw new InvalidOperationException(
                "The current Windows identity is unavailable.");
        return _authorization.CreateWindowsIdentityBinding(
            new CreateAgentAccessWindowsIdentityBindingRequest(
                clientId,
                sid,
                executablePath,
                executableSha256,
                expiresAtUtc,
                description)).BindingId;
    }

    public IReadOnlyList<string> CreateProfileGrants(
        string clientId,
        AgentAccessOnboardingProfile profile)
    {
        var (capabilities, approval) = profile switch
        {
            AgentAccessOnboardingProfile.ReadOnlyInspector => (
                AgentAccessCapability.WindowsRead
                | AgentAccessCapability.SnapshotCapture
                | AgentAccessCapability.SnapshotRead
                | AgentAccessCapability.ElementSearch,
                ApprovalRequirement.None),
            AgentAccessOnboardingProfile.Observer => (
                AgentAccessCapability.WindowsRead
                | AgentAccessCapability.SnapshotCapture
                | AgentAccessCapability.SnapshotRead
                | AgentAccessCapability.ElementSearch
                | AgentAccessCapability.ObservationManage
                | AgentAccessCapability.ActionPreview,
                ApprovalRequirement.None),
            AgentAccessOnboardingProfile.GuardedOperator => (
                AgentAccessCapability.WindowsRead
                | AgentAccessCapability.SnapshotCapture
                | AgentAccessCapability.SnapshotRead
                | AgentAccessCapability.ElementSearch
                | AgentAccessCapability.ObservationManage
                | AgentAccessCapability.ActionPreview
                | AgentAccessCapability.ActionExecute
                | AgentAccessCapability.ApprovalRead,
                ApprovalRequirement.Mutating),
            AgentAccessOnboardingProfile.ApprovalOperator => (
                AgentAccessCapability.ApprovalRead
                | AgentAccessCapability.ApprovalDecide,
                ApprovalRequirement.AllActions),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };
        var grant = _authorization.CreateGrant(
            new CreateAgentAccessGrantRequest(
                clientId,
                AuthorizationEffect.Allow,
                capabilities,
                SampleTargetScope,
                approval,
                ExpiresAtUtc: null,
                Description: "Installed AgentAccess SampleTarget-only profile"));
        return [grant.GrantId];
    }

    public bool Authenticate(string clientId, string secret) =>
        _authorization.Authenticate(
            clientId,
            secret,
            DateTimeOffset.UtcNow) is not null;

    public string RotateClientSecret(string clientId) =>
        _authorization.RotateClientSecret(clientId).Secret;

    public void DisableClient(string clientId) =>
        _ = _authorization.DisableClient(clientId, DateTimeOffset.UtcNow);

    public void DeleteClient(string clientId)
    {
        foreach (var grant in _authorization.ListGrants()
            .Where(value => string.Equals(
                value.ClientId,
                clientId,
                StringComparison.Ordinal)))
        {
            _ = _authorization.DeleteGrant(grant.GrantId);
        }
        foreach (var binding in _authorization
            .ListWindowsIdentityBindings(clientId))
        {
            _ = _authorization.DeleteWindowsIdentityBinding(binding.BindingId);
        }
        _ = _authorization.DeleteClient(clientId);
    }

    public void DeleteWindowsIdentityBinding(string bindingId) =>
        _ = _authorization.DeleteWindowsIdentityBinding(bindingId);

    public void DeleteGrant(string grantId) =>
        _ = _authorization.DeleteGrant(grantId);
}
