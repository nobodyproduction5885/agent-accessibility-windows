using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public static class ControlCenterCommandCatalog
{
    private static readonly IReadOnlyList<ControlCenterCommandDescriptor> Items =
    [
        new(ControlCenterCommand.RefreshHealth, "Refresh health", false, false, false),
        new(ControlCenterCommand.StartRuntime, "Start AgentAccess", false, false, true),
        new(ControlCenterCommand.StopRuntime, "Stop AgentAccess", true, false, true),
        new(ControlCenterCommand.RestartRuntime, "Restart AgentAccess", true, false, true),
        new(ControlCenterCommand.OpenAgentView, "Open Agent View", false, false, false),
        new(ControlCenterCommand.OpenApprovalDesk, "Open Approval Desk", false, false, false),
        new(ControlCenterCommand.EnrollClient, "Enroll local client", true, false, true),
        new(ControlCenterCommand.RotateClientSecret, "Rotate local client", true, false, true),
        new(ControlCenterCommand.RevokeClient, "Revoke local client", true, false, true),
        new(ControlCenterCommand.CopyMcpConfiguration, "Copy MCP configuration", false, false, false),
        new(ControlCenterCommand.VerifyInstallation, "Verify installation", false, false, false),
        new(ControlCenterCommand.RepairInstallation, "Repair installation", true, true, true),
        new(ControlCenterCommand.StageLocalUpdate, "Install local signed update", true, true, true),
        new(ControlCenterCommand.Rollback, "Roll back", true, false, true),
        new(ControlCenterCommand.Uninstall, "Uninstall AgentAccess", true, true, true),
        new(ControlCenterCommand.ExportDiagnostics, "Export diagnostics", false, false, false)
    ];

    public static IReadOnlyList<ControlCenterCommandDescriptor> All => Items;

    public static ControlCenterCommandDescriptor Get(ControlCenterCommand command) =>
        Items.SingleOrDefault(item => item.Command == command)
        ?? throw new InstallationContractException(
            "INSTALLATION_CONTROL_COMMAND_INVALID",
            "The Control Center command is not registered.");

    public static void ValidateExactInventory()
    {
        var defined = Enum.GetValues<ControlCenterCommand>();
        if (Items.Count != defined.Length
            || Items.Select(item => item.Command).Distinct().Count() != defined.Length
            || defined.Any(value => Items.All(item => item.Command != value)))
        {
            throw new InstallationContractException(
                "INSTALLATION_CONTROL_INVENTORY_INVALID",
                "The Control Center command inventory is inconsistent.");
        }
    }
}
