namespace AgentAccess.Installation;

public static class ReleaseTrustInitializationPolicy
{
    private const string SnapshotDirectoryName = "snapshots";
    private const string StagingPrefix = ".staging-";

    public static bool CanInitializeForInstall(InstallationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (File.Exists(layout.ActiveRecordPath))
        {
            return false;
        }
        if (!Directory.Exists(layout.ProductRoot))
        {
            return true;
        }

        InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
            layout.ProductRoot,
            layout.ProductRoot,
            requireExists: true);
        return !Directory.EnumerateFileSystemEntries(layout.ProductRoot).Any();
    }

    public static bool HasPublishedSnapshotResidue(string trustRoot)
    {
        var root = InstallationFileSafety.NormalizeAbsoluteRoot(
            trustRoot,
            nameof(trustRoot));
        if (!Directory.Exists(root))
        {
            return false;
        }

        InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
            root,
            root,
            requireExists: true);
        var snapshotRoot = Path.Combine(root, SnapshotDirectoryName);
        if (!Directory.Exists(snapshotRoot))
        {
            return false;
        }

        InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
            snapshotRoot,
            root,
            requireExists: true);
        return Directory.EnumerateDirectories(snapshotRoot)
            .Select(Path.GetFileName)
            .Any(name => name is not null
                && !name.StartsWith(StagingPrefix, StringComparison.Ordinal));
    }

    public static void EnsureFreshInstallInitialization(
        InstallationLayout layout,
        string trustRoot)
    {
        if (!CanInitializeForInstall(layout)
            || HasPublishedSnapshotResidue(trustRoot))
        {
            throw Failure();
        }
    }

    public static void EnsureNoPublishedSnapshotResidue(string trustRoot)
    {
        if (HasPublishedSnapshotResidue(trustRoot))
        {
            throw Failure();
        }
    }

    private static Contracts.InstallationContractException Failure() =>
        new(
            "RELEASE_TRUST_STATE_MISSING",
            "Existing installation or trust-state residue prevents trust reinitialization.");
}
