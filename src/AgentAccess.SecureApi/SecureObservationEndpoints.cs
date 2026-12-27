using System.Globalization;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static readonly JsonSerializerOptions SseJson =
        AgentAccessJson.CreateOptions(writeIndented: false);

    public static IEndpointRouteBuilder MapSecureObservationEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        MapProviderHealth(endpoints);
        var group = endpoints.MapGroup("/v1/observations");

        MapStart(group);
        MapList(group);
        MapStatus(group);
        MapRefresh(group);
        MapStop(group);
        MapEvents(group);
        MapLatestSnapshot(group);
        MapSnapshot(group);
        MapStreamRoute(group);
        return endpoints;
    }
}
