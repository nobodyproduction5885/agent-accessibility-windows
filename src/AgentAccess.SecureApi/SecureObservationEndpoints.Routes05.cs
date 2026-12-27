using System.Globalization;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Observation;

namespace AgentAccess.SecureApi;

internal static partial class SecureObservationEndpoints
{
    private static void MapStreamRoute(RouteGroupBuilder group)
    {
        group.MapGet("/{sessionId}/stream", StreamAsync);
    }

}
