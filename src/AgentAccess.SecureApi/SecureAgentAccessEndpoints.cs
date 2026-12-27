using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.Policy;
using AgentAccess.State;
using AgentAccess.Windows;

namespace AgentAccess.SecureApi;

internal static partial class SecureAgentAccessEndpoints
{
    private static readonly JsonSerializerOptions WireJson =
        AuthorizationJson.CreateOptions();

    public static IEndpointRouteBuilder MapSecureAgentAccessEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        MapWhoAmI(endpoints);
        MapClientsList(endpoints);
        MapClientsCreate(endpoints);
        MapClientsDisable(endpoints);
        MapClientsRotate(endpoints);
        MapGrantsList(endpoints);
        MapGrantsCreate(endpoints);
        MapGrantsDelete(endpoints);
        MapApprovalsList(endpoints);
        MapApprovalsGet(endpoints);
        MapApprovalsDecision(endpoints);
        MapAuditList(endpoints);
        MapWindowsList(endpoints);
        MapSnapshotsActiveRejected(endpoints);
        MapSnapshotsByHandle(endpoints);
        MapSnapshotsMatch(endpoints);
        MapSnapshotsList(endpoints);
        MapSnapshotsLatest(endpoints);
        MapSnapshotsGet(endpoints);
        MapSnapshotTree(endpoints);
        MapSnapshotElement(endpoints);
        MapElementsSearch(endpoints);
        MapActionPreview(endpoints);
        MapActionExecuteRoute(endpoints);
        return endpoints;
    }
}
