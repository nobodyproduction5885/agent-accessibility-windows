namespace AgentAccess.Credentials;

public static class AgentAccessCredentialTargetPolicy
{
    public const string WindowsTargetPrefix =
        "Nobodyworld/AgentAccess/client/";

    public static string NormalizeClientId(string value)
    {
        if (!IsClientId(value))
        {
            throw new AgentAccessCredentialException(
                "CREDENTIAL_CLIENT_ID_INVALID",
                "The AgentAccess client ID is invalid.");
        }

        return value;
    }

    public static string TargetForClient(string clientId)
    {
        return NormalizeClientId(clientId);
    }

    public static string ClientIdFromTarget(string target)
    {
        return NormalizeClientId(target);
    }

    public static string WindowsTargetForClient(string clientId) =>
        WindowsTargetPrefix + TargetForClient(clientId);

    public static string WindowsTargetForTarget(string target) =>
        WindowsTargetForClient(ClientIdFromTarget(target));

    public static bool IsClientId(string? value) =>
        value is { Length: >= 1 }
        && value.Length
            <= AgentAccessCredentialConstants.MaximumClientIdLength
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    public static bool IsSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length
                > AgentAccessCredentialConstants.MaximumSecretCharacters
            || value.Any(char.IsControl))
        {
            return false;
        }

        return System.Text.Encoding.UTF8.GetByteCount(value)
            <= AgentAccessCredentialConstants.MaximumSecretBytes;
    }

    public static bool IsErrorCode(string? value) =>
        value is { Length: >= 1 and <= 96 }
        && value.All(character =>
            char.IsAsciiLetterUpper(character)
            || char.IsAsciiDigit(character)
            || character == '_');
}
