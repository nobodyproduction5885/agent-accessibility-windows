using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace AgentAccess.External.Client;

public sealed record ExternalObservedServerIdentity(
    int ProcessId,
    DateTimeOffset ProcessStartTimeUtc,
    string ExecutablePath,
    string? ExecutableSha256);

public static class ExternalServerIdentityVerifier
{
    public static async Task<ExternalObservedServerIdentity> ObserveAndVerifyAsync(
        NamedPipeClientStream pipe,
        ExternalClientOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        ArgumentNullException.ThrowIfNull(options);
        if (!pipe.IsConnected)
        {
            throw new AgentAccess.External.Protocol.ExternalProtocolException(
                "EXTERNAL_SERVER_IDENTITY_UNAVAILABLE",
                "The external gateway server identity is unavailable.");
        }

        var normalized = options.Validate();
        if (!NativeMethods.GetNamedPipeServerProcessId(
                pipe.SafePipeHandle,
                out var rawProcessId)
            || rawProcessId is 0 or > int.MaxValue)
        {
            throw new AgentAccess.External.Protocol.ExternalProtocolException(
                "EXTERNAL_SERVER_IDENTITY_UNAVAILABLE",
                "The external gateway server identity is unavailable.");
        }

        try
        {
            using var process = Process.GetProcessById((int)rawProcessId);
            var startTime = process.StartTime.ToUniversalTime();
            var executablePath = Path.GetFullPath(
                process.MainModule?.FileName
                ?? throw new InvalidOperationException(
                    "The external gateway server executable path is unavailable."));
            if (!string.Equals(
                    executablePath,
                    normalized.ServerExecutablePath,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new AgentAccess.External.Protocol.ExternalProtocolException(
                    "EXTERNAL_SERVER_IDENTITY_MISMATCH",
                    "The connected named-pipe server is not the expected AgentAccess host.");
            }

            var attributes = File.GetAttributes(executablePath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new AgentAccess.External.Protocol.ExternalProtocolException(
                    "EXTERNAL_SERVER_IDENTITY_MISMATCH",
                    "The expected AgentAccess host executable resolves through a reparse point.");
            }

            string? executableSha256 = null;
            if (normalized.ServerExecutableSha256 is not null)
            {
                await using var stream = new FileStream(
                    executablePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete,
                    bufferSize: 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                var hash = await SHA256.HashDataAsync(
                    stream,
                    cancellationToken).ConfigureAwait(false);
                executableSha256 = Convert.ToHexString(hash)
                    .ToLowerInvariant();
                if (!FixedTimeSha256Equals(
                        normalized.ServerExecutableSha256,
                        executableSha256))
                {
                    throw new AgentAccess.External.Protocol.ExternalProtocolException(
                        "EXTERNAL_SERVER_IDENTITY_MISMATCH",
                        "The connected named-pipe server is not the expected AgentAccess host.");
                }
            }

            if (process.HasExited)
            {
                throw new AgentAccess.External.Protocol.ExternalProtocolException(
                    "EXTERNAL_SERVER_IDENTITY_CHANGED",
                    "The external gateway server exited during identity verification.");
            }

            return new ExternalObservedServerIdentity(
                (int)rawProcessId,
                new DateTimeOffset(startTime, TimeSpan.Zero),
                executablePath,
                executableSha256);
        }
        catch (AgentAccess.External.Protocol.ExternalProtocolException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException
            or InvalidOperationException
            or Win32Exception
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new AgentAccess.External.Protocol.ExternalProtocolException(
                "EXTERNAL_SERVER_IDENTITY_UNAVAILABLE",
                "The external gateway server identity is unavailable.",
                ex);
        }
    }

    public static void EnsureContinuity(
        ExternalObservedServerIdentity expected,
        ExternalObservedServerIdentity current)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(current);
        if (expected.ProcessId != current.ProcessId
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
                "EXTERNAL_SERVER_IDENTITY_CHANGED",
                "The external gateway server identity changed during handshake.");
        }
    }

    private static bool FixedTimeSha256Equals(
        string expected,
        string? actual)
    {
        if (expected.Length != 64
            || actual is not { Length: 64 }
            || !expected.All(char.IsAsciiHexDigit)
            || !actual.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(expected),
            Convert.FromHexString(actual));
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetNamedPipeServerProcessId(
            SafePipeHandle pipe,
            out uint serverProcessId);
    }
}
