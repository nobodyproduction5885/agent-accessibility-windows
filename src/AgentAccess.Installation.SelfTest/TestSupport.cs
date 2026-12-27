using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Credentials;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

internal static class TestAssert
{
    public static void True(bool value, string? message = null)
    {
        if (!value) throw new InvalidOperationException(message ?? "Expected true.");
    }

    public static void False(bool value, string? message = null) => True(!value, message ?? "Expected false.");

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
        }
    }

    public static async Task CodeAsync(string code, Func<Task> action)
    {
        try
        {
            await action();
            throw new InvalidOperationException("Expected " + code);
        }
        catch (InstallationContractException ex)
        {
            Equal(code, ex.ErrorCode);
        }
    }

    public static void Code(string code, Action action)
    {
        try
        {
            action();
            throw new InvalidOperationException("Expected " + code);
        }
        catch (InstallationContractException ex)
        {
            Equal(code, ex.ErrorCode);
        }
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "agentaccess-install-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, true);
        }
        catch
        {
        }
    }
}

internal sealed record TestPackage(
    string Root,
    ReleaseManifest Manifest,
    SignerPolicy Policy);

internal static class TestPackageBuilder
{
    private static readonly (string Path, PackageFileRole Role, bool Entry)[] Inventory =
    [
        ("AgentAccess.Admin.exe", PackageFileRole.AdminCli, true),
        ("AgentAccess.ApprovalDesk.exe", PackageFileRole.ApprovalDesk, true),
        ("AgentAccess.Bootstrap.exe", PackageFileRole.Bootstrap, true),
        ("AgentAccess.Cli.exe", PackageFileRole.ClientCli, true),
        ("AgentAccess.ControlCenter.exe", PackageFileRole.ControlCenter, true),
        ("AgentAccess.Mcp.exe", PackageFileRole.McpAdapter, true),
        ("AgentAccess.Overlay.exe", PackageFileRole.AgentView, true),
        ("AgentAccess.Provider.Worker.exe", PackageFileRole.ProviderWorker, true),
        ("AgentAccess.SecureApi.exe", PackageFileRole.SecureHost, true),
        ("AgentAccess.Setup.exe", PackageFileRole.Setup, true),
        ("sbom.spdx.json", PackageFileRole.Sbom, false)
    ];

