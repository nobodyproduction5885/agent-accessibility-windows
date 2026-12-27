using System.Security.Cryptography;
using System.Text;

namespace AgentAccess.State;

public static class FingerprintIdFactory
{
    private const int IdentifierBytes = 12;

    public static string CreateElementId(string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        return CreateId("ui_", fingerprint);
    }

    public static string CreateSnapshotId(DateTimeOffset timestamp, int processId, long nativeWindowHandle)
    {
        var input = $"{timestamp.UtcDateTime.Ticks}|{processId}|{nativeWindowHandle}";
        return CreateId("snap_", input);
    }

    private static string CreateId(string prefix, string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return prefix + Convert.ToHexString(bytes.AsSpan(0, IdentifierBytes)).ToLowerInvariant();
    }
}
