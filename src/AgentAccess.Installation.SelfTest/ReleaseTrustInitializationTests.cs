using AgentAccess.Installation;

internal static class ReleaseTrustInitializationTests
{
    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new(
                "release trust initialization permits only a fresh install",
                FreshInstallIsAllowed),
            new(
                "release trust initialization rejects installed product residue",
                InstalledProductResidueIsRejected),
            new(
                "release trust initialization ignores unpublished staging residue",
                StagingOnlyResidueIsAllowed),
            new(
                "release trust initialization rejects published snapshot residue",
                PublishedSnapshotResidueIsRejected)
        ]);
    }

    private static Task FreshInstallIsAllowed()
    {
        using var temporary = new TemporaryDirectory();
        var layout = InstallationLayout.Create(
            Path.Combine(temporary.Path, "product"),
            Path.Combine(temporary.Path, "state"));
        var trustRoot = Path.Combine(layout.StateRoot, "release-trust");

        TestAssert.True(
            ReleaseTrustInitializationPolicy.CanInitializeForInstall(layout));
        TestAssert.False(
            ReleaseTrustInitializationPolicy.HasPublishedSnapshotResidue(
                trustRoot));
        ReleaseTrustInitializationPolicy.EnsureFreshInstallInitialization(
            layout,
            trustRoot);
        return Task.CompletedTask;
    }

    private static Task InstalledProductResidueIsRejected()
    {
        using var temporary = new TemporaryDirectory();
        var layout = InstallationLayout.Create(
            Path.Combine(temporary.Path, "product"),
            Path.Combine(temporary.Path, "state"));
        Directory.CreateDirectory(layout.ProductRoot);
        File.WriteAllText(layout.ActiveRecordPath, "established");
        var trustRoot = Path.Combine(layout.StateRoot, "release-trust");

        TestAssert.False(
            ReleaseTrustInitializationPolicy.CanInitializeForInstall(layout));
        TestAssert.Code(
            "RELEASE_TRUST_STATE_MISSING",
            () => ReleaseTrustInitializationPolicy
                .EnsureFreshInstallInitialization(layout, trustRoot));
        return Task.CompletedTask;
    }

    private static Task StagingOnlyResidueIsAllowed()
    {
        using var temporary = new TemporaryDirectory();
        var layout = InstallationLayout.Create(
            Path.Combine(temporary.Path, "product"),
            Path.Combine(temporary.Path, "state"));
        var trustRoot = Path.Combine(layout.StateRoot, "release-trust");
        Directory.CreateDirectory(Path.Combine(
            trustRoot,
            "snapshots",
            ".staging-interrupted"));

        TestAssert.False(
            ReleaseTrustInitializationPolicy.HasPublishedSnapshotResidue(
                trustRoot));
        ReleaseTrustInitializationPolicy.EnsureFreshInstallInitialization(
            layout,
            trustRoot);
        return Task.CompletedTask;
    }

    private static Task PublishedSnapshotResidueIsRejected()
    {
        using var temporary = new TemporaryDirectory();
        var trustRoot = Path.Combine(
            temporary.Path,
            "state",
            "release-trust");
        Directory.CreateDirectory(Path.Combine(
            trustRoot,
            "snapshots",
            "g00000001-r00000000000000000000-existing"));

        TestAssert.True(
            ReleaseTrustInitializationPolicy.HasPublishedSnapshotResidue(
                trustRoot));
        TestAssert.Code(
            "RELEASE_TRUST_STATE_MISSING",
            () => ReleaseTrustInitializationPolicy
                .EnsureNoPublishedSnapshotResidue(trustRoot));
        return Task.CompletedTask;
    }
}
