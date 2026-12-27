using System.Text;
using System.Text.Json;
using AgentAccess.Installation.Contracts;

internal static class ManifestContractTests
{
    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("valid manifest", ValidManifest),
            new("canonical manifest stable", CanonicalStable),
            new("path separators normalize", PathNormalize),
            new("path traversal rejected", () => RejectPath("../x.exe")),
            new("rooted path rejected", () => RejectPath("C:/x.exe")),
            new("UNC path rejected", () => RejectPath("\\\\host\\x.exe")),
            new("alternate data stream rejected", () => RejectPath("x.exe:stream")),
            new("device name rejected", () => RejectPath("CON.txt")),
            new("trailing dot rejected", () => RejectPath("x./a.exe")),
            new("empty segment rejected", () => RejectPath("a//b.exe")),
            new("duplicate path rejected", DuplicatePath),
            new("unordered paths rejected", Unordered),
            new("missing bootstrap rejected", MissingBootstrap),
            new("missing sbom rejected", MissingSbom),
            new("unsigned executable rejected", UnsignedExecutable),
            new("self-test production path rejected", ForbiddenSelfTest),
            new("numeric enum rejected", NumericEnum),
            new("unknown member rejected", UnknownMember),
            new("duplicate member rejected", DuplicateMember),
            new("invalid active record rejected", InvalidActive),
            new("valid active record", ValidActive),
            new("valid MCP config", ValidMcp),
            new("secret-like MCP config rejected", SecretMcp),
            new("control command inventory complete", ControlInventory)
        ]);
    }

    private static Task ValidManifest()
    {
        using var temp = new TemporaryDirectory();
        var package = TestPackageBuilder.Create(temp.Path);
        InstallationValidators.ValidateManifest(package.Manifest);
        return Task.CompletedTask;
    }

    private static Task CanonicalStable()
    {
        using var temp = new TemporaryDirectory();
        var manifest = TestPackageBuilder.Create(temp.Path).Manifest;
        TestAssert.True(ManifestCanonicalizer.Canonicalize(manifest).SequenceEqual(ManifestCanonicalizer.Canonicalize(manifest)));
        return Task.CompletedTask;
    }

    private static Task PathNormalize()
    {
        TestAssert.Equal("a/b.exe", InstallationPathPolicy.NormalizeManifestPath("a\\b.exe"));
        return Task.CompletedTask;
    }

    private static Task RejectPath(string path)
    {
        TestAssert.Code("INSTALLATION_PATH_INVALID", () => InstallationPathPolicy.NormalizeManifestPath(path));
        return Task.CompletedTask;
    }

    private static Task DuplicatePath()
    {
        using var temp = new TemporaryDirectory();
        var manifest = TestPackageBuilder.Create(temp.Path).Manifest;
        var duplicate = manifest with { Files = manifest.Files.Append(manifest.Files[0] with { Path = manifest.Files[0].Path.ToUpperInvariant() }).ToArray() };
        TestAssert.Code("INSTALLATION_FILE_INVALID", () => InstallationValidators.ValidateManifest(duplicate));
        return Task.CompletedTask;
    }

    private static Task Unordered()
    {
        using var temp = new TemporaryDirectory();
        var manifest = TestPackageBuilder.Create(temp.Path).Manifest;
        var files = manifest.Files.Reverse().ToArray();
        TestAssert.Code("INSTALLATION_FILE_ORDER_INVALID", () => InstallationValidators.ValidateManifest(manifest with { Files = files }));
        return Task.CompletedTask;
    }

    private static Task MissingBootstrap()
    {
        using var temp = new TemporaryDirectory();
        var manifest = TestPackageBuilder.Create(temp.Path).Manifest;
        TestAssert.Code("INSTALLATION_REQUIRED_ROLE_INVALID", () => InstallationValidators.ValidateManifest(
            manifest with { Files = manifest.Files.Where(value => value.Role != PackageFileRole.Bootstrap).ToArray() }));
        return Task.CompletedTask;
    }

    private static Task MissingSbom()
    {
        using var temp = new TemporaryDirectory();
        var manifest = TestPackageBuilder.Create(temp.Path).Manifest;
        TestAssert.Code("INSTALLATION_REQUIRED_ROLE_INVALID", () => InstallationValidators.ValidateManifest(
            manifest with { Files = manifest.Files.Where(value => value.Role != PackageFileRole.Sbom).ToArray() }));
        return Task.CompletedTask;
    }

    private static Task UnsignedExecutable()
    {
        using var temp = new TemporaryDirectory();
        var manifest = TestPackageBuilder.Create(temp.Path).Manifest;
        var files = manifest.Files.Select(value => value.Role == PackageFileRole.SecureHost ? value with { AuthenticodeRequired = false } : value).ToArray();
        TestAssert.Code("INSTALLATION_FILE_INVALID", () => InstallationValidators.ValidateManifest(manifest with { Files = files }));
        return Task.CompletedTask;
    }

    private static Task ForbiddenSelfTest()
    {
        using var temp = new TemporaryDirectory();
        var manifest = TestPackageBuilder.Create(temp.Path).Manifest;
        var files = manifest.Files.Select(value => value.Role == PackageFileRole.RuntimeLibrary ? value : value).ToList();
        files.Add(new ReleaseManifestFile("AgentAccess.SelfTest.exe", PackageFileRole.RuntimeLibrary, 1, new string('a', 64), true));
        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        TestAssert.Code("INSTALLATION_FILE_INVALID", () => InstallationValidators.ValidateManifest(manifest with { Files = files }));
        return Task.CompletedTask;
    }

    private static Task NumericEnum()
    {
        const string json = "{\"schemaVersion\":\"1.0\",\"productId\":\"AgentAccess\",\"productVersion\":\"0.6.0\",\"packageId\":\"p\",\"architecture\":1,\"signerPolicyId\":\"s\",\"createdAtUtc\":\"2026-08-25T00:00:00Z\",\"minimumRollbackVersion\":\"0.5.0\",\"compatibilityVersion\":1,\"stateMigrationVersion\":1,\"sbomPath\":\"s\",\"sbomSha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"files\":[],\"entryPoints\":[]}";
        TestAssert.Code("INSTALLATION_JSON_INVALID", () => InstallationJson.Deserialize<ReleaseManifest>(Encoding.UTF8.GetBytes(json)));
        return Task.CompletedTask;
    }

    private static Task UnknownMember()
    {
        const string json = "{\"schemaVersion\":\"1.0\",\"productId\":\"AgentAccess\",\"activeVersion\":\"0.6.0\",\"activePackageId\":\"p\",\"activeManifestSha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"activatedAtUtc\":\"2026-08-25T00:00:00Z\",\"generation\":1,\"unexpected\":true}";
        TestAssert.Code("INSTALLATION_JSON_INVALID", () => InstallationJson.Deserialize<ActiveVersionRecord>(Encoding.UTF8.GetBytes(json)));
        return Task.CompletedTask;
    }

    private static Task DuplicateMember()
    {
        const string json = "{\"schemaVersion\":\"1.0\",\"schemaVersion\":\"1.0\"}";
        TestAssert.Code("INSTALLATION_JSON_INVALID", () => InstallationJson.Deserialize<ActiveVersionRecord>(Encoding.UTF8.GetBytes(json)));
        return Task.CompletedTask;
    }

    private static Task InvalidActive()
    {
        var record = new ActiveVersionRecord("1.0", "AgentAccess", "0.6.0", "p", new string('a', 64), "0.5.0", null, null, DateTimeOffset.UtcNow, 1);
        TestAssert.Code("INSTALLATION_ACTIVE_RECORD_INVALID", () => InstallationValidators.ValidateActiveRecord(record));
        return Task.CompletedTask;
    }

    private static Task ValidActive()
    {
        var record = new ActiveVersionRecord("1.0", "AgentAccess", "0.6.0", "p", new string('a', 64), null, null, null, DateTimeOffset.UtcNow, 1);
        InstallationValidators.ValidateActiveRecord(record);
        return Task.CompletedTask;
    }

    private static Task ValidMcp()
    {
        var config = new InstalledMcpConfiguration("1.0", "C:\\AgentAccess.Bootstrap.exe", ["launch", "mcp"], "pipe", "client", "client", false);
        InstallationValidators.ValidateInstalledMcpConfiguration(config);
        return Task.CompletedTask;
    }

    private static Task SecretMcp()
    {
        var config = new InstalledMcpConfiguration("1.0", "C:\\secret.exe", ["launch", "mcp"], "pipe", "client", "target", false);
        TestAssert.Code("INSTALLATION_MCP_CONFIGURATION_INVALID", () => InstallationValidators.ValidateInstalledMcpConfiguration(config));
        return Task.CompletedTask;
    }

    private static Task ControlInventory()
    {
        AgentAccess.Installation.ControlCenterCommandCatalog.ValidateExactInventory();
        return Task.CompletedTask;
    }
}
