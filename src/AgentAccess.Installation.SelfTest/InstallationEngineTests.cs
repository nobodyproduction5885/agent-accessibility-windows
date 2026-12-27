using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

internal static class InstallationEngineTests
{
    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("engine installs verified package", Install),
            new("engine verifies active package", Verify),
            new("engine rejects same-version install", SameVersion),
            new("engine updates and retains rollback", Update),
            new("engine orders semantic prerelease versions", SemanticPrereleaseOrdering),
            new("engine bounds retained versions", RetainedVersions),
            new("engine rolls back", Rollback),
            new("engine repairs same version", Repair),
            new("engine repair execution boundary is fail closed", RepairExecutionBoundary),
            new("engine rejects failed health", HealthFailure),
            new("engine preserves prior active version when shortcut activation fails", ShortcutActivationFailure),
            new("engine uninstall execution boundary is fail closed", UninstallExecutionBoundary),
            new("engine uninstalls product but preserves state", Uninstall),
            new("engine purge requires confirmation", PurgeConfirmation),
            new("engine purge deletes approved vault target", Purge)
        ]);
    }

    private static async Task Install()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        var result = await fixture.Engine.InstallAsync(fixture.Package.Root);
        TestAssert.True(result.Succeeded);
        TestAssert.True(Directory.Exists(fixture.Layout.VersionRoot("0.6.0-dev")));
        TestAssert.Equal(1, fixture.Shortcuts.Creates);
    }

    private static async Task Verify()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        TestAssert.True((await fixture.Engine.VerifyAsync()).Succeeded);
    }

    private static async Task SameVersion()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        await TestAssert.CodeAsync("INSTALLATION_ALREADY_INSTALLED", () => fixture.Engine.InstallAsync(fixture.Package.Root));
    }

    private static async Task Update()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        var updateRoot = Path.Combine(temp.Path, "bundle-update");
        var update = TestPackageBuilder.Create(updateRoot, "0.6.1-dev");
        var result = await fixture.Engine.UpdateAsync(update.Root);
        TestAssert.Equal("0.6.1-dev", result.ActiveVersion);
        TestAssert.Equal("0.6.0-dev", result.RollbackVersion);
    }

    private static async Task SemanticPrereleaseOrdering()
    {
        using var numericTemp = new TemporaryDirectory();
        var numeric = Fixture.Create(numericTemp.Path, version: "0.6.0-dev.2");
        await numeric.Engine.InstallAsync(numeric.Package.Root);
        var dev10 = TestPackageBuilder.Create(
            Path.Combine(numericTemp.Path, "bundle-dev-10"),
            "0.6.0-dev.10");
        var upgraded = await numeric.Engine.UpdateAsync(dev10.Root);
        TestAssert.Equal("0.6.0-dev.10", upgraded.ActiveVersion);
        var dev3 = TestPackageBuilder.Create(
            Path.Combine(numericTemp.Path, "bundle-dev-3"),
            "0.6.0-dev.3");
        await TestAssert.CodeAsync(
            "INSTALLATION_VERSION_TRANSITION_REJECTED",
            () => numeric.Engine.UpdateAsync(dev3.Root));

        using var releaseTemp = new TemporaryDirectory();
        var release = Fixture.Create(releaseTemp.Path, version: "0.6.0-dev.10");
        await release.Engine.InstallAsync(release.Package.Root);
        var stable = TestPackageBuilder.Create(
            Path.Combine(releaseTemp.Path, "bundle-stable"),
            "0.6.0");
        TestAssert.Equal(
            "0.6.0",
            (await release.Engine.UpdateAsync(stable.Root)).ActiveVersion);

        using var mixedTemp = new TemporaryDirectory();
        var mixed = Fixture.Create(mixedTemp.Path, version: "0.6.0-dev.2");
        await mixed.Engine.InstallAsync(mixed.Package.Root);
        var nonnumeric = TestPackageBuilder.Create(
            Path.Combine(mixedTemp.Path, "bundle-nonnumeric"),
            "0.6.0-dev.alpha");
        TestAssert.Equal(
            "0.6.0-dev.alpha",
            (await mixed.Engine.UpdateAsync(nonnumeric.Root)).ActiveVersion);
        var longer = TestPackageBuilder.Create(
            Path.Combine(mixedTemp.Path, "bundle-longer"),
            "0.6.0-dev.alpha.1");
        TestAssert.Equal(
            "0.6.0-dev.alpha.1",
            (await mixed.Engine.UpdateAsync(longer.Root)).ActiveVersion);
    }

    private static async Task RetainedVersions()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        var update1 = TestPackageBuilder.Create(
            Path.Combine(temp.Path, "bundle-update-1"),
            "0.6.1-dev");
        await fixture.Engine.UpdateAsync(update1.Root);
        var update2 = TestPackageBuilder.Create(
            Path.Combine(temp.Path, "bundle-update-2"),
            "0.6.2-dev");
        var updated = await fixture.Engine.UpdateAsync(update2.Root);
        TestAssert.Equal("0.6.2-dev", updated.ActiveVersion);
        TestAssert.Equal("0.6.1-dev", updated.RollbackVersion);
        AssertVersions(fixture.Layout, "0.6.1-dev", "0.6.2-dev");

        var rolledBack = await fixture.Engine.RollbackAsync();
        TestAssert.Equal("0.6.1-dev", rolledBack.ActiveVersion);
        TestAssert.Equal("0.6.2-dev", rolledBack.RollbackVersion);
        AssertVersions(fixture.Layout, "0.6.1-dev", "0.6.2-dev");
    }

    private static async Task Rollback()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        var update = TestPackageBuilder.Create(Path.Combine(temp.Path, "bundle-update"), "0.6.1-dev");
        await fixture.Engine.UpdateAsync(update.Root);
        var result = await fixture.Engine.RollbackAsync();
        TestAssert.Equal("0.6.0-dev", result.ActiveVersion);
    }

    private static async Task Repair()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        var update = TestPackageBuilder.Create(
            Path.Combine(temp.Path, "bundle-update"),
            "0.6.1-dev");
        await fixture.Engine.UpdateAsync(update.Root);
        File.AppendAllText(
            Path.Combine(
                fixture.Layout.VersionRoot("0.6.1-dev"),
                "AgentAccess.Cli.exe"),
            "broken");
        var result = await fixture.Engine.RepairAsync(update.Root);
        TestAssert.True(result.Succeeded);
        TestAssert.True((await fixture.Engine.VerifyAsync()).Succeeded);
        TestAssert.Equal("0.6.0-dev", result.RollbackVersion);
        var rollback = await fixture.Engine.RollbackAsync();
        TestAssert.Equal("0.6.0-dev", rollback.ActiveVersion);
    }

    private static async Task HealthFailure()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path, healthy: false);
        await TestAssert.CodeAsync("INSTALLATION_TEST_HEALTH_FAILED", () => fixture.Engine.InstallAsync(fixture.Package.Root));
        TestAssert.True(new JsonActiveVersionStore(fixture.Layout.ActiveRecordPath).Read() is null);
    }

    private static async Task ShortcutActivationFailure()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        fixture.Shortcuts.CreateFailuresRemaining = 1;
        var update = TestPackageBuilder.Create(
            Path.Combine(temp.Path, "bundle-shortcut-failure"),
            "0.6.1-dev");
        await TestAssert.CodeAsync(
            "INSTALLATION_SHORTCUT_ACTIVATION_FAILED",
            () => fixture.Engine.UpdateAsync(update.Root));

        var active = new JsonActiveVersionStore(
            fixture.Layout.ActiveRecordPath).Read();
        TestAssert.Equal("0.6.0-dev", active?.ActiveVersion);
        TestAssert.True((await fixture.Engine.VerifyAsync()).Succeeded);
        TestAssert.False(Directory.Exists(
            fixture.Layout.VersionRoot("0.6.1-dev")));
        TestAssert.True(fixture.Shortcuts.LastPath?.EndsWith(
            "AgentAccess.Bootstrap.exe",
            StringComparison.OrdinalIgnoreCase) == true);
    }

    private static async Task RepairExecutionBoundary()
    {
        using var temp = new TemporaryDirectory();
        var product = Path.Combine(temp.Path, "product");
        var installedProcess = Path.Combine(
            product,
            "versions",
            "0.6.0-dev",
            "AgentAccess.Setup.exe");
        var fixture = Fixture.Create(
            temp.Path,
            processPathProvider: () => installedProcess);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        await TestAssert.CodeAsync(
            "INSTALLATION_REPAIR_EXTERNAL_SETUP_REQUIRED",
            () => fixture.Engine.RepairAsync(fixture.Package.Root));
        TestAssert.True((await fixture.Engine.VerifyAsync()).Succeeded);
    }

    private static async Task UninstallExecutionBoundary()
    {
        using var temp = new TemporaryDirectory();
        var product = Path.Combine(temp.Path, "product");
        var installedProcess = Path.Combine(
            product,
            "versions",
            "0.6.0-dev",
            "AgentAccess.Setup.exe");
        var externalProcess = Path.Combine(
            temp.Path,
            "bundle",
            "AgentAccess.Setup.exe");
        TestAssert.False(
            InstallationExecutionBoundary.IsExternalToProductRoot(
                product,
                installedProcess));
        TestAssert.True(
            InstallationExecutionBoundary.IsExternalToProductRoot(
                product,
                externalProcess));
        TestAssert.False(
            InstallationExecutionBoundary.IsExternalToProductRoot(
                product,
                processPath: null));
        var fixture = Fixture.Create(
            temp.Path,
            processPathProvider: () => installedProcess);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        await TestAssert.CodeAsync(
            "INSTALLATION_UNINSTALL_EXTERNAL_SETUP_REQUIRED",
            () => fixture.Engine.UninstallAsync());
        TestAssert.True((await fixture.Engine.VerifyAsync()).Succeeded);
    }

    private static async Task Uninstall()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await fixture.Engine.InstallAsync(fixture.Package.Root);
        Directory.CreateDirectory(fixture.Layout.StateRoot);
        File.WriteAllText(Path.Combine(fixture.Layout.StateRoot, "keep.txt"), "state");
        await fixture.Engine.UninstallAsync();
        TestAssert.True(File.Exists(Path.Combine(fixture.Layout.StateRoot, "keep.txt")));
        TestAssert.False(Directory.Exists(fixture.Layout.ProductRoot));
        TestAssert.Equal(1, fixture.Shortcuts.Removes);
    }

    private static async Task PurgeConfirmation()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        await TestAssert.CodeAsync("INSTALLATION_PURGE_CONFIRMATION_REQUIRED", () =>
            fixture.Engine.PurgeUserDataAsync(false, [], new FakeVault()));
    }

    private static async Task Purge()
    {
        using var temp = new TemporaryDirectory();
        var fixture = Fixture.Create(temp.Path);
        Directory.CreateDirectory(fixture.Layout.StateRoot);
        File.WriteAllText(Path.Combine(fixture.Layout.StateRoot, "state.txt"), "state");
        var vault = new FakeVault();
        await vault.WriteAsync(new CredentialDescriptor("client_test", "client_test", "test", DateTimeOffset.UtcNow), new byte[32]);
        await fixture.Engine.PurgeUserDataAsync(true, ["client_test"], vault);
        TestAssert.False(vault.Targets.Any());
        TestAssert.False(Directory.Exists(fixture.Layout.StateRoot));
        TestAssert.False(Directory.Exists(fixture.Layout.ProductRoot));
    }

    private static void AssertVersions(
        InstallationLayout layout,
        params string[] expected)
    {
        var actual = Directory.EnumerateDirectories(layout.VersionsRoot)
            .Select(Path.GetFileName)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var orderedExpected = expected
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        TestAssert.Equal(
            string.Join('|', orderedExpected),
            string.Join('|', actual));
    }

    private sealed record Fixture(
        InstallationLayout Layout,
        TestPackage Package,
        InstallationEngine Engine,
        FakeShortcutService Shortcuts)
    {
        public static Fixture Create(
            string root,
            bool healthy = true,
            string version = "0.6.0-dev",
            Func<string?>? processPathProvider = null)
        {
            var package = TestPackageBuilder.Create(
                Path.Combine(root, "bundle"),
                version);
            var layout = InstallationLayout.Create(Path.Combine(root, "product"), Path.Combine(root, "state"));
            var shortcuts = new FakeShortcutService();
            var engine = new InstallationEngine(
                layout,
                package.Policy,
                new PackageVerifier(new FakeSignatureVerifier(), new FakeAuthenticodeVerifier()),
                new JsonActiveVersionStore(layout.ActiveRecordPath),
                new FakeHealthProbe(healthy),
                shortcuts,
                new FakeProcessController(),
                processPathProvider);
            return new Fixture(layout, package, engine, shortcuts);
        }
    }
}
