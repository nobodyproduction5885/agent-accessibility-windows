using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

internal static class CoordinatorPolicyModule
{
    [ModuleInitializer]
    internal static void ValidateCoordinatorPolicy()
    {
        var root = FindRepositoryRoot();
        var coordinator = File.ReadAllText(Path.Combine(
            root,
            "src",
            "AgentAccess.ControlCenter",
            "ControlCenterCoordinator.cs"));
        var window = File.ReadAllText(Path.Combine(
            root,
            "src",
            "AgentAccess.ControlCenter",
            "MainWindow.xaml.cs"));

        Require(
            !coordinator.Contains(
                "agentaccess-update-bundle",
                StringComparison.OrdinalIgnoreCase),
            "Control Center must not use a hard-coded temporary update bundle.");
        Require(
            Regex.IsMatch(
                coordinator,
                "localBundle(Path|Root)|updateSource(Path|Root)",
                RegexOptions.IgnoreCase),
            "Control Center update must require an explicit local bundle path.");
        Require(
            coordinator.Contains(
                "RequiresConfirmation",
                StringComparison.Ordinal),
            "Control Center coordinator must enforce command confirmation metadata.");
        Require(
            coordinator.Contains(
                "CONTROL_CENTER_CONFIRMATION_REQUIRED",
                StringComparison.Ordinal),
            "Control Center must return a stable confirmation-required code.");
        Require(
            window.Contains(
                "MessageBoxButton.YesNo",
                StringComparison.Ordinal),
            "Control Center UI must require an explicit destructive confirmation ceremony.");
        Require(
            window.Contains(
                "OpenFileDialog",
                StringComparison.Ordinal),
            "Control Center UI must select local signed update or repair sources without a network picker.");
        Require(
            !Regex.IsMatch(
                coordinator + window,
                "https?://|HttpClient|WebClient|Download(File|String|Data)",
                RegexOptions.IgnoreCase),
            "Control Center update and repair must remain local-only.");

        Console.WriteLine(
            "PASS Control Center explicit local source and confirmation policy");
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AgentAccess.sln")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new InvalidOperationException("Repository root was not found.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
