using System.Reflection;
using System.Text.Json;
using AgentAccess.Credentials;
using AgentAccess.Credentials.Windows;
using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;
using AgentAccess.Installation.Windows;

try
{
    var command = SetupCommand.Parse(args);
    var layout = WindowsInstallationRoots.CurrentUser();
    var assembly = Assembly.GetExecutingAssembly();
    var embeddedPolicy = WindowsSignerPolicyProvider.LoadEmbedded(assembly);
    var trustRoot = Path.Combine(layout.StateRoot, "release-trust");
    var trustStore = new JsonReleaseTrustStore(trustRoot);
    var allowTrustStateInitialization =
        command.Operation == SetupOperation.Install
        && embeddedPolicy.Profile == SigningProfile.Production
        && !trustStore.IsEstablished;
    if (allowTrustStateInitialization)
    {
        ReleaseTrustInitializationPolicy.EnsureFreshInstallInitialization(
            layout,
            trustRoot);
    }

    var verification = WindowsReleaseTrustProvider.CreatePackageServices(
        assembly,
        layout,
        allowTrustStateInitialization);
    var policy = verification.Policy;
    var verifier = verification.Verifier;
    var engine = new InstallationEngine(
        layout,
        policy,
        verifier,
        new JsonActiveVersionStore(layout.ActiveRecordPath),
        new WindowsInstallHealthProbe(),
        new WindowsShortcutService(),
        new WindowsOwnedProcessController(layout.ProductRoot));

    SetupResult result = command.Operation switch
    {
        SetupOperation.Install => await engine.InstallAsync(command.RequireBundle()),
        SetupOperation.Verify => await engine.VerifyAsync(),
        SetupOperation.Repair => await engine.RepairAsync(command.RequireBundle()),
        SetupOperation.Update => await engine.UpdateAsync(command.RequireBundle()),
        SetupOperation.Rollback => await engine.RollbackAsync(),
        SetupOperation.Uninstall => await engine.UninstallAsync(),
        SetupOperation.PurgeUserData => await engine.PurgeUserDataAsync(
            command.ConfirmPurge,
            command.CredentialTargets,
            new WindowsCredentialVault()),
        _ => throw new InstallationContractException(
            "INSTALLATION_OPERATION_UNSUPPORTED",
            "The setup operation is unsupported.")
    };
    Console.WriteLine(JsonSerializer.Serialize(
        result,
        InstallationJson.CreateOptions(writeIndented: true)));
    return result.Succeeded ? 0 : 1;
}
catch (InstallationContractException ex)
{
    Console.Error.WriteLine(ex.ErrorCode);
    return 2;
}
catch
{
    Console.Error.WriteLine("INSTALLATION_UNEXPECTED_FAILURE");
    return 3;
}

internal sealed record SetupCommand(
    SetupOperation Operation,
    string? BundlePath,
    bool ConfirmPurge,
    IReadOnlyList<string> CredentialTargets)
{
    public string RequireBundle() =>
        BundlePath ?? throw new InstallationContractException(
            "INSTALLATION_BUNDLE_REQUIRED",
            "This setup operation requires a local signed bundle.");

    public static SetupCommand Parse(string[] arguments)
    {
        if (arguments.Length < 1)
        {
            throw Invalid();
        }
        var operation = arguments[0] switch
        {
            "install" => SetupOperation.Install,
            "verify" => SetupOperation.Verify,
            "repair" => SetupOperation.Repair,
            "update" => SetupOperation.Update,
            "rollback" => SetupOperation.Rollback,
            "uninstall" => SetupOperation.Uninstall,
            "purge-user-data" => SetupOperation.PurgeUserData,
            _ => throw Invalid()
        };
        string? bundle = null;
        var confirmPurge = false;
        var targets = new List<string>();
        for (var index = 1; index < arguments.Length; index++)
        {
            switch (arguments[index])
            {
                case "--bundle" when index + 1 < arguments.Length:
                    bundle = Path.GetFullPath(arguments[++index]);
                    break;
                case "--confirm-purge":
                    confirmPurge = true;
                    break;
                case "--credential-target" when index + 1 < arguments.Length:
                    var target = arguments[++index];
                    try
                    {
                        _ = AgentAccessCredentialTargetPolicy.ClientIdFromTarget(target);
                    }
                    catch (AgentAccessCredentialException)
                    {
                        throw Invalid();
                    }
                    targets.Add(target);
                    break;
                default:
                    throw Invalid();
            }
        }
        if (operation is SetupOperation.Install or SetupOperation.Repair or SetupOperation.Update
            && bundle is null
            || operation is not (SetupOperation.Install or SetupOperation.Repair or SetupOperation.Update)
                && bundle is not null
            || operation != SetupOperation.PurgeUserData
                && (confirmPurge || targets.Count != 0))
        {
            throw Invalid();
        }
        return new SetupCommand(operation, bundle, confirmPurge, targets);
    }

    private static InstallationContractException Invalid() =>
        new(
            "INSTALLATION_ARGUMENTS_INVALID",
            "The setup command line is outside the fixed operation contract.");
}
