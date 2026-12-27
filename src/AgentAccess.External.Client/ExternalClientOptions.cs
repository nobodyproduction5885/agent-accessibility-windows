using AgentAccess.External.Protocol;

namespace AgentAccess.External.Client;

public sealed record ExternalClientOptions(
    string PipeName,
    string ClientId,
    string ClientSecret,
    string ServerExecutablePath,
    string? ServerExecutableSha256,
    string ProductName,
    string ProductVersion,
    TimeSpan ConnectTimeout,
    TimeSpan RequestTimeout,
    int MaximumFrameBytes =
        ExternalProtocolConstants.DefaultMaximumFrameBytes)
{
    public ExternalClientOptions Validate()
    {
        var serverExecutablePath = NormalizeServerPath(
            ServerExecutablePath);
        var serverExecutableSha256 = NormalizeSha256(
            ServerExecutableSha256);
        if (!ExternalProtocolValidator.IsIdentifier(PipeName, 200)
            || !ExternalProtocolValidator.IsIdentifier(
                ClientId,
                ExternalProtocolConstants.MaximumClientIdLength)
            || string.IsNullOrWhiteSpace(ClientSecret)
            || ClientSecret.Length
                > ExternalProtocolConstants.MaximumSecretLength
            || ClientSecret.Any(char.IsControl)
            || !ExternalProtocolValidator.IsBoundedText(
                ProductName,
                ExternalProtocolConstants.MaximumProductNameLength)
            || !ExternalProtocolValidator.IsBoundedText(
                ProductVersion,
                ExternalProtocolConstants.MaximumProductVersionLength)
            || ConnectTimeout < TimeSpan.FromMilliseconds(100)
            || ConnectTimeout > TimeSpan.FromMinutes(2)
            || RequestTimeout < TimeSpan.FromMilliseconds(100)
            || RequestTimeout > TimeSpan.FromMinutes(5)
            || MaximumFrameBytes is < 1024
                or > ExternalProtocolConstants.MaximumFrameBytes)
        {
            throw new ArgumentException(
                "External client options are outside the bounded contract.");
        }

        return this with
        {
            ServerExecutablePath = serverExecutablePath,
            ServerExecutableSha256 = serverExecutableSha256
        };
    }

    private static string NormalizeServerPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(
                "The expected gateway server executable path is required.",
                nameof(value));
        }

        var fullPath = Path.GetFullPath(value.Trim());
        if (fullPath.Length > 1024
            || !string.Equals(
                Path.GetExtension(fullPath),
                ".exe",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The expected gateway server path is invalid.",
                nameof(value));
        }

        return fullPath;
    }

    private static string? NormalizeSha256(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length != 64
            || !normalized.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException(
                "The expected gateway server SHA-256 is invalid.",
                nameof(value));
        }

        return normalized;
    }
}
