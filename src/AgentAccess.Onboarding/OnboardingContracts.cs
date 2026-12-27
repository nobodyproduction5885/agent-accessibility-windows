namespace AgentAccess.Onboarding;

public enum AgentAccessOnboardingProfile
{
    ReadOnlyInspector,
    Observer,
    GuardedOperator,
    ApprovalOperator
}

public sealed record AgentAccessOnboardingRequest(
    string DisplayName,
    AgentAccessOnboardingProfile Profile,
    string ClientExecutablePath,
    string? ClientExecutableSha256,
    string BootstrapCommand,
    string PipeName,
    bool EnableActions = false,
    int RequestTimeoutSeconds = 15,
    DateTimeOffset? ExpiresAtUtc = null);

public sealed record AgentAccessIssuedClient(
    string ClientId,
    string Secret);

public sealed record AgentAccessOnboardingResult(
    string ClientId,
    string BindingId,
    IReadOnlyList<string> GrantIds,
    string CredentialTarget,
    string ConfigurationPath,
    AgentAccessOnboardingProfile Profile,
    bool ActionsEnabled,
    long AuthorityRevision);

public sealed record AgentAccessRotationResult(
    string ClientId,
    string CredentialTarget,
    long AuthorityRevision);

public interface IAgentAccessEnrollmentAuthority
{
    AgentAccessIssuedClient CreateClient(
        string displayName,
        DateTimeOffset? expiresAtUtc);

    string CreateWindowsIdentityBinding(
        string clientId,
        string executablePath,
        string? executableSha256,
        string description,
        DateTimeOffset? expiresAtUtc);

    IReadOnlyList<string> CreateProfileGrants(
        string clientId,
        AgentAccessOnboardingProfile profile);

    bool Authenticate(string clientId, string secret);

    string RotateClientSecret(string clientId);

    void DisableClient(string clientId);

    void DeleteClient(string clientId);

    void DeleteWindowsIdentityBinding(string bindingId);

    void DeleteGrant(string grantId);

    long CurrentRevision { get; }
}

public sealed class AgentAccessOnboardingException : Exception
{
    public AgentAccessOnboardingException(
        string errorCode,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (!AgentAccessOnboardingValidation.IsErrorCode(errorCode))
        {
            throw new ArgumentException(
                "Onboarding error code is invalid.",
                nameof(errorCode));
        }

        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
