using AgentAccess.External.Protocol;

namespace AgentAccess.External.Server;

public sealed record ExternalGatewayOptions(
    bool Enabled,
    string PipeName,
    Uri SecureApiBaseAddress,
    bool ActionsEnabled,
    int MaximumConnections = 8,
    int MaximumConnectionsPerClient = 2,
    int MaximumRequestsPerConnection = 10_000,
    int MaximumFrameBytes =
        ExternalProtocolConstants.DefaultMaximumFrameBytes,
    int MaximumResponseBytes =
        ExternalProtocolConstants.DefaultMaximumResponseBytes,
    TimeSpan RequestTimeout = default,
    TimeSpan IdleTimeout = default,
    TimeSpan ConnectionLifetime = default)
{
    public static ExternalGatewayOptions FromEnvironment(
        Uri secureApiBaseAddress,
        bool actionsEnabled)
    {
        ArgumentNullException.ThrowIfNull(secureApiBaseAddress);
        var maximumFrameBytes = ReadInt(
            "AGENTACCESS_EXTERNAL_MAX_FRAME_BYTES",
            ExternalProtocolConstants.DefaultMaximumFrameBytes,
            4096,
            ExternalProtocolConstants.MaximumFrameBytes);
        var maximumResponseCeiling = Math.Min(
            ExternalProtocolConstants.MaximumResponseBytes,
            maximumFrameBytes / 2);
        var maximumResponseBytes = ReadInt(
            "AGENTACCESS_EXTERNAL_MAX_RESPONSE_BYTES",
            Math.Min(
                ExternalProtocolConstants.DefaultMaximumResponseBytes,
                maximumResponseCeiling),
            1024,
            maximumResponseCeiling);
        return new ExternalGatewayOptions(
            Enabled: ReadBoolean(
                "AGENTACCESS_EXTERNAL_PIPE_ENABLED",
                fallback: false),
            PipeName: Environment.GetEnvironmentVariable(
                "AGENTACCESS_EXTERNAL_PIPE_NAME")
                ?? "agentaccess-external-v1",
            SecureApiBaseAddress: NormalizeBaseAddress(
                secureApiBaseAddress),
            ActionsEnabled: actionsEnabled && ReadBoolean(
                "AGENTACCESS_EXTERNAL_ENABLE_ACTIONS",
                fallback: false),
            MaximumConnections: ReadInt(
                "AGENTACCESS_EXTERNAL_MAX_CONNECTIONS",
                8,
                1,
                64),
            MaximumConnectionsPerClient: ReadInt(
                "AGENTACCESS_EXTERNAL_MAX_CONNECTIONS_PER_CLIENT",
                2,
                1,
                16),
            MaximumRequestsPerConnection: ReadInt(
                "AGENTACCESS_EXTERNAL_MAX_REQUESTS_PER_CONNECTION",
                10_000,
                1,
                100_000),
            MaximumFrameBytes: maximumFrameBytes,
            MaximumResponseBytes: maximumResponseBytes,
            RequestTimeout: TimeSpan.FromSeconds(ReadInt(
                "AGENTACCESS_EXTERNAL_REQUEST_TIMEOUT_SECONDS",
                15,
                1,
                300)),
            IdleTimeout: TimeSpan.FromSeconds(ReadInt(
                "AGENTACCESS_EXTERNAL_IDLE_TIMEOUT_SECONDS",
                120,
                5,
                3600)),
            ConnectionLifetime: TimeSpan.FromSeconds(ReadInt(
                "AGENTACCESS_EXTERNAL_CONNECTION_LIFETIME_SECONDS",
                900,
                30,
                86_400))).Validate();
    }

    public ExternalGatewayOptions Validate()
    {
        if (!IsPipeName(PipeName)
            || !SecureApiBaseAddress.IsAbsoluteUri
            || !SecureApiBaseAddress.IsLoopback
            || !string.Equals(
                SecureApiBaseAddress.Scheme,
                Uri.UriSchemeHttp,
                StringComparison.Ordinal)
                && !string.Equals(
                    SecureApiBaseAddress.Scheme,
                    Uri.UriSchemeHttps,
                    StringComparison.Ordinal)
            || MaximumConnections is < 1 or > 64
            || MaximumConnectionsPerClient is < 1 or > 16
            || MaximumConnectionsPerClient > MaximumConnections
            || MaximumRequestsPerConnection is < 1 or > 100_000
            || MaximumFrameBytes is < 4096
                or > ExternalProtocolConstants.MaximumFrameBytes
            || MaximumResponseBytes is < 1024
                or > ExternalProtocolConstants.MaximumResponseBytes
            || MaximumResponseBytes > MaximumFrameBytes / 2
            || RequestTimeout < TimeSpan.FromSeconds(1)
            || RequestTimeout > TimeSpan.FromMinutes(5)
            || IdleTimeout < TimeSpan.FromSeconds(5)
            || IdleTimeout > TimeSpan.FromHours(1)
            || ConnectionLifetime < TimeSpan.FromSeconds(30)
            || ConnectionLifetime > TimeSpan.FromDays(1))
        {
            throw new ArgumentException(
                "External gateway options are outside the bounded local contract.");
        }

        return this with
        {
            SecureApiBaseAddress = NormalizeBaseAddress(
                SecureApiBaseAddress)
        };
    }

    private static Uri NormalizeBaseAddress(Uri value) =>
        new(value.GetLeftPart(UriPartial.Authority) + "/");

    private static bool IsPipeName(string? value) =>
        value is { Length: >= 1 and <= 200 }
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool ReadBoolean(string name, bool fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return value switch
        {
            "1" => true,
            "0" => false,
            _ when bool.TryParse(value, out var parsed) => parsed,
            _ => throw new InvalidOperationException(
                $"{name} must be 0, 1, true, or false.")
        };
    }

    private static int ReadInt(
        string name,
        int fallback,
        int minimum,
        int maximum)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return int.TryParse(value, out var parsed)
            && parsed >= minimum
            && parsed <= maximum
                ? parsed
                : throw new InvalidOperationException(
                    $"{name} must be from {minimum} through {maximum}.");
    }
}
