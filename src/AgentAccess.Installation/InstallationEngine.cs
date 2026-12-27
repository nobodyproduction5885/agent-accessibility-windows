using AgentAccess.Credentials;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public sealed class InstallationEngine
{
    private readonly InstallationLayout _layout;
    private readonly SignerPolicy _signerPolicy;
    private readonly PackageVerifier _verifier;
    private readonly JsonActiveVersionStore _activeStore;
    private readonly IInstallHealthProbe _healthProbe;
    private readonly IShortcutService _shortcuts;
    private readonly IOwnedProcessController _processes;
    private readonly Func<string?> _processPathProvider;

    public InstallationEngine(
        InstallationLayout layout,
        SignerPolicy signerPolicy,
        PackageVerifier verifier,
        JsonActiveVersionStore activeStore,
        IInstallHealthProbe healthProbe,
        IShortcutService shortcuts,
        IOwnedProcessController processes,
        Func<string?>? processPathProvider = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _signerPolicy = signerPolicy ?? throw new ArgumentNullException(nameof(signerPolicy));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _activeStore = activeStore ?? throw new ArgumentNullException(nameof(activeStore));
        _healthProbe = healthProbe ?? throw new ArgumentNullException(nameof(healthProbe));
        _shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _processPathProvider = processPathProvider ?? (() => Environment.ProcessPath);
        InstallationValidators.ValidateSignerPolicy(signerPolicy);
    }

    public Task<SetupResult> InstallAsync(
        string bundleRoot,
        CancellationToken cancellationToken = default) =>
        ActivateBundleAsync(
            SetupOperation.Install,
            bundleRoot,
            requireNewer: false,
            allowSameVersion: false,
            cancellationToken);

    public Task<SetupResult> UpdateAsync(
        string bundleRoot,
        CancellationToken cancellationToken = default) =>
        ActivateBundleAsync(
            SetupOperation.Update,
            bundleRoot,
            requireNewer: true,
            allowSameVersion: false,
            cancellationToken);

    public Task<SetupResult> RepairAsync(
        string bundleRoot,
        CancellationToken cancellationToken = default)
    {
        if (!InstallationExecutionBoundary.IsExternalToProductRoot(
                _layout.ProductRoot,
                _processPathProvider()))
        {
            throw Failure("INSTALLATION_REPAIR_EXTERNAL_SETUP_REQUIRED");
        }
        return ActivateBundleAsync(
            SetupOperation.Repair,
            bundleRoot,
            requireNewer: false,
            allowSameVersion: true,
            cancellationToken);
    }

    public async Task<SetupResult> VerifyAsync(
        CancellationToken cancellationToken = default)
    {
        var active = _activeStore.Read()
            ?? throw Failure("INSTALLATION_NOT_INSTALLED");
        var root = _layout.VersionRoot(active.ActiveVersion);
        var verified = await _verifier.VerifyAsync(
            root,
            _signerPolicy,
            cancellationToken).ConfigureAwait(false);
        EnsureActiveIdentity(active, verified);
        var health = await _healthProbe.ProbeAsync(
            root,
            verified.Manifest,
            cancellationToken).ConfigureAwait(false);
        if (!health.Healthy)
        {
            throw Failure(health.Code);
        }

        return Success(
            SetupOperation.Verify,
            SetupStage.Completed,
            active.ActiveVersion,
            active.RollbackVersion);
    }

    public async Task<SetupResult> RollbackAsync(
        CancellationToken cancellationToken = default)
    {
        using var setupLock = AcquireSetupLock();
        var active = _activeStore.Read()
            ?? throw Failure("INSTALLATION_NOT_INSTALLED");
        if (active.RollbackVersion is null
            || active.RollbackPackageId is null
            || active.RollbackManifestSha256 is null)
        {
            throw Failure("INSTALLATION_ROLLBACK_UNAVAILABLE");
        }

        var root = _layout.VersionRoot(active.RollbackVersion);
        var verified = await _verifier.VerifyAsync(
            root,
            _signerPolicy,
            cancellationToken).ConfigureAwait(false);
        if (!string.Equals(verified.Manifest.PackageId, active.RollbackPackageId, StringComparison.Ordinal)
            || !string.Equals(verified.ManifestSha256, active.RollbackManifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw Failure("INSTALLATION_ROLLBACK_IDENTITY_MISMATCH");
        }

        var activePackage = await _verifier.VerifyAsync(
            _layout.VersionRoot(active.ActiveVersion),
            _signerPolicy,
            cancellationToken).ConfigureAwait(false);
        EnsureActiveIdentity(active, activePackage);
        if (verified.Manifest.CompatibilityVersion
                != activePackage.Manifest.CompatibilityVersion
            || verified.Manifest.StateMigrationVersion
                != activePackage.Manifest.StateMigrationVersion
            || SemanticVersion.Compare(
                verified.Manifest.ProductVersion,
                activePackage.Manifest.MinimumRollbackVersion) < 0)
        {
            throw Failure("INSTALLATION_ROLLBACK_INCOMPATIBLE");
        }

        var health = await _healthProbe.ProbeAsync(
            root,
            verified.Manifest,
            cancellationToken).ConfigureAwait(false);
        if (!health.Healthy)
        {
            throw Failure(health.Code);
        }

        await _processes.StopAllAsync(cancellationToken).ConfigureAwait(false);
        var next = new ActiveVersionRecord(
            AgentAccessInstallationVersion.ActiveRecordSchema,
            AgentAccessInstallationVersion.ProductId,
            active.RollbackVersion,
            active.RollbackPackageId,
            active.RollbackManifestSha256,
            active.ActiveVersion,
            active.ActivePackageId,
            active.ActiveManifestSha256,
            DateTimeOffset.UtcNow,
            checked(active.Generation + 1));
        _activeStore.Write(next, active.Generation);
        await CleanupObsoleteVersionsAsync(next, cancellationToken)
            .ConfigureAwait(false);
        return Success(
            SetupOperation.Rollback,
            SetupStage.Completed,
            next.ActiveVersion,
            next.RollbackVersion);
    }

    public async Task<SetupResult> UninstallAsync(
        CancellationToken cancellationToken = default)
    {
        if (!InstallationExecutionBoundary.IsExternalToProductRoot(
                _layout.ProductRoot,
                _processPathProvider()))
        {
            throw Failure("INSTALLATION_UNINSTALL_EXTERNAL_SETUP_REQUIRED");
        }
        using var setupLock = AcquireSetupLock();
        var active = _activeStore.Read();
        await _processes.StopAllAsync(cancellationToken).ConfigureAwait(false);
        await _shortcuts.RemoveAsync(cancellationToken).ConfigureAwait(false);
        if (Directory.Exists(_layout.VersionsRoot))
        {
            InstallationFileSafety.DeleteTreeSafe(
                _layout.VersionsRoot,
                _layout.ProductRoot);
        }
        if (Directory.Exists(_layout.StagingRoot))
        {
            InstallationFileSafety.DeleteTreeSafe(
                _layout.StagingRoot,
                _layout.ProductRoot);
        }
        if (active is not null)
        {
            _activeStore.Delete(active.Generation);
        }

        setupLock.Dispose();
        if (Directory.Exists(_layout.ProductRoot))
        {
            InstallationFileSafety.DeleteTreeSafe(
                _layout.ProductRoot,
                _layout.ProductRoot);
        }

        return Success(
            SetupOperation.Uninstall,
            SetupStage.Completed,
            activeVersion: null,
            rollbackVersion: null);
    }

    public async Task<SetupResult> PurgeUserDataAsync(
        bool confirmed,
        IEnumerable<string> credentialTargets,
        ICredentialVault credentialVault,
        CancellationToken cancellationToken = default)
    {
        if (!confirmed)
        {
            throw Failure("INSTALLATION_PURGE_CONFIRMATION_REQUIRED");
        }
        ArgumentNullException.ThrowIfNull(credentialTargets);
        ArgumentNullException.ThrowIfNull(credentialVault);
        var removeTemporaryProductRoot = !Directory.Exists(_layout.ProductRoot);
        using (var setupLock = AcquireSetupLock(
            deleteOnClose: removeTemporaryProductRoot))
        {
            await _processes.StopAllAsync(cancellationToken).ConfigureAwait(false);
            foreach (var target in credentialTargets.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    _ = AgentAccessCredentialTargetPolicy.ClientIdFromTarget(target);
                }
                catch (AgentAccessCredentialException)
                {
                    throw Failure("INSTALLATION_CREDENTIAL_TARGET_INVALID");
                }
                await credentialVault.DeleteAsync(target, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (Directory.Exists(_layout.StateRoot))
            {
                InstallationFileSafety.DeleteTreeSafe(
                    _layout.StateRoot,
                    _layout.StateRoot);
            }
        }
        if (removeTemporaryProductRoot
            && Directory.Exists(_layout.ProductRoot))
        {
            try
            {
                Directory.Delete(_layout.ProductRoot, recursive: false);
            }
            catch (IOException) when (Directory.EnumerateFileSystemEntries(
                _layout.ProductRoot).Any())
            {
                // A concurrent setup acquired the lock after purge completed.
                // Its owned product root must not be removed.
            }
        }

        return Success(
            SetupOperation.PurgeUserData,
            SetupStage.Completed,
            activeVersion: null,
            rollbackVersion: null);
    }

    private async Task<SetupResult> ActivateBundleAsync(
        SetupOperation operation,
        string bundleRoot,
        bool requireNewer,
        bool allowSameVersion,
        CancellationToken cancellationToken)
    {
        using var setupLock = AcquireSetupLock();
        var verified = await _verifier.VerifyAsync(
            bundleRoot,
            _signerPolicy,
            cancellationToken).ConfigureAwait(false);
        var current = _activeStore.Read();
        if (operation == SetupOperation.Install && current is not null)
        {
            throw Failure("INSTALLATION_ALREADY_INSTALLED");
        }
        if (operation is SetupOperation.Update or SetupOperation.Repair
            && current is null)
        {
            throw Failure("INSTALLATION_NOT_INSTALLED");
        }
        if (operation == SetupOperation.Repair
            && current is not null
            && (!string.Equals(
                    current.ActiveVersion,
                    verified.Manifest.ProductVersion,
                    StringComparison.Ordinal)
                || !string.Equals(
                    current.ActivePackageId,
                    verified.Manifest.PackageId,
                    StringComparison.Ordinal)
                || !string.Equals(
                    current.ActiveManifestSha256,
                    verified.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase)))
        {
            throw Failure("INSTALLATION_REPAIR_IDENTITY_MISMATCH");
        }
        if (operation == SetupOperation.Update && current is not null)
        {
            var currentPackage = await _verifier.VerifyAsync(
                _layout.VersionRoot(current.ActiveVersion),
                _signerPolicy,
                cancellationToken).ConfigureAwait(false);
            EnsureActiveIdentity(current, currentPackage);
            if (verified.Manifest.CompatibilityVersion
                    != currentPackage.Manifest.CompatibilityVersion
                || verified.Manifest.StateMigrationVersion
                    != currentPackage.Manifest.StateMigrationVersion
                || SemanticVersion.Compare(
                    currentPackage.Manifest.ProductVersion,
                    verified.Manifest.MinimumRollbackVersion) < 0)
            {
                throw Failure("INSTALLATION_UPDATE_INCOMPATIBLE");
            }
        }
        ValidateVersionTransition(
            current?.ActiveVersion,
            verified.Manifest.ProductVersion,
            requireNewer,
            allowSameVersion);
        Directory.CreateDirectory(_layout.ProductRoot);
        Directory.CreateDirectory(_layout.VersionsRoot);
        Directory.CreateDirectory(_layout.StagingRoot);
        var transactionId = Guid.NewGuid().ToString("N");
        var stage = _layout.StageRoot(verified.Manifest.PackageId, transactionId);
        Directory.CreateDirectory(stage);
        try
        {
            await CopyVerifiedPackageAsync(
                verified,
                stage,
                cancellationToken).ConfigureAwait(false);
            var staged = await _verifier.VerifyAsync(
                stage,
                _signerPolicy,
                cancellationToken).ConfigureAwait(false);
            var health = await _healthProbe.ProbeAsync(
                stage,
                staged.Manifest,
                cancellationToken).ConfigureAwait(false);
            if (!health.Healthy)
            {
                throw Failure(health.Code);
            }

            var destination = _layout.VersionRoot(staged.Manifest.ProductVersion);
            await _processes.StopAllAsync(cancellationToken).ConfigureAwait(false);
            if (Directory.Exists(destination))
            {
                if (!allowSameVersion)
                {
                    throw Failure("INSTALLATION_VERSION_ALREADY_PRESENT");
                }

                var recovery = Path.Combine(
                    _layout.RecoveryRoot,
                    $"{staged.Manifest.ProductVersion}.{transactionId}");
                Directory.CreateDirectory(_layout.RecoveryRoot);
                Directory.Move(destination, recovery);
                try
                {
                    Directory.Move(stage, destination);
                }
                catch
                {
                    Directory.Move(recovery, destination);
                    throw;
                }
                InstallationFileSafety.DeleteTreeSafe(recovery, _layout.RecoveryRoot);
            }
            else
            {
                Directory.Move(stage, destination);
            }

            var generation = current?.Generation ?? 0;
            var rollbackVersion = operation == SetupOperation.Repair
                ? current?.RollbackVersion
                : current?.ActiveVersion;
            var rollbackPackageId = operation == SetupOperation.Repair
                ? current?.RollbackPackageId
                : current?.ActivePackageId;
            var rollbackManifestSha256 = operation == SetupOperation.Repair
                ? current?.RollbackManifestSha256
                : current?.ActiveManifestSha256;
            var next = new ActiveVersionRecord(
                AgentAccessInstallationVersion.ActiveRecordSchema,
                AgentAccessInstallationVersion.ProductId,
                staged.Manifest.ProductVersion,
                staged.Manifest.PackageId,
                staged.ManifestSha256,
                rollbackVersion,
                rollbackPackageId,
                rollbackManifestSha256,
                DateTimeOffset.UtcNow,
                checked(generation + 1));
            _activeStore.Write(next, generation);
            var bootstrap = ResolveEntryPoint(
                destination,
                staged.Manifest,
                PackageFileRole.Bootstrap);
            try
            {
                await _shortcuts.CreateAsync(bootstrap, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await RecoverShortcutActivationFailureAsync(
                    current,
                    next,
                    destination).ConfigureAwait(false);
                throw new InstallationContractException(
                    "INSTALLATION_SHORTCUT_ACTIVATION_FAILED",
                    "The prior active installation was restored after shortcut activation failed.",
                    ex);
            }
            await CleanupObsoleteVersionsAsync(next, cancellationToken)
                .ConfigureAwait(false);
            CleanupStaging();
            return Success(
                operation,
                SetupStage.Completed,
                next.ActiveVersion,
                next.RollbackVersion);
        }
        catch
        {
            try
            {
                InstallationFileSafety.DeleteTreeSafe(stage, _layout.StagingRoot);
            }
            catch
            {
                // Preserve the original fail-closed failure.
            }
            throw;
        }
    }

    private static async Task CopyVerifiedPackageAsync(
        VerifiedReleasePackage package,
        string stageRoot,
        CancellationToken cancellationToken)
    {
        foreach (var file in package.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = InstallationFileSafety.ResolveManifestPath(
                stageRoot,
                file.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file.Value, destination, overwrite: false);
        }

        foreach (var metadata in new[]
        {
            PackageVerifier.ManifestFileName,
            PackageVerifier.SignatureFileName
        })
        {
            var source = Path.Combine(package.Root, metadata);
            var destination = Path.Combine(stageRoot, metadata);
            File.Copy(source, destination, overwrite: false);
        }

        await Task.CompletedTask;
    }

    private FileStream AcquireSetupLock(bool deleteOnClose = false)
    {
        Directory.CreateDirectory(_layout.ProductRoot);
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            try
            {
                return new FileStream(
                    _layout.SetupLockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.WriteThrough
                        | (deleteOnClose
                            ? FileOptions.DeleteOnClose
                            : FileOptions.None));
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InstallationContractException(
                    "INSTALLATION_SETUP_LOCK_FAILED",
                    "Another setup operation is active or the lock is unavailable.",
                    ex);
            }
        }
    }

    private void CleanupStaging()
    {
        if (!Directory.Exists(_layout.StagingRoot))
        {
            return;
        }
        foreach (var directory in Directory.EnumerateDirectories(_layout.StagingRoot))
        {
            InstallationFileSafety.DeleteTreeSafe(directory, _layout.StagingRoot);
        }
    }

    private async Task CleanupObsoleteVersionsAsync(
        ActiveVersionRecord active,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_layout.VersionsRoot))
        {
            return;
        }
        InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
            _layout.VersionsRoot,
            _layout.ProductRoot,
            requireExists: true);
        foreach (var directory in Directory.EnumerateDirectories(
            _layout.VersionsRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            InstallationFileSafety.EnsureDirectoryWithoutReparsePoints(
                directory,
                _layout.VersionsRoot,
                requireExists: true);
            var version = Path.GetFileName(directory);
            if (!InstallationValidators.IsVersion(version))
            {
                throw Failure("INSTALLATION_VERSION_DIRECTORY_INVALID");
            }
            if (string.Equals(
                    version,
                    active.ActiveVersion,
                    StringComparison.Ordinal)
                || string.Equals(
                    version,
                    active.RollbackVersion,
                    StringComparison.Ordinal))
            {
                continue;
            }

            var package = await _verifier.VerifyAsync(
                directory,
                _signerPolicy,
                cancellationToken).ConfigureAwait(false);
            if (!string.Equals(
                    package.Manifest.ProductVersion,
                    version,
                    StringComparison.Ordinal))
            {
                throw Failure("INSTALLATION_VERSION_DIRECTORY_IDENTITY_MISMATCH");
            }
            InstallationFileSafety.DeleteTreeSafe(
                directory,
                _layout.VersionsRoot);
        }
    }

    private async Task RecoverShortcutActivationFailureAsync(
        ActiveVersionRecord? previous,
        ActiveVersionRecord attempted,
        string attemptedVersionRoot)
    {
        Exception? recoveryFailure = null;
        ActiveVersionRecord? restored = null;
        try
        {
            if (previous is null)
            {
                _activeStore.Delete(attempted.Generation);
            }
            else
            {
                restored = previous with
                {
                    ActivatedAtUtc = DateTimeOffset.UtcNow,
                    Generation = checked(attempted.Generation + 1)
                };
                _activeStore.Write(restored, attempted.Generation);
            }
        }
        catch (Exception ex)
        {
            recoveryFailure = ex;
        }

        try
        {
            if (previous is null)
            {
                await _shortcuts.RemoveAsync(CancellationToken.None)
                    .ConfigureAwait(false);
            }
            else
            {
                var previousPackage = await _verifier.VerifyAsync(
                    _layout.VersionRoot(previous.ActiveVersion),
                    _signerPolicy,
                    CancellationToken.None).ConfigureAwait(false);
                EnsureActiveIdentity(previous, previousPackage);
                var previousBootstrap = ResolveEntryPoint(
                    previousPackage.Root,
                    previousPackage.Manifest,
                    PackageFileRole.Bootstrap);
                await _shortcuts.CreateAsync(
                    previousBootstrap,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            recoveryFailure ??= ex;
        }

        try
        {
            if (restored is not null)
            {
                await CleanupObsoleteVersionsAsync(
                    restored,
                    CancellationToken.None).ConfigureAwait(false);
            }
            else if (Directory.Exists(attemptedVersionRoot))
            {
                InstallationFileSafety.DeleteTreeSafe(
                    attemptedVersionRoot,
                    _layout.VersionsRoot);
            }
        }
        catch (Exception ex)
        {
            recoveryFailure ??= ex;
        }

        if (recoveryFailure is not null)
        {
            throw new InstallationContractException(
                "INSTALLATION_ACTIVATION_RECOVERY_FAILED",
                "Shortcut activation recovery did not complete.",
                recoveryFailure);
        }
    }

    private static string ResolveEntryPoint(
        string versionRoot,
        ReleaseManifest manifest,
        PackageFileRole role)
    {
        var entry = manifest.EntryPoints.SingleOrDefault(value => value.Role == role)
            ?? throw Failure("INSTALLATION_ENTRY_POINT_MISSING");
        return InstallationFileSafety.ResolveManifestPath(versionRoot, entry.Path);
    }

    private static void EnsureActiveIdentity(
        ActiveVersionRecord active,
        VerifiedReleasePackage package)
    {
        if (!string.Equals(active.ActiveVersion, package.Manifest.ProductVersion, StringComparison.Ordinal)
            || !string.Equals(active.ActivePackageId, package.Manifest.PackageId, StringComparison.Ordinal)
            || !string.Equals(active.ActiveManifestSha256, package.ManifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw Failure("INSTALLATION_ACTIVE_IDENTITY_MISMATCH");
        }
    }

    private static void ValidateVersionTransition(
        string? current,
        string candidate,
        bool requireNewer,
        bool allowSameVersion)
    {
        if (current is null)
        {
            return;
        }
        var comparison = SemanticVersion.Compare(candidate, current);
        if (requireNewer && comparison <= 0
            || !allowSameVersion && comparison == 0
            || comparison < 0)
        {
            throw Failure("INSTALLATION_VERSION_TRANSITION_REJECTED");
        }
    }

    private static SetupResult Success(
        SetupOperation operation,
        SetupStage stage,
        string? activeVersion,
        string? rollbackVersion) =>
        new(
            operation,
            true,
            stage,
            "INSTALLATION_OK",
            "The AgentAccess setup operation completed.",
            activeVersion,
            rollbackVersion);

    private static InstallationContractException Failure(string code) =>
        new(code, "The AgentAccess setup operation failed closed.");
}

internal static class SemanticVersion
{
    public static int Compare(string left, string right)
    {
        var l = Parse(left);
        var r = Parse(right);
        var comparison = CompareNumericIdentifier(l.Major, r.Major);
        if (comparison != 0) return comparison;
        comparison = CompareNumericIdentifier(l.Minor, r.Minor);
        if (comparison != 0) return comparison;
        comparison = CompareNumericIdentifier(l.Patch, r.Patch);
        if (comparison != 0) return comparison;
        if (l.PreRelease is null && r.PreRelease is not null) return 1;
        if (l.PreRelease is not null && r.PreRelease is null) return -1;
        if (l.PreRelease is null) return 0;
        return ComparePrereleaseIdentifiers(l.PreRelease, r.PreRelease!);
    }

    private static int ComparePrereleaseIdentifiers(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right)
    {
        for (var index = 0; index < Math.Min(left.Count, right.Count); index++)
        {
            var comparison = ComparePrereleaseIdentifier(left[index], right[index]);
            if (comparison != 0)
            {
                return comparison;
            }
        }
        return left.Count.CompareTo(right.Count);
    }

    private static int ComparePrereleaseIdentifier(string left, string right)
    {
        var leftIsNumeric = left.All(char.IsAsciiDigit);
        var rightIsNumeric = right.All(char.IsAsciiDigit);
        if (leftIsNumeric && rightIsNumeric)
        {
            return CompareNumericIdentifier(left, right);
        }
        if (leftIsNumeric != rightIsNumeric)
        {
            return leftIsNumeric ? -1 : 1;
        }
        return string.Compare(left, right, StringComparison.Ordinal);
    }

    private static int CompareNumericIdentifier(string left, string right)
    {
        var normalizedLeft = left.TrimStart('0');
        var normalizedRight = right.TrimStart('0');
        if (normalizedLeft.Length == 0) normalizedLeft = "0";
        if (normalizedRight.Length == 0) normalizedRight = "0";
        var comparison = normalizedLeft.Length.CompareTo(normalizedRight.Length);
        return comparison != 0
            ? comparison
            : string.Compare(normalizedLeft, normalizedRight, StringComparison.Ordinal);
    }

    private static ParsedVersion Parse(string value)
    {
        if (!InstallationValidators.IsVersion(value))
        {
            throw new InstallationContractException(
                "INSTALLATION_VERSION_INVALID",
                "The product version is invalid.");
        }
        var parts = value.Split('-', 2);
        var numbers = parts[0].Split('.');
        var prerelease = parts.Length == 2
            ? parts[1].Split('.')
            : null;
        if (prerelease?.Any(string.IsNullOrEmpty) == true)
        {
            throw new InstallationContractException(
                "INSTALLATION_VERSION_INVALID",
                "The product version is invalid.");
        }
        return new ParsedVersion(
            numbers[0],
            numbers[1],
            numbers[2],
            prerelease);
    }

    private sealed record ParsedVersion(
        string Major,
        string Minor,
        string Patch,
        IReadOnlyList<string>? PreRelease);
}
