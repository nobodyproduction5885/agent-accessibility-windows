using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class ClientRequestLease : IDisposable
{
    private readonly Action? _release;
    private int _disposed;

    private ClientRequestLease(
        bool accepted,
        string? reasonCode,
        TimeSpan retryAfter,
        Action? release)
    {
        IsAccepted = accepted;
        ReasonCode = reasonCode;
        RetryAfter = retryAfter;
        _release = release;
    }

    public bool IsAccepted { get; }
    public string? ReasonCode { get; }
    public TimeSpan RetryAfter { get; }

    internal static ClientRequestLease Accepted(Action release) =>
        new(true, null, TimeSpan.Zero, release);

    internal static ClientRequestLease Rejected(
        string reasonCode,
        TimeSpan retryAfter) =>
        new(false, reasonCode, retryAfter, null);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _release?.Invoke();
        }
    }
}
