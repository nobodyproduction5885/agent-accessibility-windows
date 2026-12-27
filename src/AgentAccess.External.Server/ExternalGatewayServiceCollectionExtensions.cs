using Microsoft.Extensions.DependencyInjection;

namespace AgentAccess.External.Server;

public static class ExternalGatewayServiceCollectionExtensions
{
    public static IServiceCollection AddAgentAccessExternalGateway(
        this IServiceCollection services,
        ExternalGatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        options = (options
            ?? throw new ArgumentNullException(nameof(options))).Validate();
        services.AddSingleton(options);
        services.AddSingleton<ExternalGatewayHealth>();
        services.AddSingleton<IExternalNamedPipeFactory,
            ExternalNamedPipeFactory>();
        services.AddSingleton<IExternalWindowsIdentityResolver,
            ExternalWindowsIdentityResolver>();
        services.AddSingleton<ExternalGatewayRouteMapper>();
        services.AddHttpClient(
                ExternalGatewayHostedService.HttpClientName,
                client =>
                {
                    client.BaseAddress = options.SecureApiBaseAddress;
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    client.DefaultRequestHeaders.Accept.Clear();
                    client.DefaultRequestHeaders.Accept.Add(
                        new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue(
                            "application/json"));
                })
            .ConfigurePrimaryHttpMessageHandler(() =>
                new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseProxy = false,
                    MaxConnectionsPerServer =
                        options.MaximumConnections * 2,
                    ConnectTimeout = options.RequestTimeout
                });
        services.AddHostedService<ExternalGatewayHostedService>();
        return services;
    }
}
