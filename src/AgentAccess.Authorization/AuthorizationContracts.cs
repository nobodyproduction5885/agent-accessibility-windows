using System.Text.Json;
using System.Text.Json.Serialization;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public static class AgentAccessAuthorizationVersion
{
    public const string Schema = "1.0";
    public const string StoreSchema = "1.1";
    public const string LegacyStoreSchema = "1.0";
}

[Flags]
public enum AgentAccessCapability : long
{
    None = 0,
    WindowsRead = 1L << 0,
    SnapshotCapture = 1L << 1,
    SnapshotRead = 1L << 2,
    ElementSearch = 1L << 3,
    ObservationManage = 1L << 4,
    ActionPreview = 1L << 5,
    ActionExecute = 1L << 6,
    ApprovalRead = 1L << 7,
    ApprovalDecide = 1L << 8,
    AuthorizationManage = 1L << 9,
    AuditRead = 1L << 10,
    All = WindowsRead
        | SnapshotCapture
        | SnapshotRead
        | ElementSearch
        | ObservationManage
        | ActionPreview
        | ActionExecute
        | ApprovalRead
        | ApprovalDecide
        | AuthorizationManage
        | AuditRead
}

public enum AuthorizationEffect
{
    Allow,
    Deny
}

public enum ApprovalRequirement
{
    None,
    Mutating,
    Sensitive,
    AllActions
}

public enum AuthorizationDecisionKind
{
    Allow,
    Deny,
    RequireApproval
}

public enum ApprovalState
{
    Pending,
    Approved,
    Denied,
    Consumed,
    Expired
}

public enum IdempotencyBeginStatus
{
    Started,
    Replay,
    Conflict,
    InProgress
}

public enum AuthorizationAuditOutcome
{
    Allowed,
    Denied,
    ApprovalRequired,
    Approved,
    Rejected,
    Succeeded,
    Failed,
    Replayed,
    RateLimited
}

public sealed record AgentAccessClientLimits(
    int RequestsPerMinute = 120,
    int MaxConcurrentRequests = 4);

public sealed record AgentAccessClientRecord(
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string DisplayName,
    [property: JsonRequired] string SecretSalt,
    [property: JsonRequired] string SecretHash,
    [property: JsonRequired] int SecretIterations,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    [property: JsonRequired] AgentAccessClientLimits Limits,
    bool Disabled = false,
    DateTimeOffset? ExpiresAtUtc = null,
    DateTimeOffset? DisabledAtUtc = null,
    DateTimeOffset? SecretRotatedAtUtc = null);

public sealed record AgentAccessClientSummary(
    string ClientId,
    string DisplayName,
    DateTimeOffset CreatedAtUtc,
    AgentAccessClientLimits Limits,
    bool Disabled,
    DateTimeOffset? ExpiresAtUtc,
    DateTimeOffset? DisabledAtUtc,
    DateTimeOffset? SecretRotatedAtUtc);

public sealed record AgentAccessScope(
    IReadOnlyList<string>? ProcessNames = null,
    IReadOnlyList<string>? WindowTitlePatterns = null,
    IReadOnlyList<long>? NativeWindowHandles = null,
    IReadOnlyList<string>? Roles = null,
    IReadOnlyList<string>? AutomationIds = null,
    IReadOnlyList<string>? ClassNames = null);

public sealed record AgentAccessGrantRecord(
    [property: JsonRequired] string GrantId,
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] AuthorizationEffect Effect,
    [property: JsonRequired] AgentAccessCapability Capabilities,
    [property: JsonRequired] AgentAccessScope Scope,
    [property: JsonRequired] ApprovalRequirement ApprovalRequirement,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc = null,
    string? Description = null);

public sealed record AgentAccessWindowsIdentityBindingRecord(
    [property: JsonRequired] string BindingId,
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string UserSid,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    string? ExecutablePath = null,
    string? ExecutableSha256 = null,
    bool Disabled = false,
    DateTimeOffset? ExpiresAtUtc = null,
    DateTimeOffset? DisabledAtUtc = null,
    string? Description = null);

public sealed record CreateAgentAccessWindowsIdentityBindingRequest(
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string UserSid,
    string? ExecutablePath = null,
    string? ExecutableSha256 = null,
    DateTimeOffset? ExpiresAtUtc = null,
    string? Description = null,
    [property: JsonRequired] string SchemaVersion =
        AgentAccessAuthorizationVersion.Schema);

public sealed record AgentAccessWindowsIdentityEvidence(
    [property: JsonRequired] string UserSid,
    [property: JsonRequired] int ProcessId,
    string? ExecutablePath = null,
    string? ExecutableSha256 = null);

public sealed record AgentAccessWindowsIdentityDecision(
    bool Allowed,
    string ReasonCode,
    string Reason,
    string? BindingId = null);

public sealed record AgentAccessStoreDocument(
    [property: JsonRequired] IReadOnlyList<AgentAccessClientRecord> Clients,
    [property: JsonRequired] IReadOnlyList<AgentAccessGrantRecord> Grants,
    [property: JsonRequired] long Revision = 0,
    [property: JsonRequired] string SchemaVersion =
        AgentAccessAuthorizationVersion.StoreSchema,
    [property: JsonRequired]
        IReadOnlyList<AgentAccessWindowsIdentityBindingRecord>?
            WindowsIdentityBindings = null);

public sealed record AgentAccessIssuedCredential(
    string ClientId,
    string DisplayName,
    string Secret,
    DateTimeOffset CreatedAtUtc);

