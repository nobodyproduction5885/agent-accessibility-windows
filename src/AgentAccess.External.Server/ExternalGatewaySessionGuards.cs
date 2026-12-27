using System.Security.Cryptography;

namespace AgentAccess.External.Server;

public static class ExternalGatewaySessionGuards
{
    public static void EnsureAuthorizationRevision(
        long expectedRevision,
        long currentRevision)
    {
        if (expectedRevision < 0
            || currentRevision < 0
            || expectedRevision != currentRevision)
        {
            throw new AgentAccess.External.Protocol.ExternalProtocolException(
                "EXTERNAL_AUTHORIZATION_REVISION_CHANGED",
                "The authorization configuration changed. Start a new external session.");
        }
    }

    public static void EnsureIdentityContinuity(
        ExternalObservedWindowsIdentity expected,
        ExternalObservedWindowsIdentity current)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(current);
        if (!string.Equals(
                expected.UserSid,
                current.UserSid,
                StringComparison.OrdinalIgnoreCase)
            || expected.ProcessId != current.ProcessId
            || expected.ProcessStartTimeUtc != current.ProcessStartTimeUtc
            || !string.Equals(
                expected.ExecutablePath,
                current.ExecutablePath,
                StringComparison.OrdinalIgnoreCase)
            || expected.ExecutableSha256 is not null
                && !FixedTimeSha256Equals(
                    expected.ExecutableSha256,
                    current.ExecutableSha256))
        {
            throw new AgentAccess.External.Protocol.ExternalProtocolException(
                "EXTERNAL_IDENTITY_CHANGED",
                "The connected Windows process identity changed. Start a new external session.");
        }
    }

    private static bool FixedTimeSha256Equals(
        string expected,
        string? current)
    {
        if (expected.Length != 64
            || current is not { Length: 64 }
            || !expected.All(char.IsAsciiHexDigit)
            || !current.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        var expectedBytes = Convert.FromHexString(expected);
        var currentBytes = Convert.FromHexString(current);
        return CryptographicOperations.FixedTimeEquals(
            expectedBytes,
            currentBytes);
    }
}
