using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using AgentAccess.Credentials;
using AgentAccess.Credentials.Windows;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;
using AgentAccess.Installation.Windows;
using AgentAccess.Onboarding;

namespace AgentAccess.ControlCenter;

internal sealed class ControlCenterCoordinator
{
    private readonly InstallationLayout _layout;
    private readonly InstallationEngine _engine;
    private readonly WindowsRoleLauncher _launcher;
    private readonly WindowsOwnedProcessController _processes;
    private readonly AgentAccessOnboardingService _onboarding;
    private readonly AgentAccessInstalledMcpConfigurationStore
        _configurationStore;
    private readonly CredentialDescriptorStore _descriptorStore;

    public ControlCenterCoordinator()
    {
        _layout = WindowsInstallationRoots.CurrentUser();
        var verification = WindowsReleaseTrustProvider.CreatePackageServices(
            Assembly.GetExecutingAssembly(),
            _layout);
        var policy = verification.Policy;
        var verifier = verification.Verifier;
        _processes = new WindowsOwnedProcessController(_layout.ProductRoot);
        _engine = new InstallationEngine(
            _layout,
            policy,
            verifier,
            new JsonActiveVersionStore(_layout.ActiveRecordPath),
            new WindowsInstallHealthProbe(),
            new WindowsShortcutService(),
            _processes);
        _launcher = new WindowsRoleLauncher(_layout, policy, verifier);
        var authorizationPath = Path.Combine(_layout.StateRoot, "authorization", "authorization.json");
        var vault = new WindowsCredentialVault();
        _configurationStore = new AgentAccessInstalledMcpConfigurationStore(
            _layout.StateRoot);
        _onboarding = new AgentAccessOnboardingService(
            new ControlCenterEnrollmentAuthorityAdapter(authorizationPath),
            vault,
            _configurationStore);
        _descriptorStore = new CredentialDescriptorStore(
            Path.Combine(_layout.StateRoot, "configuration", "installed-clients.json"));
    }

    public async Task<string> RefreshAsync()
    {
        var result = await _engine.VerifyAsync().ConfigureAwait(false);
        return $"Installation verified. Active version: {result.ActiveVersion}.";
    }

    public CredentialDescriptor? GetInstalledClient()
    {
        IReadOnlyList<CredentialDescriptor> descriptors;
        try
        {
            descriptors = _descriptorStore.List();
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or JsonException)
        {
            throw InvalidClientState(ex);
        }

        if (descriptors.Count > 1)
        {
            throw InvalidClientState();
        }

        var descriptor = descriptors.SingleOrDefault();
        if (descriptor is not null
            && !string.Equals(
                descriptor.Target,
                AgentAccessCredentialTargetPolicy.TargetForClient(
                    descriptor.ClientId),
                StringComparison.Ordinal))
        {
            throw ClientNotEnrolled();
        }

        return descriptor;
    }

    public async Task<string> StartRuntimeAsync()
    {
        _ = await _launcher.LaunchAsync(PackageFileRole.SecureHost).ConfigureAwait(false);
        return "AgentAccess runtime start requested.";
    }

    public async Task<string> StopRuntimeAsync(bool confirmed = false)
    {
        RequireConfirmation(ControlCenterCommand.StopRuntime, confirmed);
        await _processes.StopAllAsync().ConfigureAwait(false);
        return "Owned AgentAccess processes stopped.";
    }

    public async Task<string> RestartRuntimeAsync(bool confirmed = false)
    {
        RequireConfirmation(ControlCenterCommand.RestartRuntime, confirmed);
        await _processes.StopAllAsync().ConfigureAwait(false);
        _ = await _launcher.LaunchAsync(PackageFileRole.SecureHost).ConfigureAwait(false);
        return "AgentAccess runtime restart requested.";
    }

    public async Task<string> OpenAsync(PackageFileRole role)
    {
        _ = await _launcher.LaunchAsync(role).ConfigureAwait(false);
        return $"{role} launch requested.";
    }

