using AgentAccess.Installation;
using AgentAccess.Installation.Contracts;

internal static class ControlCatalogTests
{
    public static void Add(List<TestCase> tests)
    {
        tests.AddRange([
            new("control catalog has no arbitrary command", NoArbitraryCommand),
            new("destructive commands require confirmation", Confirmations),
            new("bundle commands are exact", BundleCommands)
        ]);
    }

    private static Task NoArbitraryCommand()
    {
        ControlCenterCommandCatalog.ValidateExactInventory();
        TestAssert.False(ControlCenterCommandCatalog.All.Any(value =>
            value.DisplayName.Contains("shell", StringComparison.OrdinalIgnoreCase)
            || value.DisplayName.Contains("command", StringComparison.OrdinalIgnoreCase)
            || value.DisplayName.Contains("file browser", StringComparison.OrdinalIgnoreCase)));
        return Task.CompletedTask;
    }

    private static Task Confirmations()
    {
        foreach (var command in new[]
        {
            ControlCenterCommand.StopRuntime,
            ControlCenterCommand.RestartRuntime,
            ControlCenterCommand.EnrollClient,
            ControlCenterCommand.RotateClientSecret,
            ControlCenterCommand.RevokeClient,
            ControlCenterCommand.RepairInstallation,
            ControlCenterCommand.StageLocalUpdate,
            ControlCenterCommand.Rollback,
            ControlCenterCommand.Uninstall
        })
        {
            TestAssert.True(ControlCenterCommandCatalog.Get(command).RequiresConfirmation);
        }
        return Task.CompletedTask;
    }

    private static Task BundleCommands()
    {
        TestAssert.True(ControlCenterCommandCatalog.Get(ControlCenterCommand.RepairInstallation).RequiresBundle);
        TestAssert.True(ControlCenterCommandCatalog.Get(ControlCenterCommand.StageLocalUpdate).RequiresBundle);
        TestAssert.False(ControlCenterCommandCatalog.Get(ControlCenterCommand.Rollback).RequiresBundle);
        return Task.CompletedTask;
    }
}
