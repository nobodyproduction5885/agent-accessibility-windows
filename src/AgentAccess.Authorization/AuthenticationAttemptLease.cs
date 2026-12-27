using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class AuthenticationAttemptLease : IDisposable
{
    private readonly Action? _release;
    private readonly Action? _authenticated;
    private int _authenticationRecorded;
    private int _disposed;

    private AuthenticationAttemptLease(
        bool accepted,
        string? reasonCode,
        TimeSpan retryAfter,
        Action? release,
        Action? authenticated)
    {
        IsAccepted = accepted;
        ReasonCode = reasonCode;
        RetryAfter = retryAfter;
        _release = release;
        _authenticated = authenticated;
    }

    public bool IsAccepted { get; }
    public string? ReasonCode { get; }
    public TimeSpan RetryAfter { get; }

    internal static AuthenticationAttemptLease Accepted(
        Action release,
        Action authenticated) =>
        new(true, null, TimeSpan.Zero, release, authenticated);

    internal static AuthenticationAttemptLease Rejected(
        string reasonCode,
        TimeSpan retryAfter) =>
        new(false, reasonCode, retryAfter, null, null);

    public void MarkAuthenticated()
    {
        if (!IsAccepted)
        {
            throw new InvalidOperationException(
                "A rejected authentication attempt cannot succeed.");
        }

        if (Interlocked.Exchange(ref _authenticationRecorded, 1) == 0)
        {
            _authenticated?.Invoke();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _release?.Invoke();
        }
    }
}
