using System.Security.Cryptography.X509Certificates;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed class WindowsProductionTrustContext
{
    private readonly Func<DateTimeOffset> _utcNow;

    public WindowsProductionTrustContext(
        AuthenticatedProductionSignerPolicy policyEnvelope,
        ReleasePolicyAuthority authority,
        ReleaseTrustState state,
        SignerRevocationRecord? emergencyRevocation = null,
        X509Certificate2Collection? customTrustRoots = null,
        X509Certificate2Collection? extraCertificates = null,
        IWindowsRevocationCache? revocationCache = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        ReleaseTrustValidators.ValidateAuthenticatedProductionSignerPolicy(
            policyEnvelope);
        ReleaseTrustValidators.ValidateReleasePolicyAuthority(authority);
        ReleaseTrustValidators.ValidateReleaseTrustState(state);
        if (emergencyRevocation is not null)
        {
            ReleaseTrustValidators.ValidateSignerRevocationRecord(
                emergencyRevocation);
        }

        PolicyEnvelope = policyEnvelope;
        Authority = authority;
        State = state;
        EmergencyRevocation = emergencyRevocation;
        CustomTrustRoots = Clone(customTrustRoots);
        ExtraCertificates = Clone(extraCertificates);
        RevocationCache = revocationCache ?? new MemoryWindowsRevocationCache();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public AuthenticatedProductionSignerPolicy PolicyEnvelope { get; }

    public ProductionSignerPolicy Policy => PolicyEnvelope.Policy;

    public ReleasePolicyAuthority Authority { get; }

    public ReleaseTrustState State { get; }

    public SignerRevocationRecord? EmergencyRevocation { get; }

    public X509Certificate2Collection CustomTrustRoots { get; }

    public X509Certificate2Collection ExtraCertificates { get; }

    public IWindowsRevocationCache RevocationCache { get; }

    public DateTimeOffset UtcNow => _utcNow().ToUniversalTime();

    public ReleaseTrustDecision EvaluatePolicy(string productVersion) =>
        AgentAccess.Installation.ReleasePolicyAuthenticator
            .EvaluateActivePolicy(
                State,
                PolicyEnvelope,
                Authority,
                productVersion,
                UtcNow);

    public ReleaseTrustDecision EvaluateEmergencyRevocation(
        string signerThumbprint) =>
        AgentAccess.Installation.ReleasePolicyAuthenticator
            .EvaluateEmergencyRevocation(
                State,
                EmergencyRevocation,
                Authority,
                Policy.PolicyId,
                signerThumbprint,
                UtcNow);

    private static X509Certificate2Collection Clone(
        X509Certificate2Collection? certificates)
    {
        var clone = new X509Certificate2Collection();
        if (certificates is not null)
        {
            clone.AddRange(certificates);
        }
        return clone;
    }
}

public sealed record WindowsRevocationCacheEntry(
    string CertificateThumbprint,
    DateTimeOffset CheckedAtUtc);

public interface IWindowsRevocationCache
{
    WindowsRevocationCacheEntry? Read(string certificateThumbprint);

    void Write(WindowsRevocationCacheEntry entry);
}

public sealed class MemoryWindowsRevocationCache : IWindowsRevocationCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, WindowsRevocationCacheEntry> _entries =
        new(StringComparer.Ordinal);

    public WindowsRevocationCacheEntry? Read(string certificateThumbprint)
    {
        var key = NormalizeHex(certificateThumbprint);
        lock (_gate)
        {
            return _entries.TryGetValue(key, out var entry) ? entry : null;
        }
    }

    public void Write(WindowsRevocationCacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalized = entry with
        {
            CertificateThumbprint = NormalizeHex(
                entry.CertificateThumbprint),
            CheckedAtUtc = entry.CheckedAtUtc.ToUniversalTime()
        };
        lock (_gate)
        {
            _entries[normalized.CertificateThumbprint] = normalized;
        }
    }

    private static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
}
