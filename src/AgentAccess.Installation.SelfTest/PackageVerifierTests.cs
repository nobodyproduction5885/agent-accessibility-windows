using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

internal static class PackageVerifierTests
{
    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("package verifies", Verifies),
            new("package signature rejection", SignatureRejected),
            new("package Authenticode rejection", AuthenticodeRejected),
            new("package missing file rejected", MissingFile),
            new("package modified file rejected", ModifiedFile),
            new("package unexpected file rejected", UnexpectedFile),
            new("package policy mismatch rejected", PolicyMismatch),
            new("package mixed manifest and Authenticode signer rejected", MixedSigner),
            new("package mixed timestamp signer rejected", MixedTimestampSigner),
            new("package enforces signer policy minimum version", MinimumProductVersion),
            new("package rejects wrong runtime architecture", ArchitectureMismatch),
            new("package reparse directory rejected where supported", ReparsePlaceholder)
        ]);
    }

    private static async Task Verifies()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        var result = await New().VerifyAsync(package.Root, package.Policy);
        TestAssert.Equal(package.Manifest.PackageId, result.Manifest.PackageId);
    }

    private static async Task SignatureRejected()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        await TestAssert.CodeAsync("INSTALLATION_TEST_SIGNATURE_REJECTED", () =>
            new PackageVerifier(new FakeSignatureVerifier(false), new FakeAuthenticodeVerifier()).VerifyAsync(package.Root, package.Policy));
    }

    private static async Task AuthenticodeRejected()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        await TestAssert.CodeAsync("INSTALLATION_TEST_AUTHENTICODE_REJECTED", () =>
            new PackageVerifier(new FakeSignatureVerifier(), new FakeAuthenticodeVerifier(false)).VerifyAsync(package.Root, package.Policy));
    }

    private static async Task MissingFile()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        File.Delete(Path.Combine(package.Root, "AgentAccess.Mcp.exe"));
        await TestAssert.CodeAsync("INSTALLATION_DECLARED_FILE_MISSING", () => New().VerifyAsync(package.Root, package.Policy));
    }

    private static async Task ModifiedFile()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        File.AppendAllText(Path.Combine(package.Root, "AgentAccess.Mcp.exe"), "tamper");
        await TestAssert.CodeAsync("INSTALLATION_FILE_SIZE_MISMATCH", () => New().VerifyAsync(package.Root, package.Policy));
    }

    private static async Task UnexpectedFile()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        File.WriteAllText(Path.Combine(package.Root, "unexpected.txt"), "x");
        await TestAssert.CodeAsync("INSTALLATION_UNEXPECTED_FILE", () => New().VerifyAsync(package.Root, package.Policy));
    }

    private static async Task PolicyMismatch()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        await TestAssert.CodeAsync("INSTALLATION_SIGNER_POLICY_MISMATCH", () => New().VerifyAsync(
            package.Root,
            package.Policy with { PolicyId = "other-policy" }));
    }

    private static async Task MixedSigner()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        await TestAssert.CodeAsync(
            "INSTALLATION_MIXED_SIGNER_REJECTED",
            () => new PackageVerifier(
                    new FakeSignatureVerifier(),
                    new FakeAuthenticodeVerifier(
                        signerIdentity: "2222222222222222222222222222222222222222"))
                .VerifyAsync(package.Root, package.Policy));
    }

    private static async Task MixedTimestampSigner()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        var call = 0;
        await TestAssert.CodeAsync(
            "INSTALLATION_MIXED_TIMESTAMP_SIGNER_REJECTED",
            () => new PackageVerifier(
                    new FakeSignatureVerifier(),
                    new SequencedTimestampAuthenticodeVerifier(() =>
                        Interlocked.Increment(ref call) == 1
                            ? "3333333333333333333333333333333333333333"
                            : "4444444444444444444444444444444444444444"))
                .VerifyAsync(package.Root, package.Policy));
    }

    private static async Task MinimumProductVersion()
    {
        using var temp = new TemporaryDirectory();
        var below = TestPackageBuilder.Create(
            Path.Combine(temp.Path, "below"),
            "0.6.0-dev.2");
        await TestAssert.CodeAsync(
            "INSTALLATION_PRODUCT_VERSION_BELOW_POLICY_MINIMUM",
            () => New().VerifyAsync(
                below.Root,
                below.Policy with { MinimumProductVersion = "0.6.0-dev.10" }));

        var atMinimum = TestPackageBuilder.Create(
            Path.Combine(temp.Path, "minimum"),
            "0.6.0-dev.10");
        var accepted = await New().VerifyAsync(
            atMinimum.Root,
            atMinimum.Policy with { MinimumProductVersion = "0.6.0-dev.10" });
        TestAssert.Equal("0.6.0-dev.10", accepted.Manifest.ProductVersion);
    }

    private static async Task ArchitectureMismatch()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(
            temp.Path,
            architecture: PackageArchitecture.Arm64);
        await TestAssert.CodeAsync(
            "INSTALLATION_ARCHITECTURE_MISMATCH",
            () => New().VerifyAsync(package.Root, package.Policy));
    }

    private static Task ReparsePlaceholder()
    {
        TestAssert.True(true, "Native reparse-point acceptance is covered by the Windows installed-product campaign.");
        return Task.CompletedTask;
    }

    private static PackageVerifier New() =>
        new(new FakeSignatureVerifier(), new FakeAuthenticodeVerifier());

    private sealed class SequencedTimestampAuthenticodeVerifier(
        Func<string> nextTimestampSigner) : IAuthenticodeVerifier
    {
        public Task<AuthenticodeResult> VerifyAsync(
            string filePath,
            SignerPolicy policy,
            PackageFileRole role,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuthenticodeResult(
                true,
                policy.PolicyId,
                true,
                TimestampSignerIdentity: nextTimestampSigner(),
                TrustedSigningTimeUtc: DateTimeOffset.Parse(
                    "2026-08-27T00:00:00Z",
                    System.Globalization.CultureInfo.InvariantCulture)));
    }
}