    public static TestPackage Create(
        string root,
        string version = "0.6.0-dev",
        PackageArchitecture architecture = PackageArchitecture.X64)
    {
        Directory.CreateDirectory(root);
        var files = new List<ReleaseManifestFile>();
        foreach (var item in Inventory)
        {
            var content = Encoding.UTF8.GetBytes(item.Path + ":" + version);
            File.WriteAllBytes(System.IO.Path.Combine(root, item.Path), content);
            files.Add(new ReleaseManifestFile(
                item.Path,
                item.Role,
                content.Length,
                Sha(content),
                AuthenticodeRequired: item.Role != PackageFileRole.Sbom));
        }
        files.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        var sbom = files.Single(value => value.Role == PackageFileRole.Sbom);
        var manifest = new ReleaseManifest(
            AgentAccessInstallationVersion.ManifestSchema,
            AgentAccessInstallationVersion.ProductId,
            version,
            "package-" + version.Replace('.', '-'),
            architecture,
            "test-policy",
            DateTimeOffset.Parse("2026-08-25T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            "0.5.0",
            1,
            1,
            sbom.Path,
            sbom.Sha256,
            files,
            Inventory.Where(value => value.Entry)
                .Select(value => new ReleaseEntryPoint(value.Role, value.Path, []))
                .OrderBy(value => value.Role)
                .ToArray());
        InstallationValidators.ValidateManifest(manifest);
        var manifestHash = ManifestCanonicalizer.Sha256(manifest);
        var signature = new ManifestSignatureEnvelope(
            AgentAccessInstallationVersion.SignatureSchema,
            "test-policy",
            manifestHash,
            ManifestSignatureAlgorithm.RsaSha256,
            "AQ==",
            "AQ==",
            DateTimeOffset.Parse("2026-08-25T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        File.WriteAllText(
            System.IO.Path.Combine(root, PackageVerifier.ManifestFileName),
            JsonSerializer.Serialize(manifest, InstallationJson.CreateOptions(writeIndented: true)),
            new UTF8Encoding(false));
        File.WriteAllText(
            System.IO.Path.Combine(root, PackageVerifier.SignatureFileName),
            JsonSerializer.Serialize(signature, InstallationJson.CreateOptions(writeIndented: true)),
            new UTF8Encoding(false));
        var policy = new SignerPolicy(
            AgentAccessInstallationVersion.ManifestSchema,
            "test-policy",
            SigningProfile.Development,
            "CN=AgentAccess Test",
            ["1111111111111111111111111111111111111111"],
            ["rsa-sha256"],
            Inventory.Where(value => value.Role != PackageFileRole.Sbom).Select(value => value.Role).Distinct().ToArray(),
            false,
            false,
            "0.5.0");
        return new TestPackage(root, manifest, policy);
    }

    public static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

internal sealed class FakeSignatureVerifier(
    bool trusted = true,
    string? signerIdentity = null) : IManifestSignatureVerifier
{
    public Task<ManifestSignatureResult> VerifyAsync(
        ReadOnlyMemory<byte> canonicalManifest,
        ManifestSignatureEnvelope envelope,
        SignerPolicy policy,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ManifestSignatureResult(
            trusted,
            policy.PolicyId,
            signerIdentity ?? policy.PolicyId,
            trusted ? null : "INSTALLATION_TEST_SIGNATURE_REJECTED"));
}

internal sealed class FakeAuthenticodeVerifier(
    bool trusted = true,
    string? signerIdentity = null,
    string? timestampSignerIdentity = null,
    DateTimeOffset? trustedSigningTimeUtc = null) : IAuthenticodeVerifier
{
    public Task<AuthenticodeResult> VerifyAsync(
        string filePath,
        SignerPolicy policy,
        PackageFileRole role,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new AuthenticodeResult(
            trusted,
            signerIdentity ?? policy.PolicyId,
            timestampSignerIdentity is not null,
            trusted ? null : "INSTALLATION_TEST_AUTHENTICODE_REJECTED",
            timestampSignerIdentity,
            trustedSigningTimeUtc));
}

internal sealed class FakeHealthProbe(bool healthy = true) : IInstallHealthProbe
{
    public Task<InstallationHealthResult> ProbeAsync(
        string versionRoot,
        ReleaseManifest manifest,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new InstallationHealthResult(
            healthy,
            healthy ? "INSTALLATION_HEALTH_OK" : "INSTALLATION_TEST_HEALTH_FAILED",
            healthy ? "Healthy" : "Unhealthy"));
}

internal sealed class FakeShortcutService : IShortcutService
{
    public int Creates { get; private set; }
    public int Removes { get; private set; }
    public string? LastPath { get; private set; }
    public int CreateFailuresRemaining { get; set; }

    public Task CreateAsync(string bootstrapPath, CancellationToken cancellationToken = default)
    {
        Creates++;
        if (CreateFailuresRemaining > 0)
        {
            CreateFailuresRemaining--;
            throw new InvalidOperationException("Shortcut activation failed.");
        }
        LastPath = bootstrapPath;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        Removes++;
        return Task.CompletedTask;
    }
}

internal sealed class FakeProcessController : IOwnedProcessController
{
    public int Stops { get; private set; }
    public Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        Stops++;
        return Task.CompletedTask;
    }
}

internal sealed class FakeVault : ICredentialVault
{
    private readonly Dictionary<string, byte[]> _items = new(StringComparer.Ordinal);
    public bool FailWrites { get; set; }
    public IReadOnlyCollection<string> Targets => _items.Keys;

    public Task WriteAsync(CredentialDescriptor descriptor, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken = default)
    {
        if (FailWrites) throw new InvalidOperationException("Vault failure.");
        _items[descriptor.Target] = secret.ToArray();
        return Task.CompletedTask;
    }

    public Task<CredentialSecret?> ReadAsync(string target, CancellationToken cancellationToken = default) =>
        Task.FromResult(_items.TryGetValue(target, out var bytes) ? new CredentialSecret(bytes) : null);

    public Task DeleteAsync(string target, CancellationToken cancellationToken = default)
    {
        if (_items.Remove(target, out var bytes)) CryptographicOperations.ZeroMemory(bytes);
        return Task.CompletedTask;
    }
}
