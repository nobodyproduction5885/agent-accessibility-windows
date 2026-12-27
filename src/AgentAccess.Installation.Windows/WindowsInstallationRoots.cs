namespace AgentAccess.Installation.Windows;

public static class WindowsInstallationRoots
{
    public const string ProductRootEnvironmentVariable =
        "AGENTACCESS_INSTALL_PRODUCT_ROOT";
    public const string StateRootEnvironmentVariable =
        "AGENTACCESS_INSTALL_STATE_ROOT";

    public static AgentAccess.Installation.InstallationLayout CurrentUser()
    {
        var productOverride = Environment.GetEnvironmentVariable(
            ProductRootEnvironmentVariable);
        var stateOverride = Environment.GetEnvironmentVariable(
            StateRootEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(productOverride)
            != string.IsNullOrWhiteSpace(stateOverride))
        {
            throw Failure("INSTALLATION_ROOT_OVERRIDE_INCOMPLETE");
        }
        if (!string.IsNullOrWhiteSpace(productOverride))
        {
            var product = ValidateOverride(productOverride);
            var state = ValidateOverride(stateOverride!);
            return AgentAccess.Installation.InstallationLayout.Create(
                product,
                state);
        }

        var localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException(
                "The current-user local application-data path is unavailable.");
        }

        return AgentAccess.Installation.InstallationLayout.Create(
            Path.Combine(localAppData, "Programs", "AgentAccess"),
            Path.Combine(localAppData, "AgentAccess"));
    }

    public static string CurrentUserStartMenuRoot()
    {
        var productOverride = Environment.GetEnvironmentVariable(
            ProductRootEnvironmentVariable);
        var stateOverride = Environment.GetEnvironmentVariable(
            StateRootEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(productOverride)
            != string.IsNullOrWhiteSpace(stateOverride))
        {
            throw Failure("INSTALLATION_ROOT_OVERRIDE_INCOMPLETE");
        }
        if (!string.IsNullOrWhiteSpace(productOverride))
        {
            var layout = CurrentUser();
            return AgentAccess.Installation.InstallationFileSafety
                .NormalizeAbsoluteRoot(
                    Path.Combine(layout.StateRoot, "start-menu"),
                    "startMenuRoot");
        }

        var startMenu = Environment.GetFolderPath(
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(startMenu)
            || !Path.IsPathFullyQualified(startMenu))
        {
            throw new InvalidOperationException(
                "The current-user Start Menu path is unavailable.");
        }

        return AgentAccess.Installation.InstallationFileSafety
            .NormalizeAbsoluteRoot(startMenu, "startMenuRoot");
    }

    private static string ValidateOverride(string value)
    {
        var fullPath = AgentAccess.Installation.InstallationFileSafety
            .NormalizeAbsoluteRoot(value, nameof(value));
        var volumeRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(volumeRoot)
            || volumeRoot.Length != 3
            || volumeRoot[1] != ':'
            || string.Equals(
                fullPath.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar),
                volumeRoot.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            throw Failure("INSTALLATION_ROOT_OVERRIDE_INVALID");
        }
        return fullPath;
    }

    private static AgentAccess.Installation.Contracts.InstallationContractException
        Failure(string code) =>
            new(code, "The isolated installation roots are invalid.");
}
