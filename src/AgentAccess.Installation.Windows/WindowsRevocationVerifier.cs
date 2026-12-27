using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public enum WindowsRevocationOutcome
{
    Good,
    Revoked,
    Offline,
    Timeout,
    Unknown,
    StaleCache,
    ResponderError
}

public sealed record WindowsRevocationResult(
    bool Trusted,
    WindowsRevocationOutcome Outcome,
    string Code,
    DateTimeOffset? CheckedAtUtc = null);

public interface IWindowsRevocationStatusProvider
{
    Task<WindowsRevocationOutcome> CheckAsync(
        X509Certificate2 certificate,
        X509Certificate2Collection extraCertificates,
        X509Certificate2Collection customTrustRoots,
        string requiredEnhancedKeyUsageOid,
        DateTimeOffset verificationTimeUtc,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

public sealed class WindowsRevocationVerifier
{
    private readonly IWindowsRevocationStatusProvider _statusProvider;

    public WindowsRevocationVerifier(
        IWindowsRevocationStatusProvider? statusProvider = null)
    {
        _statusProvider = statusProvider
            ?? new WindowsChainRevocationStatusProvider();
    }

    public async Task<WindowsRevocationResult> VerifyAsync(
        X509Certificate2 certificate,
        WindowsProductionTrustContext context,
        string requiredEnhancedKeyUsageOid,
        X509Certificate2Collection? messageCertificates = null,
        CancellationToken cancellationToken = default,
        DateTimeOffset? verificationTimeUtc = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            requiredEnhancedKeyUsageOid);
        cancellationToken.ThrowIfCancellationRequested();

        var policy = context.Policy.Revocation;
        ReleaseTrustValidators.ValidateRevocationPolicy(
            policy,
            production: true);
        var timeout = TimeSpan.FromSeconds(policy.TimeoutSeconds);
        var extraCertificates = new X509Certificate2Collection();
        extraCertificates.AddRange(context.ExtraCertificates);
        if (messageCertificates is not null)
        {
            extraCertificates.AddRange(messageCertificates);
        }
        var outcome = await _statusProvider.CheckAsync(
            certificate,
            extraCertificates,
            context.CustomTrustRoots,
            requiredEnhancedKeyUsageOid,
            (verificationTimeUtc ?? context.UtcNow).ToUniversalTime(),
            timeout,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var now = context.UtcNow;
        if (outcome == WindowsRevocationOutcome.Good)
        {
            return new WindowsRevocationResult(
                true,
                outcome,
                "RELEASE_REVOCATION_GOOD",
                now);
        }
        if (outcome == WindowsRevocationOutcome.Revoked)
        {
            return Failed(outcome, "RELEASE_REVOCATION_REVOKED");
        }

        return outcome switch
        {
            WindowsRevocationOutcome.Offline => Failed(
                outcome,
                "RELEASE_REVOCATION_OFFLINE"),
            WindowsRevocationOutcome.Timeout => Failed(
                outcome,
                "RELEASE_REVOCATION_TIMEOUT"),
            WindowsRevocationOutcome.Unknown => Failed(
                outcome,
                "RELEASE_REVOCATION_UNKNOWN"),
            _ => Failed(
                WindowsRevocationOutcome.ResponderError,
                "RELEASE_REVOCATION_RESPONDER_ERROR")
        };
    }

    private static WindowsRevocationResult Failed(
        WindowsRevocationOutcome outcome,
        string code) => new(false, outcome, code);
}

public sealed class WindowsChainRevocationStatusProvider :
    IWindowsRevocationStatusProvider
{
    private static readonly SemaphoreSlim ChainBuildSlots = new(4, 4);

    public async Task<WindowsRevocationOutcome> CheckAsync(
        X509Certificate2 certificate,
        X509Certificate2Collection extraCertificates,
        X509Certificate2Collection customTrustRoots,
        string requiredEnhancedKeyUsageOid,
        DateTimeOffset verificationTimeUtc,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        bool acquired;
        try
        {
            acquired = await ChainBuildSlots.WaitAsync(
                timeout,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        if (!acquired)
        {
            return WindowsRevocationOutcome.Timeout;
        }

        var buildTask = Task.Run(
            () => Build(
                certificate,
                extraCertificates,
                customTrustRoots,
                requiredEnhancedKeyUsageOid,
                verificationTimeUtc,
                timeout),
            CancellationToken.None);
        _ = buildTask.ContinueWith(
            _ => ChainBuildSlots.Release(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            return await buildTask.WaitAsync(
                timeout,
                cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return WindowsRevocationOutcome.Timeout;
        }
    }

    private static WindowsRevocationOutcome Build(
        X509Certificate2 certificate,
        X509Certificate2Collection extraCertificates,
        X509Certificate2Collection customTrustRoots,
        string requiredEnhancedKeyUsageOid,
        DateTimeOffset verificationTimeUtc,
        TimeSpan timeout)
    {
        try
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.Online;
            chain.ChainPolicy.RevocationFlag =
                X509RevocationFlag.ExcludeRoot;
            chain.ChainPolicy.VerificationFlags =
                X509VerificationFlags.NoFlag;
            chain.ChainPolicy.VerificationTime =
                verificationTimeUtc.UtcDateTime;
            chain.ChainPolicy.UrlRetrievalTimeout = timeout;
            chain.ChainPolicy.DisableCertificateDownloads = false;
            chain.ChainPolicy.ApplicationPolicy.Add(
                new Oid(requiredEnhancedKeyUsageOid));
            chain.ChainPolicy.ExtraStore.AddRange(extraCertificates);
            if (customTrustRoots.Count > 0)
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.AddRange(
                    customTrustRoots);
            }

            var built = chain.Build(certificate);
            var flags = chain.ChainStatus.Aggregate(
                X509ChainStatusFlags.NoError,
                (current, value) => current | value.Status);
            if ((flags & X509ChainStatusFlags.Revoked) != 0)
            {
                return WindowsRevocationOutcome.Revoked;
            }
            if ((flags & X509ChainStatusFlags.OfflineRevocation) != 0)
            {
                return WindowsRevocationOutcome.Offline;
            }
            if ((flags & X509ChainStatusFlags.RevocationStatusUnknown) != 0)
            {
                return WindowsRevocationOutcome.Unknown;
            }
            return built
                ? WindowsRevocationOutcome.Good
                : WindowsRevocationOutcome.ResponderError;
        }
        catch (CryptographicException)
        {
            return WindowsRevocationOutcome.ResponderError;
        }
    }
}
