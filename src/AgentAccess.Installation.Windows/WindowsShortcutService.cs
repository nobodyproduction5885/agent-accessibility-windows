namespace AgentAccess.Installation.Windows;

public sealed class WindowsShortcutService : AgentAccess.Installation.IShortcutService
{
    private const string ShortcutName = "AgentAccess.lnk";

    public Task CreateAsync(string bootstrapPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sourceBootstrap = Path.GetFullPath(bootstrapPath);
        var sourceDirectory = Path.GetDirectoryName(sourceBootstrap)
            ?? throw new InvalidOperationException(
                "The installed bootstrap directory is unavailable.");
        if (!File.Exists(sourceBootstrap)
            || !string.Equals(
                Path.GetFileName(sourceBootstrap),
                "AgentAccess.Bootstrap.exe",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The fixed AgentAccess bootstrap is unavailable.");
        }

        var layout = WindowsInstallationRoots.CurrentUser();
        Directory.CreateDirectory(layout.ProductRoot);
        var stableBootstrap = Path.Combine(layout.BootstrapRoot, "AgentAccess.Bootstrap.exe");
        var transactionId = Guid.NewGuid().ToString("N");
        var stagedDirectory = Path.Combine(
            layout.ProductRoot,
            $".bootstrap.{transactionId}.staging");
        var recoveryDirectory = Path.Combine(
            layout.ProductRoot,
            $".bootstrap.{transactionId}.recovery");
        Directory.CreateDirectory(stagedDirectory);
        foreach (var source in Directory.EnumerateFiles(
            sourceDirectory,
            "*",
            SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(sourceDirectory, source);
            var destination = InstallationFileSafety.ResolveManifestPath(
                stagedDirectory,
                relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: false);
        }
        try
        {
            if (Directory.Exists(layout.BootstrapRoot))
            {
                Directory.Move(layout.BootstrapRoot, recoveryDirectory);
            }
            try
            {
                Directory.Move(stagedDirectory, layout.BootstrapRoot);
            }
            catch
            {
                if (Directory.Exists(recoveryDirectory))
                {
                    Directory.Move(recoveryDirectory, layout.BootstrapRoot);
                }
                throw;
            }
            InstallationFileSafety.DeleteTreeSafe(
                recoveryDirectory,
                layout.ProductRoot);
        }
        catch
        {
            InstallationFileSafety.DeleteTreeSafe(
                stagedDirectory,
                layout.ProductRoot);
            throw;
        }

        if (!File.Exists(stableBootstrap))
        {
            throw new InvalidOperationException(
                "The stable AgentAccess bootstrap is unavailable.");
        }

        var startMenu = WindowsInstallationRoots.CurrentUserStartMenuRoot();
        Directory.CreateDirectory(startMenu);
        AgentAccess.Installation.InstallationFileSafety
            .EnsureDirectoryWithoutReparsePoints(
                startMenu,
                startMenu,
                requireExists: true);
        var directory = AgentAccess.Installation.InstallationFileSafety
            .ResolveManifestPath(startMenu, "Programs/AgentAccess");
        Directory.CreateDirectory(directory);
        AgentAccess.Installation.InstallationFileSafety
            .EnsureDirectoryWithoutReparsePoints(
                directory,
                startMenu,
                requireExists: true);
        var shortcutPath = AgentAccess.Installation.InstallationFileSafety
            .ResolveManifestPath(
                startMenu,
                $"Programs/AgentAccess/{ShortcutName}");
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows shortcut support is unavailable.");
        dynamic shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Windows shortcut support is unavailable.");
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = stableBootstrap;
        shortcut.Arguments = "launch control-center";
        shortcut.WorkingDirectory = layout.BootstrapRoot;
        shortcut.Description = "AgentAccess Control Center";
        shortcut.Save();
        return Task.CompletedTask;
    }

    public Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startMenu = WindowsInstallationRoots.CurrentUserStartMenuRoot();
        if (Directory.Exists(startMenu))
        {
            AgentAccess.Installation.InstallationFileSafety
                .EnsureDirectoryWithoutReparsePoints(
                    startMenu,
                    startMenu,
                    requireExists: true);
            var directory = AgentAccess.Installation.InstallationFileSafety
                .ResolveManifestPath(startMenu, "Programs/AgentAccess");
            if (Directory.Exists(directory))
            {
                AgentAccess.Installation.InstallationFileSafety
                    .EnsureDirectoryWithoutReparsePoints(
                        directory,
                        startMenu,
                        requireExists: true);
                var shortcutPath = AgentAccess.Installation
                    .InstallationFileSafety.ResolveManifestPath(
                        startMenu,
                        $"Programs/AgentAccess/{ShortcutName}");
                if (File.Exists(shortcutPath))
                {
                    AgentAccess.Installation.InstallationFileSafety
                        .EnsurePathWithoutReparsePoints(
                            shortcutPath,
                            startMenu,
                            requireExists: true);
                    File.Delete(shortcutPath);
                }
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
        }
        return Task.CompletedTask;
    }
}
