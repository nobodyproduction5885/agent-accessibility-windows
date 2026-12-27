using System.Diagnostics;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed class WindowsRoleLauncher
{
    private static readonly HashSet<PackageFileRole> AllowedRoles =
    [
        PackageFileRole.SecureHost,
        PackageFileRole.McpAdapter,
        PackageFileRole.ClientCli,
        PackageFileRole.AdminCli,
        PackageFileRole.AgentView,
        PackageFileRole.ApprovalDesk,
        PackageFileRole.ControlCenter
    ];

    private readonly AgentAccess.Installation.InstallationLayout _layout;
    private readonly SignerPolicy _policy;
    private readonly AgentAccess.Installation.PackageVerifier _verifier;

    public WindowsRoleLauncher(
        AgentAccess.Installation.InstallationLayout layout,
        SignerPolicy policy,
        AgentAccess.Installation.PackageVerifier verifier)
    {
        _layout = layout;
        _policy = policy;
        _verifier = verifier;
    }

    public async Task<string> ResolveRolePathAsync(
        PackageFileRole role,
        CancellationToken cancellationToken = default)
    {
        if (!AllowedRoles.Contains(role))
        {
            throw new InstallationContractException(
                "INSTALLATION_LAUNCH_ROLE_REJECTED",
                "The installed role is not launchable.");
        }
        var active = new AgentAccess.Installation.JsonActiveVersionStore(_layout.ActiveRecordPath).Read()
            ?? throw new InstallationContractException("INSTALLATION_NOT_INSTALLED", "AgentAccess is not installed.");
        var package = await _verifier.VerifyAsync(_layout.VersionRoot(active.ActiveVersion), _policy, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(active.ActivePackageId, package.Manifest.PackageId, StringComparison.Ordinal)
            || !string.Equals(active.ActiveManifestSha256, package.ManifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InstallationContractException(
                "INSTALLATION_ACTIVE_IDENTITY_MISMATCH",
                "The active installed package identity is invalid.");
        }
        var entry = package.Manifest.EntryPoints.SingleOrDefault(value => value.Role == role)
            ?? throw new InstallationContractException("INSTALLATION_ENTRY_POINT_MISSING", "The installed role is unavailable.");
        var path = Path.GetFullPath(Path.Combine(
            package.Root,
            InstallationPathPolicy.NormalizeManifestPath(entry.Path).Replace('/', Path.DirectorySeparatorChar)));
        if (!AgentAccess.Installation.InstallationLayout.IsWithin(path, package.Root) || !File.Exists(path))
        {
            throw new InstallationContractException("INSTALLATION_ENTRY_POINT_MISSING", "The installed role is unavailable.");
        }
        return path;
    }

    public async Task<Process> LaunchAsync(
        PackageFileRole role,
        CancellationToken cancellationToken = default)
    {
        var path = await ResolveRolePathAsync(role, cancellationToken).ConfigureAwait(false);
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = path,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false
        });
        return process ?? throw new InstallationContractException(
            "INSTALLATION_PROCESS_START_FAILED",
            "The verified AgentAccess role could not be started.");
    }

    public async Task<Process> LaunchSetupAsync(
        SetupOperation operation,
        string? bundleRoot = null,
        CancellationToken cancellationToken = default)
    {
        if (operation is not (
                SetupOperation.Repair
                or SetupOperation.Update
                or SetupOperation.Rollback
                or SetupOperation.Uninstall))
        {
            throw new InstallationContractException(
                "INSTALLATION_SETUP_OPERATION_REJECTED",
                "The requested Setup operation is not launchable.");
        }

        var package = operation == SetupOperation.Rollback
            ? await VerifyActivePackageAsync(cancellationToken).ConfigureAwait(false)
            : await VerifyExternalBundleAsync(
                bundleRoot,
                cancellationToken).ConfigureAwait(false);
        if (operation is SetupOperation.Repair or SetupOperation.Uninstall)
        {
            EnsureMatchesActivePackage(package);
        }

        var path = ResolvePackageEntryPoint(package, PackageFileRole.Setup);
        if (operation != SetupOperation.Rollback
            && !AgentAccess.Installation.InstallationExecutionBoundary
                .IsExternalToProductRoot(_layout.ProductRoot, path))
        {
            throw new InstallationContractException(
                "INSTALLATION_MAINTENANCE_EXTERNAL_BUNDLE_REQUIRED",
                "The maintenance bundle must be external to the installed product.");
        }

        var start = new ProcessStartInfo
        {
            FileName = path,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = false
        };
        start.ArgumentList.Add(operation switch
        {
            SetupOperation.Repair => "repair",
            SetupOperation.Update => "update",
            SetupOperation.Rollback => "rollback",
            SetupOperation.Uninstall => "uninstall",
            _ => throw new UnreachableException()
        });
        if (operation is SetupOperation.Repair or SetupOperation.Update)
        {
            start.ArgumentList.Add("--bundle");
            start.ArgumentList.Add(package.Root);
        }

        return Process.Start(start) ?? throw new InstallationContractException(
            "INSTALLATION_PROCESS_START_FAILED",
            "The verified AgentAccess Setup process could not be started.");
    }

    private async Task<AgentAccess.Installation.VerifiedReleasePackage>
        VerifyExternalBundleAsync(
            string? bundleRoot,
            CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(bundleRoot)
            || !Directory.Exists(bundleRoot))
        {
            throw new InstallationContractException(
                "INSTALLATION_BUNDLE_REQUIRED",
                "A local signed AgentAccess bundle is required.");
        }
        return await _verifier.VerifyAsync(
            Path.GetFullPath(bundleRoot),
            _policy,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<AgentAccess.Installation.VerifiedReleasePackage>
        VerifyActivePackageAsync(CancellationToken cancellationToken)
    {
        var active = new AgentAccess.Installation.JsonActiveVersionStore(
            _layout.ActiveRecordPath).Read()
            ?? throw new InstallationContractException(
                "INSTALLATION_NOT_INSTALLED",
                "AgentAccess is not installed.");
        var package = await _verifier.VerifyAsync(
            _layout.VersionRoot(active.ActiveVersion),
            _policy,
            cancellationToken).ConfigureAwait(false);
        EnsureActiveIdentity(active, package);
        return package;
    }

    private void EnsureMatchesActivePackage(
        AgentAccess.Installation.VerifiedReleasePackage package)
    {
        var active = new AgentAccess.Installation.JsonActiveVersionStore(
            _layout.ActiveRecordPath).Read()
            ?? throw new InstallationContractException(
                "INSTALLATION_NOT_INSTALLED",
                "AgentAccess is not installed.");
        EnsureActiveIdentity(active, package);
    }

    private static void EnsureActiveIdentity(
        ActiveVersionRecord active,
        AgentAccess.Installation.VerifiedReleasePackage package)
    {
        if (!string.Equals(
                active.ActiveVersion,
                package.Manifest.ProductVersion,
                StringComparison.Ordinal)
            || !string.Equals(
                active.ActivePackageId,
                package.Manifest.PackageId,
                StringComparison.Ordinal)
            || !string.Equals(
                active.ActiveManifestSha256,
                package.ManifestSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InstallationContractException(
                "INSTALLATION_MAINTENANCE_BUNDLE_IDENTITY_MISMATCH",
                "The maintenance bundle does not match the active package.");
        }
    }

    private static string ResolvePackageEntryPoint(
        AgentAccess.Installation.VerifiedReleasePackage package,
        PackageFileRole role)
    {
        var entry = package.Manifest.EntryPoints.SingleOrDefault(
            value => value.Role == role)
            ?? throw new InstallationContractException(
                "INSTALLATION_ENTRY_POINT_MISSING",
                "The package entry point is unavailable.");
        var path = Path.GetFullPath(Path.Combine(
            package.Root,
            InstallationPathPolicy.NormalizeManifestPath(entry.Path)
                .Replace('/', Path.DirectorySeparatorChar)));
        if (!AgentAccess.Installation.InstallationLayout.IsWithin(
                path,
                package.Root)
            || !File.Exists(path))
        {
            throw new InstallationContractException(
                "INSTALLATION_ENTRY_POINT_MISSING",
                "The package entry point is unavailable.");
        }
        return path;
    }
}
