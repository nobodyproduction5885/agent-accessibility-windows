using AgentAccess.Credentials;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Onboarding;

public static class AgentAccessOnboardingValidation
{
    public static AgentAccessOnboardingRequest ValidateRequest(
        AgentAccessOnboardingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var displayName = NormalizeText(
            request.DisplayName,
            120,
            "ONBOARDING_DISPLAY_NAME_INVALID");
        if (!Enum.IsDefined(request.Profile)
            || request.EnableActions
                && request.Profile
                    != AgentAccessOnboardingProfile.GuardedOperator
            || request.RequestTimeoutSeconds is < 1 or > 300
            || request.ExpiresAtUtc is { } expiry
                && expiry <= DateTimeOffset.UtcNow)
        {
            throw Failure(
                "ONBOARDING_REQUEST_INVALID",
                "The onboarding request is outside the bounded contract.");
        }

        var clientPath = NormalizeExecutablePath(
            request.ClientExecutablePath,
            "ONBOARDING_CLIENT_EXECUTABLE_INVALID");
        var bootstrapCommand = NormalizeExecutablePath(
            request.BootstrapCommand,
            "ONBOARDING_BOOTSTRAP_INVALID");
        var clientHash = NormalizeOptionalSha256(
            request.ClientExecutableSha256);
        if (!IsPipeName(request.PipeName))
        {
            throw Failure(
                "ONBOARDING_PIPE_NAME_INVALID",
                "The onboarding pipe name is invalid.");
        }

        return request with
        {
            DisplayName = displayName,
            ClientExecutablePath = clientPath,
            ClientExecutableSha256 = clientHash,
            BootstrapCommand = bootstrapCommand
        };
    }

    public static InstalledMcpConfiguration ValidateConfiguration(
        InstalledMcpConfiguration configuration)
    {
        InstallationValidators.ValidateInstalledMcpConfiguration(configuration);
        var expectedTarget = AgentAccessCredentialTargetPolicy.TargetForClient(
            configuration.ClientId);
        if (!string.Equals(
                expectedTarget,
                configuration.CredentialTarget,
                StringComparison.Ordinal))
        {
            throw Failure(
                "ONBOARDING_CONFIGURATION_INVALID",
                "The installed MCP credential target does not match its client.");
        }
        return configuration;
    }

    public static string NormalizeExecutablePath(
        string value,
        string errorCode)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw Failure(errorCode, "An executable path is required.");
        }

        var full = Path.GetFullPath(value.Trim());
        if (full.Length > 1024
            || !Path.IsPathFullyQualified(full)
            || !string.Equals(
                Path.GetExtension(full),
                ".exe",
                StringComparison.OrdinalIgnoreCase))
        {
            throw Failure(errorCode, "An executable path is invalid.");
        }

        var info = new FileInfo(full);
        if (info.Exists
            && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw Failure(
                errorCode,
                "An executable path resolves through a reparse point.");
        }

        return full;
    }

    public static string? NormalizeOptionalSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var normalized = value.Trim().ToLowerInvariant();
        if (!InstallationValidators.IsSha256(normalized))
        {
            throw Failure(
                "ONBOARDING_SHA256_INVALID",
                "An executable hash is invalid.");
        }
        return normalized;
    }

    public static bool IsPipeName(string? value) =>
        value is { Length: >= 1 and <= 200 }
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    public static bool IsErrorCode(string? value) =>
        value is { Length: >= 1 and <= 96 }
        && value.All(character =>
            char.IsAsciiLetterUpper(character)
            || char.IsAsciiDigit(character)
            || character == '_');

    private static string NormalizeText(
        string value,
        int maximum,
        string errorCode)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maximum
            || value.Any(char.IsControl))
        {
            throw Failure(errorCode, "A bounded text value is invalid.");
        }
        return value.Trim();
    }

    private static AgentAccessOnboardingException Failure(
        string errorCode,
        string message) => new(errorCode, message);
}
