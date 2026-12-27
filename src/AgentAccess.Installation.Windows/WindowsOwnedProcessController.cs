using System.Diagnostics;

namespace AgentAccess.Installation.Windows;

public sealed class WindowsOwnedProcessController :
    AgentAccess.Installation.IOwnedProcessController
{
    private static readonly string[] ProcessNames =
    [
        "AgentAccess.SecureApi",
        "AgentAccess.Provider.Worker",
        "AgentAccess.Action.Worker",
        "AgentAccess.Mcp",
        "AgentAccess.Cli",
        "AgentAccess.Admin",
        "AgentAccess.Overlay",
        "AgentAccess.ApprovalDesk",
        "AgentAccess.ControlCenter"
    ];

    private readonly string _productRoot;

    public WindowsOwnedProcessController(string productRoot)
    {
        _productRoot = Path.GetFullPath(productRoot);
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        foreach (var name in ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? executable = null;
                    try
                    {
                        executable = process.MainModule?.FileName;
                    }
                    catch
                    {
                        // Unobservable process identity is not owned.
                    }
                    if (executable is null
                        || !AgentAccess.Installation.InstallationLayout.IsWithin(
                            executable,
                            _productRoot))
                    {
                        continue;
                    }
                    try
                    {
                        if (process.CloseMainWindow())
                        {
                            using var graceful = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            graceful.CancelAfter(TimeSpan.FromSeconds(3));
                            try
                            {
                                await process.WaitForExitAsync(graceful.Token).ConfigureAwait(false);
                                continue;
                            }
                            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                            {
                            }
                        }
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException)
                    {
                        // Process already exited.
                    }
                }
            }
        }
    }
}
