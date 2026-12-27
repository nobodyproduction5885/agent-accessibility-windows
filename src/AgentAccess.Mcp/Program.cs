using AgentAccess.Credentials.Windows;
using AgentAccess.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

try
{
    var options = await AgentAccessMcpOptions.FromEnvironmentAsync(
        new WindowsCredentialVault());
    var builder = Host.CreateApplicationBuilder(args);
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole(console =>
    {
        console.LogToStandardErrorThreshold = LogLevel.Trace;
    });
    builder.Logging.SetMinimumLevel(LogLevel.Information);
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton<AgentAccessMcpGateway>();
    builder.Services.AddMcpServer()
        .WithStdioServerTransport()
        .WithTools<AgentAccessTools>()
        .WithResources<AgentAccessResources>();
    await builder.Build().RunAsync();
}
catch (Exception)
{
    Console.Error.WriteLine(
        "AgentAccess MCP startup failed with bounded local configuration or gateway error.");
    Environment.ExitCode = 1;
}