public sealed record CreateAgentAccessClientRequest(
    [property: JsonRequired] string DisplayName,
    AgentAccessClientLimits? Limits = null,
    DateTimeOffset? ExpiresAtUtc = null,
    [property: JsonRequired] string SchemaVersion =
        AgentAccessAuthorizationVersion.Schema);

public sealed record CreateAgentAccessGrantRequest(
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] AuthorizationEffect Effect,
    [property: JsonRequired] AgentAccessCapability Capabilities,
    AgentAccessScope? Scope = null,
    ApprovalRequirement ApprovalRequirement = ApprovalRequirement.None,
    DateTimeOffset? ExpiresAtUtc = null,
    string? Description = null,
    [property: JsonRequired] string SchemaVersion =
        AgentAccessAuthorizationVersion.Schema);

public sealed record AgentAccessPrincipal(
    string ClientId,
    string DisplayName,
    AgentAccessClientLimits Limits,
    DateTimeOffset AuthenticatedAtUtc);

public sealed record AgentAccessTarget(
    string? ProcessName = null,
    string? WindowTitle = null,
    long? NativeWindowHandle = null,
    string? Role = null,
    string? AutomationId = null,
    string? ClassName = null,
    UiActionKind? Action = null,
    UiActionRisk? Risk = null);

public sealed record AgentAccessAuthorizationContext(
    AgentAccessPrincipal Principal,
    AgentAccessCapability Capability,
    AgentAccessTarget Target);

public sealed record AgentAccessAuthorizationDecision(
    AuthorizationDecisionKind Decision,
    string ReasonCode,
    string Reason,
    ApprovalRequirement ApprovalRequirement,
    IReadOnlyList<string> MatchedGrantIds)
{
    public bool Allowed => Decision == AuthorizationDecisionKind.Allow;
}

public sealed record UiActionPostcondition(
    string? ExpectedValue = null,
    UiToggleState? ExpectedToggleState = null,
    bool? ExpectedSelected = null,
    UiExpandCollapseState? ExpectedExpandCollapseState = null,
    bool? ExpectedFocused = null,
    double? ExpectedRangeValue = null,
    double RangeTolerance = 0.001);

public sealed record SecureUiActionRequest(
    [property: JsonRequired] UiActionRequest Action,
    UiActionPostcondition? Postcondition = null,
    string? ApprovalId = null,
    [property: JsonRequired] string SchemaVersion =
        AgentAccessAuthorizationVersion.Schema);

public sealed record UiActionPostconditionResult(
    bool Evaluated,
    bool Satisfied,
    IReadOnlyList<string> FailedFields,
    string? ErrorCode = null,
    string? Message = null);

public sealed record SecureUiActionResponse(
    AgentAccessAuthorizationDecision Authorization,
    UiPolicyDecision Policy,
    UiActionResult? Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        UiSnapshot? Snapshot,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        UiSnapshotDiff? Diff,
    UiActionPostconditionResult? Postcondition,
    string? VerificationErrorCode = null,
    string? VerificationMessage = null,
    string SchemaVersion = AgentAccessAuthorizationVersion.Schema);

public sealed record ApprovalDisplayTarget(
    string? ProcessName,
    string? WindowTitle,
    string? ElementName,
    string? Role,
    string? AutomationId,
    UiActionKind? Action,
    UiActionRisk? Risk);

public sealed record AgentAccessApprovalRecord(
    string ApprovalId,
    string RequestingClientId,
    AgentAccessCapability Capability,
    string RequestDigest,
    ApprovalDisplayTarget DisplayTarget,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    ApprovalState State,
    string? DecidedByClientId = null,
    DateTimeOffset? DecidedAtUtc = null,
    string? DecisionNote = null);

public sealed record DecideAgentAccessApprovalRequest(
    [property: JsonRequired] bool Approved,
    string? Note = null,
    [property: JsonRequired] string SchemaVersion =
        AgentAccessAuthorizationVersion.Schema);

public sealed record AgentAccessAuditEvent(
    long Sequence,
    DateTimeOffset OccurredAtUtc,
    string ClientId,
    string Operation,
    AgentAccessCapability Capability,
    AuthorizationAuditOutcome Outcome,
    string ReasonCode,
    string? ProcessName,
    string? TargetHash,
    UiActionKind? Action,
    UiActionRisk? Risk,
    string? ErrorCode,
    double? DurationMs,
    string? IdempotencyKeyHash,
    string SchemaVersion = AgentAccessAuthorizationVersion.Schema,
    string AuditStreamId = "");

public sealed record AgentAccessAuditPage(
    long RequestedAfterSequence,
    long? EarliestAvailableSequence,
    long? LatestSequence,
    long NextAfterSequence,
    bool CursorGap,
    IReadOnlyList<AgentAccessAuditEvent> Events,
    string SchemaVersion = AgentAccessAuthorizationVersion.Schema);

public sealed record IdempotencyBeginResult(
    IdempotencyBeginStatus Status,
    string? ResponseJson = null,
    int? StatusCode = null);

public static class AuthorizationJson
{
    public static JsonSerializerOptions CreateOptions(
        bool writeIndented = false)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            AllowDuplicateProperties = false,
            PropertyNameCaseInsensitive = false,
            RespectRequiredConstructorParameters = true,
            WriteIndented = writeIndented,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter(
            JsonNamingPolicy.CamelCase,
            allowIntegerValues: false));
        return options;
    }
}