    public async Task<CredentialDescriptor> EnrollAsync(
        string displayName,
        bool confirmed = false)
    {
        RequireConfirmation(ControlCenterCommand.EnrollClient, confirmed);
        if (GetInstalledClient() is not null)
        {
            throw new InstallationContractException(
                "CONTROL_CENTER_CLIENT_ALREADY_ENROLLED",
                "Revoke the existing installed MCP client before enrolling another one.");
        }

        var mcp = await _launcher.ResolveRolePathAsync(PackageFileRole.McpAdapter).ConfigureAwait(false);
        var hash = await Sha256Async(mcp).ConfigureAwait(false);
        var bootstrap = Path.Combine(
            _layout.BootstrapRoot,
            "AgentAccess.Bootstrap.exe");
        var enrollment = await _onboarding.EnrollAsync(
            new AgentAccessOnboardingRequest(
                displayName,
                AgentAccessOnboardingProfile.Observer,
                mcp,
                hash,
                bootstrap,
                "agentaccess-external-v1",
                EnableActions: false)).ConfigureAwait(false);
        var descriptor = new CredentialDescriptor(
            enrollment.CredentialTarget,
            enrollment.ClientId,
            "Installed AgentAccess MCP client",
            DateTimeOffset.UtcNow);
        _descriptorStore.Upsert(descriptor);
        return descriptor;
    }

    public async Task RotateAsync(string target, bool confirmed = false)
    {
        RequireConfirmation(ControlCenterCommand.RotateClientSecret, confirmed);
        var descriptor = RequireDescriptor(target);
        await _onboarding.RotateAsync(descriptor.ClientId).ConfigureAwait(false);
        _descriptorStore.Upsert(descriptor with { RotatedAtUtc = DateTimeOffset.UtcNow });
    }

    public async Task RevokeAsync(string target, bool confirmed = false)
    {
        RequireConfirmation(ControlCenterCommand.RevokeClient, confirmed);
        var descriptor = RequireDescriptor(target);
        await _onboarding.DeleteAsync(
            descriptor.ClientId,
            deleteProtectedCredential: true).ConfigureAwait(false);
        _descriptorStore.Remove(target);
    }

    public async Task<string> CreateMcpConfigurationAsync(string target)
    {
        var descriptor = RequireDescriptor(target);
        InstalledMcpConfiguration configuration;
        try
        {
            configuration = await _configurationStore.ReadAsync(
                descriptor.ClientId).ConfigureAwait(false);
        }
        catch (InstallationContractException ex)
            when (ex.ErrorCode == "INSTALLATION_PATH_MISSING")
        {
            throw ClientNotEnrolled(ex);
        }
        catch (AgentAccessOnboardingException ex)
            when (ex.ErrorCode is "ONBOARDING_CONFIGURATION_CLIENT_MISMATCH"
                or "ONBOARDING_CONFIGURATION_INVALID")
        {
            throw ClientNotEnrolled(ex);
        }

        if (!string.Equals(
                configuration.CredentialTarget,
                descriptor.Target,
                StringComparison.Ordinal))
        {
            throw ClientNotEnrolled();
        }

        return McpInstalledConfigurationBuilder.Serialize(configuration);
    }

    public async Task<string> VerifyAsync() =>
        (await _engine.VerifyAsync().ConfigureAwait(false)).Message;

    public async Task<string> RepairAsync(
        string localBundlePath,
        bool confirmed = false)
    {
        RequireConfirmation(
            ControlCenterCommand.RepairInstallation,
            confirmed);
        _ = await _launcher.LaunchSetupAsync(
            SetupOperation.Repair,
            RequireBundle(localBundlePath)).ConfigureAwait(false);
        return "Verified external repair requested; Control Center will close.";
    }

