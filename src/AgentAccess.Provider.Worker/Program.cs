using AgentAccess.Provider.Worker;

try
{
    var options = ProviderWorkerOptions.Parse(args);
    await using var host = new ProviderWorkerHost(options);
    await host.RunAsync();
}
catch
{
    // The worker is a private provider adapter. Detailed provider or UI text
    // must not escape through stderr. The supervisor classifies disconnects.
    Environment.ExitCode = 1;
}
