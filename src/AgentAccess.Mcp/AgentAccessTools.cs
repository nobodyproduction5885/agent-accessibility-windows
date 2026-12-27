using System.ComponentModel;
using AgentAccess.Authorization;
using AgentAccess.Core;
using AgentAccess.External.Protocol;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace AgentAccess.Mcp;

[McpServerToolType]
public sealed class AgentAccessTools
{
    [McpServerTool(
        Name = "agent_gateway_health",
        Title = "Read external gateway health",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read privacy-safe AgentAccess external gateway health and configuration revision.")]
    public static Task<string> GatewayHealth(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.GatewayHealth,
            new { },
            cancellationToken: cancellationToken);

    [McpServerTool(
        Name = "agent_windows_list",
        Title = "List authorized Windows targets",
        ReadOnly = true,
        OpenWorld = false),
     Description("List only the top-level Windows targets authorized for this bound AgentAccess client.")]
    public static Task<string> WindowsList(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.WindowsList,
            new { },
            cancellationToken: cancellationToken);

    [McpServerTool(
        Name = "agent_provider_health",
        Title = "Read provider health",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read privacy-safe AgentAccess provider health without UI content.")]
    public static Task<string> ProviderHealth(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.ProviderHealth,
            new { },
            cancellationToken: cancellationToken);

    [McpServerTool(
        Name = "agent_snapshot_capture",
        Title = "Capture an exact authorized window",
        ReadOnly = true,
        OpenWorld = false),
     Description("Capture one exact authorized native window handle into a semantic AgentAccess snapshot.")]
    public static Task<string> SnapshotCapture(
        AgentAccessMcpGateway gateway,
        [Description("Positive decimal native window handle from agent_windows_list.")]
            long nativeWindowHandle,
        CancellationToken cancellationToken)
    {
        RequirePositive(nativeWindowHandle, nameof(nativeWindowHandle));
        return gateway.SendAsync(
            ExternalOperation.SnapshotCaptureHandle,
            new { nativeWindowHandle },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_snapshot_capture_match",
        Title = "Capture an unambiguous authorized window match",
        ReadOnly = true,
        OpenWorld = false),
     Description("Capture one authorized window selected by an unambiguous bounded title and/or process match.")]
    public static Task<string> SnapshotCaptureMatch(
        AgentAccessMcpGateway gateway,
        [Description("Optional bounded title text.")]
            string? title,
        [Description("Optional bounded process name.")]
            string? process,
        CancellationToken cancellationToken)
    {
        title = BoundOptional(title, 512, nameof(title));
        process = BoundOptional(process, 260, nameof(process));
        if (title is null && process is null)
        {
            throw new McpException(
                "title or process is required.");
        }

        return gateway.SendAsync(
            ExternalOperation.SnapshotCaptureMatch,
            new { title, process },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_snapshots_list",
        Title = "List authorized retained snapshots",
        ReadOnly = true,
        OpenWorld = false),
     Description("List a bounded page of retained snapshots authorized for this client.")]
    public static Task<string> SnapshotsList(
        AgentAccessMcpGateway gateway,
        [Description("Maximum snapshots from 1 through 100.")]
            int limit = 20,
        CancellationToken cancellationToken = default)
    {
        RequireRange(limit, 1, 100, nameof(limit));
        return gateway.SendAsync(
            ExternalOperation.SnapshotsList,
            new { limit },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_snapshot_latest",
        Title = "Read the latest authorized snapshot",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read the latest retained semantic snapshot authorized for this client.")]
    public static Task<string> SnapshotLatest(
        AgentAccessMcpGateway gateway,
        CancellationToken cancellationToken) =>
        gateway.SendAsync(
            ExternalOperation.SnapshotLatest,
            new { },
            cancellationToken: cancellationToken);

    [McpServerTool(
        Name = "agent_snapshot_get",
        Title = "Read an authorized retained snapshot",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read one authorized retained semantic snapshot by ID.")]
    public static Task<string> SnapshotGet(
        AgentAccessMcpGateway gateway,
        [Description("Retained snapshot ID.")]
            string snapshotId,
        CancellationToken cancellationToken)
    {
        snapshotId = RequireId(snapshotId, 128, nameof(snapshotId));
        return gateway.SendAsync(
            ExternalOperation.SnapshotGet,
            new { snapshotId },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_snapshot_element",
        Title = "Read one authorized semantic element",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read one exact retained semantic element from an authorized snapshot.")]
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

    [McpServerTool(
        Name = "agent_elements_search",
        Title = "Search authorized semantic elements",
        ReadOnly = true,
        OpenWorld = false),
     Description("Search bounded authorized semantic elements in a retained snapshot.")]
    public static Task<string> ElementsSearch(
        AgentAccessMcpGateway gateway,
        [Description("Optional retained snapshot ID; latest authorized snapshot is used when omitted.")]
            string? snapshotId,
        [Description("Optional bounded search text.")]
            string? query,
        [Description("Optional normalized role filter.")]
            string? role,
        [Description("Maximum results from 1 through 500.")]
            int limit = 200,
        CancellationToken cancellationToken = default)
    {
        snapshotId = BoundOptional(snapshotId, 128, nameof(snapshotId));
        query = BoundOptional(query, 512, nameof(query));
        role = BoundOptional(role, 120, nameof(role));
        RequireRange(limit, 1, 500, nameof(limit));
        return gateway.SendAsync(
            ExternalOperation.ElementSearch,
            new { snapshotId, q = query, role, limit },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_observation_start",
        Title = "Start exact-window semantic observation",
        ReadOnly = true,
        OpenWorld = false),
     Description("Start one bounded read-only observation for an exact authorized window.")]
    public static Task<string> ObservationStart(
        AgentAccessMcpGateway gateway,
        [Description("Positive native window handle.")]
            long nativeWindowHandle,
        [Description("Signal debounce from 25 through 5000 milliseconds.")]
            int debounceMs = 150,
        [Description("Capture timeout from 100 through 60000 milliseconds.")]
            int captureTimeoutMs = 5000,
        [Description("Retained event capacity from 32 through 10000.")]
            int journalCapacity = 1000,
        [Description("Retained snapshot capacity from 2 through 500.")]
            int snapshotCapacity = 20,
        [Description("Signal capacity from 8 through 4096.")]
            int signalCapacity = 256,
        [Description("Consecutive provider failures from 1 through 100.")]
            int maxConsecutiveFailures = 5,
        [Description("Maximum semantic depth from 1 through 40.")]
            int maxDepth = 12,
        [Description("Maximum semantic elements from 10 through 10000.")]
            int maxElements = 1200,
        [Description("Maximum captured value length from 0 through 20000.")]
            int maxValueLength = 4000,
        CancellationToken cancellationToken = default)
    {
        RequirePositive(nativeWindowHandle, nameof(nativeWindowHandle));
        RequireRange(debounceMs, 25, 5000, nameof(debounceMs));
        RequireRange(
            captureTimeoutMs,
            100,
            60_000,
            nameof(captureTimeoutMs));
        RequireRange(
            journalCapacity,
            32,
            10_000,
            nameof(journalCapacity));
        RequireRange(
            snapshotCapacity,
            2,
            500,
            nameof(snapshotCapacity));
        RequireRange(
            signalCapacity,
            8,
            4096,
            nameof(signalCapacity));
        RequireRange(
            maxConsecutiveFailures,
            1,
            100,
            nameof(maxConsecutiveFailures));
        RequireRange(maxDepth, 1, 40, nameof(maxDepth));
        RequireRange(maxElements, 10, 10_000, nameof(maxElements));
        RequireRange(
            maxValueLength,
            0,
            20_000,
            nameof(maxValueLength));
        return gateway.SendAsync(
            ExternalOperation.ObservationStart,
            new
            {
                schemaVersion = AgentAccessObservationVersion.Schema,
                nativeWindowHandle,
                debounceMs,
                captureTimeoutMs,
                journalCapacity,
                snapshotCapacity,
                signalCapacity,
                maxConsecutiveFailures,
                maxDepth,
                maxElements,
                maxValueLength
            },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_observation_status",
        Title = "Read owned observation status",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read status for an observation owned by this AgentAccess client.")]
    public static Task<string> ObservationStatus(
        AgentAccessMcpGateway gateway,
        [Description("Observation session ID.")]
            string sessionId,
        CancellationToken cancellationToken)
    {
        sessionId = RequireId(sessionId, 128, nameof(sessionId));
        return gateway.SendAsync(
            ExternalOperation.ObservationStatus,
            new { sessionId },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_observation_events",
        Title = "Read owned observation events",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read a bounded page of events from an owned observation session.")]
    public static Task<string> ObservationEvents(
        AgentAccessMcpGateway gateway,
        [Description("Observation session ID.")]
            string sessionId,
        [Description("Last observed sequence, beginning at zero.")]
            long after = 0,
        [Description("Maximum events from 1 through 1000.")]
            int limit = 200,
        CancellationToken cancellationToken = default)
    {
        sessionId = RequireId(sessionId, 128, nameof(sessionId));
        RequireRange(after, 0, long.MaxValue, nameof(after));
        RequireRange(limit, 1, 1000, nameof(limit));
        return gateway.SendAsync(
            ExternalOperation.ObservationEvents,
            new { sessionId, after, limit },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_observation_refresh",
        Title = "Refresh an owned observation",
        ReadOnly = true,
        OpenWorld = false),
     Description("Request one immediate semantic recapture for an owned observation.")]
    public static Task<string> ObservationRefresh(
        AgentAccessMcpGateway gateway,
        string sessionId,
        CancellationToken cancellationToken)
    {
        sessionId = RequireId(sessionId, 128, nameof(sessionId));
        return gateway.SendAsync(
            ExternalOperation.ObservationRefresh,
            new { sessionId },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_observation_stop",
        Title = "Stop an owned observation",
        ReadOnly = true,
        OpenWorld = false),
     Description("Stop an observation owned by this AgentAccess client.")]
    public static Task<string> ObservationStop(
        AgentAccessMcpGateway gateway,
        [Description("Observation session ID.")]
            string sessionId,
        CancellationToken cancellationToken)
    {
        sessionId = RequireId(sessionId, 128, nameof(sessionId));
        return gateway.SendAsync(
            ExternalOperation.ObservationStop,
            new { sessionId },
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_action_preview",
        Title = "Preview a guarded semantic action",
        ReadOnly = true,
        OpenWorld = false),
     Description("Evaluate authorization and UI policy for an exact semantic action without executing it.")]
    public static Task<string> ActionPreview(
        AgentAccessMcpGateway gateway,
        string snapshotId,
        string elementId,
        UiActionKind action,
        string? value = null,
        bool confirmed = false,
        CancellationToken cancellationToken = default)
    {
        var request = BuildAction(
            snapshotId,
            elementId,
            action,
            value,
            confirmed,
            postcondition: null,
            approvalId: null);
        return gateway.SendAsync(
            ExternalOperation.ActionPreview,
            request,
            cancellationToken: cancellationToken);
    }

    [McpServerTool(
        Name = "agent_approval_status",
        Title = "Read owned action approval status",
        ReadOnly = true,
        OpenWorld = false),
     Description("Read one approval status visible to this authenticated AgentAccess client.")]
    public static Task<string> ApprovalStatus(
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

    [McpServerTool(
        Name = "agent_action_execute",
        Title = "Execute a guarded semantic action",
        ReadOnly = false,
        Destructive = true,
        Idempotent = true,
        OpenWorld = false),
     Description("Execute one exact semantic action only when local MCP actions and all existing AgentAccess gates allow it.")]
    public static Task<string> ActionExecute(
        AgentAccessMcpGateway gateway,
        string snapshotId,
        string elementId,
        UiActionKind action,
        [Description("Bounded action value when required.")]
            string? value,
        [Description("Existing caller confirmation flag.")]
            bool confirmed,
        [Description("Required unique idempotency key.")]
            string idempotencyKey,
        string? approvalId = null,
        string? expectedValue = null,
        UiToggleState? expectedToggleState = null,
        bool? expectedSelected = null,
        UiExpandCollapseState? expectedExpandCollapseState = null,
        bool? expectedFocused = null,
        double? expectedRangeValue = null,
        double rangeTolerance = 0.001,
        CancellationToken cancellationToken = default)
    {
        if (!gateway.ActionsEnabled)
        {
            throw new McpException(
                "AgentAccess MCP actions are disabled locally.");
        }

        idempotencyKey = RequireId(
            idempotencyKey,
            ExternalProtocolConstants.MaximumIdempotencyKeyLength,
            nameof(idempotencyKey));
        if (expectedRangeValue is double rangeValue
            && !double.IsFinite(rangeValue))
        {
            throw new McpException(
                "expectedRangeValue must be finite.");
        }

        if (!double.IsFinite(rangeTolerance)
            || rangeTolerance < 0
            || rangeTolerance > 1_000_000)
        {
            throw new McpException(
                "rangeTolerance must be finite and from 0 through 1000000.");
        }

        var hasPostcondition = expectedValue is not null
            || expectedToggleState is not null
            || expectedSelected is not null
            || expectedExpandCollapseState is not null
            || expectedFocused is not null
            || expectedRangeValue is not null;
        var postcondition = hasPostcondition
            ? new UiActionPostcondition(
                BoundOptional(
                    expectedValue,
                    20_000,
                    nameof(expectedValue)),
                expectedToggleState,
                expectedSelected,
                expectedExpandCollapseState,
                expectedFocused,
                expectedRangeValue,
                rangeTolerance)
            : null;
        var request = BuildAction(
            snapshotId,
            elementId,
            action,
            value,
            confirmed,
            postcondition,
            BoundOptional(approvalId, 128, nameof(approvalId)));
        return gateway.SendAsync(
            ExternalOperation.ActionExecute,
            request,
            idempotencyKey,
            cancellationToken);
    }

    private static SecureUiActionRequest BuildAction(
        string snapshotId,
        string elementId,
        UiActionKind action,
        string? value,
        bool confirmed,
        UiActionPostcondition? postcondition,
        string? approvalId)
    {
        snapshotId = RequireId(snapshotId, 128, nameof(snapshotId));
        elementId = RequireId(elementId, 160, nameof(elementId));
        value = BoundOptional(value, 20_000, nameof(value));
        if (!Enum.IsDefined(action))
        {
            throw new McpException("action is invalid.");
        }

        return new SecureUiActionRequest(
            new UiActionRequest(
                snapshotId,
                elementId,
                action,
                value,
                confirmed),
            postcondition,
            approvalId);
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

    private static string? BoundOptional(
        string? value,
        int maximum,
        string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value.Length > maximum || value.Any(char.IsControl))
        {
            throw new McpException($"{name} exceeds its bounded contract.");
        }

        return value;
    }

    private static void RequirePositive(long value, string name)
    {
        if (value <= 0)
        {
            throw new McpException($"{name} must be positive.");
        }
    }

    private static void RequireRange(
        int value,
        int minimum,
        int maximum,
        string name)
    {
        if (value < minimum || value > maximum)
        {
            throw new McpException(
                $"{name} must be from {minimum} through {maximum}.");
        }
    }

    private static void RequireRange(
        long value,
        long minimum,
        long maximum,
        string name)
    {
        if (value < minimum || value > maximum)
        {
            throw new McpException(
                $"{name} must be from {minimum} through {maximum}.");
        }
    }
}