    public async Task<string> UpdateAsync(
        string localBundlePath,
        bool confirmed = false)
    {
        RequireConfirmation(
            ControlCenterCommand.StageLocalUpdate,
            confirmed);
        _ = await _launcher.LaunchSetupAsync(
            SetupOperation.Update,
            RequireBundle(localBundlePath)).ConfigureAwait(false);
        return "Verified local update requested; Control Center will close.";
    }

    public async Task<string> RollbackAsync(bool confirmed = false)
    {
        RequireConfirmation(ControlCenterCommand.Rollback, confirmed);
        _ = await _launcher.LaunchSetupAsync(
            SetupOperation.Rollback).ConfigureAwait(false);
        return "Verified rollback requested; Control Center will close.";
    }

    public async Task<string> UninstallAsync(
        string localBundlePath,
        bool confirmed = false)
    {
        RequireConfirmation(ControlCenterCommand.Uninstall, confirmed);
        _ = await _launcher.LaunchSetupAsync(
            SetupOperation.Uninstall,
            RequireBundle(localBundlePath)).ConfigureAwait(false);
        return "Verified external uninstall requested; Control Center will close.";
    }

    public string DiagnosticsJson()
    {
        ActiveVersionRecord? active = null;
        string state;
        try
        {
            active = new JsonActiveVersionStore(_layout.ActiveRecordPath).Read();
            state = active is null ? "notInstalled" : "installed";
        }
        catch
        {
            state = "faulted";
        }
        return JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            product = "AgentAccess",
            installationState = state,
            activeVersion = active?.ActiveVersion,
            rollbackAvailable = active?.RollbackVersion is not null,
            enrolledClientCount = GetInstalledClient() is null ? 0 : 1,
            actionsEnabledByGeneratedMcpConfig = false,
            generatedAtUtc = DateTimeOffset.UtcNow
        }, InstallationJson.CreateOptions(writeIndented: true)) + Environment.NewLine;
    }

    private CredentialDescriptor RequireDescriptor(string target)
    {
        var descriptor = GetInstalledClient();
        if (descriptor is null
            || !string.Equals(descriptor.Target, target, StringComparison.Ordinal))
        {
            throw ClientNotEnrolled();
        }

        return descriptor;
    }

    private static InstallationContractException ClientNotEnrolled(
        Exception? innerException = null) =>
        innerException is null
            ? new InstallationContractException(
                "CONTROL_CENTER_CLIENT_NOT_ENROLLED",
                "The installed MCP client is not enrolled.")
            : new InstallationContractException(
                "CONTROL_CENTER_CLIENT_NOT_ENROLLED",
                "The installed MCP client is not enrolled.",
                innerException);

    private static InstallationContractException InvalidClientState(
        Exception? innerException = null) =>
        innerException is null
            ? new InstallationContractException(
                "CONTROL_CENTER_CLIENT_STATE_INVALID",
                "Control Center supports exactly one valid installed MCP client.")
            : new InstallationContractException(
                "CONTROL_CENTER_CLIENT_STATE_INVALID",
                "Control Center supports exactly one valid installed MCP client.",
                innerException);

    private static string RequireBundle(string localBundlePath)
    {
        if (string.IsNullOrWhiteSpace(localBundlePath)
            || !Directory.Exists(localBundlePath))
        {
            throw new InvalidOperationException("Select a local signed AgentAccess bundle directory.");
        }
        return Path.GetFullPath(localBundlePath);
    }

    private static void RequireConfirmation(
        ControlCenterCommand command,
        bool confirmed)
    {
        var descriptor = ControlCenterCommandCatalog.Get(command);
        if (descriptor.RequiresConfirmation && !confirmed)
        {
            throw new InstallationContractException(
                "CONTROL_CENTER_CONFIRMATION_REQUIRED",
                "The fixed Control Center operation requires explicit confirmation.");
        }
    }

    private static async Task<string> Sha256Async(string path)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
