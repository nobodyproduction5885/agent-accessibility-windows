using System.ComponentModel;
using AgentAccess.External.Protocol;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AgentAccess.Mcp;

[McpServerResourceType]
public sealed class AgentAccessResources
{
    [McpServerResource(
        UriTemplate = "agentaccess://service",
        Name = "AgentAccess service contract",
        MimeType = "application/json"),
     Description("Read bounded AgentAccess service and external-gateway contract metadata.")]
    public static Task<string> Service(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.ServiceInfo,
            new { },
            cancellationToken: cancellationToken);

    [McpServerResource(
        UriTemplate = "agentaccess://gateway/health",
        Name = "AgentAccess external gateway health",
        MimeType = "application/json"),
     Description("Read privacy-safe external gateway health and authorization revision.")]
    public static Task<string> GatewayHealth(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.GatewayHealth,
            new { },
            cancellationToken: cancellationToken);

    [McpServerResource(
        UriTemplate = "agentaccess://provider/health",
        Name = "AgentAccess provider health",
        MimeType = "application/json"),
     Description("Read privacy-safe isolated-provider health.")]
    public static Task<string> ProviderHealth(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.ProviderHealth,
            new { },
            cancellationToken: cancellationToken);

    [McpServerResource(
        UriTemplate = "agentaccess://windows",
        Name = "Authorized Windows targets",
        MimeType = "application/json"),
     Description("Read only the Windows targets authorized for the bound client.")]
    public static Task<string> Windows(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.WindowsList,
            new { },
            cancellationToken: cancellationToken);

    [McpServerResource(
        UriTemplate = "agentaccess://snapshots",
        Name = "Authorized retained snapshots",
        MimeType = "application/json"),
     Description("Read the default bounded list of retained snapshots authorized for the bound client.")]
    public static Task<string> Snapshots(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.SnapshotsList,
            new { limit = 20 },
            cancellationToken: cancellationToken);

    [McpServerResource(
        UriTemplate = "agentaccess://snapshots/latest",
        Name = "Latest authorized semantic snapshot",
        MimeType = "application/json"),
     Description("Read the latest retained snapshot authorized for the bound client.")]
    public static Task<string> LatestSnapshot(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.SnapshotLatest,
            new { },
            cancellationToken: cancellationToken);

    [McpServerResource(
        UriTemplate = "agentaccess://snapshots/{snapshotId}",
        Name = "Retained semantic snapshot",
        MimeType = "application/json"),
     Description("Read one authorized retained AgentAccess snapshot.")]
    public static Task<string> Snapshot(
        AgentAccessMcpGateway gateway,
        string snapshotId,
        CancellationToken cancellationToken)
    {
        snapshotId = RequireId(snapshotId, 128, nameof(snapshotId));
        return gateway.SendAsync(
            ExternalOperation.SnapshotGet,
            new { snapshotId },
            cancellationToken: cancellationToken);
    }

    [McpServerResource(
        UriTemplate = "agentaccess://snapshots/{snapshotId}/tree",
        Name = "Retained semantic tree",
        MimeType = "application/json"),
     Description("Read one authorized retained snapshot as a bounded semantic tree.")]
    public static Task<string> SnapshotTree(
        AgentAccessMcpGateway gateway,
        string snapshotId,
        CancellationToken cancellationToken)
    {
        snapshotId = RequireId(snapshotId, 128, nameof(snapshotId));
        return gateway.SendAsync(
            ExternalOperation.SnapshotTree,
            new { snapshotId },
            cancellationToken: cancellationToken);
    }

    [McpServerResource(
        UriTemplate = "agentaccess://snapshots/{snapshotId}/elements/{elementId}",
        Name = "Retained semantic element",
        MimeType = "application/json"),
     Description("Read one exact authorized element from a retained snapshot.")]
    public static Task<string> SnapshotElement(
        AgentAccessMcpGateway gateway,
        string snapshotId,
        string elementId,
        CancellationToken cancellationToken)
    {
        snapshotId = RequireId(snapshotId, 128, nameof(snapshotId));
        elementId = RequireId(elementId, 160, nameof(elementId));
        return gateway.SendAsync(
            ExternalOperation.SnapshotElement,
            new { snapshotId, elementId },
            cancellationToken: cancellationToken);
    }

    [McpServerResource(
        UriTemplate = "agentaccess://observations/{sessionId}",
        Name = "Owned observation status",
        MimeType = "application/json"),
     Description("Read one observation status owned by the bound client.")]
    public static Task<string> Observation(
        AgentAccessMcpGateway gateway,
        string sessionId,
        CancellationToken cancellationToken)
    {
        sessionId = RequireId(sessionId, 128, nameof(sessionId));
        return gateway.SendAsync(
            ExternalOperation.ObservationStatus,
            new { sessionId },
            cancellationToken: cancellationToken);
    }

    [McpServerResource(
        UriTemplate = "agentaccess://observations/{sessionId}/events",
        Name = "Owned observation events",
        MimeType = "application/json"),
     Description("Read the first bounded page of events for an observation owned by the bound client.")]
    public static Task<string> ObservationEvents(
        AgentAccessMcpGateway gateway,
        string sessionId,
        CancellationToken cancellationToken)
    {
        sessionId = RequireId(sessionId, 128, nameof(sessionId));
        return gateway.SendAsync(
            ExternalOperation.ObservationEvents,
            new { sessionId, after = 0L, limit = 200 },
            cancellationToken: cancellationToken);
    }

    [McpServerResource(
        UriTemplate = "agentaccess://approvals/{approvalId}",
        Name = "Owned approval status",
        MimeType = "application/json"),
     Description("Read one approval status visible to the bound client.")]
    public static Task<string> Approval(
        AgentAccessMcpGateway gateway,
        string approvalId,
        CancellationToken cancellationToken)
    {
        approvalId = RequireId(approvalId, 128, nameof(approvalId));
        return gateway.SendAsync(
            ExternalOperation.ApprovalGet,
            new { approvalId },
            cancellationToken: cancellationToken);
    }

    private static string RequireId(
        string value,
        int maximum,
        string name)
    {
        if (!ExternalProtocolValidator.IsIdentifier(value, maximum))
        {
            throw new McpException($"{name} is invalid.");
        }

        return value;
    }
}
