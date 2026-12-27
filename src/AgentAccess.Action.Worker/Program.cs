using AgentAccess.Action.Worker;

try
{
    await ActionWorkerHost.RunAsync(args);
}
catch
{
    // Private IPC owns the outcome. Never write UI or process details here.
    Environment.ExitCode = 1;
}
