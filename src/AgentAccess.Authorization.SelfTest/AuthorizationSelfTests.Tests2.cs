using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static void DenyOverridesAllow()
    {
        using var fixture = ScopedFixture.Create();
        fixture.AddGrant(
            AuthorizationEffect.Deny,
            AgentAccessCapability.WindowsRead,
            new AgentAccessScope(ProcessNames: new[] { "notepad" }));
        var decision = fixture.Evaluate(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget(ProcessName: "notepad"));
        Assert(decision.Decision == AuthorizationDecisionKind.Deny,
            "deny did not override allow");
        Assert(decision.ReasonCode == "DENY_GRANT_MATCHED",
            "wrong deny reason");
    }

    static void MissingGrantDenies()
    {
        using var fixture = ScopedFixture.Create();
        var decision = fixture.Evaluate(
            AgentAccessCapability.AuditRead,
            new AgentAccessTarget());
        Assert(decision.Decision == AuthorizationDecisionKind.Deny,
            "missing grant did not deny");
    }

    static void ExpiredGrantDenies()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        var expiry = DateTimeOffset.UtcNow.AddMinutes(1);
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.WindowsRead,
            new AgentAccessScope(),
            expiresAtUtc: expiry);
        var decision = fixture.EvaluateAt(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget(),
            expiry.AddSeconds(1));
        Assert(decision.Decision == AuthorizationDecisionKind.Deny,
            "expired grant authorized");
    }

    static void ProcessScopeMatches()
    {
        using var fixture = ScopedFixture.Create();
        Assert(fixture.Evaluate(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget(ProcessName: "NOTEPAD")).Allowed,
            "case-insensitive process match failed");
        Assert(!fixture.Evaluate(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget(ProcessName: "calc")).Allowed,
            "wrong process matched");
    }

    static void TitleScopeGlobMatches()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.WindowsRead,
            new AgentAccessScope(WindowTitlePatterns: new[] { "Project * - Editor" }));
        Assert(fixture.Evaluate(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget(WindowTitle: "Project Alpha - Editor")).Allowed,
            "title glob failed");
        Assert(!fixture.Evaluate(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget(WindowTitle: "Other")).Allowed,
            "wrong title matched");
    }

    static void HandleScopeMatches()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.SnapshotCapture,
            new AgentAccessScope(NativeWindowHandles: new[] { 42L }));
        Assert(fixture.Evaluate(
            AgentAccessCapability.SnapshotCapture,
            new AgentAccessTarget(NativeWindowHandle: 42)).Allowed,
            "exact handle failed");
        Assert(!fixture.Evaluate(
            AgentAccessCapability.SnapshotCapture,
            new AgentAccessTarget(NativeWindowHandle: 43)).Allowed,
            "wrong handle matched");
    }

    static void ElementScopeMatches()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.ActionExecute,
            new AgentAccessScope(
                Roles: new[] { "button" },
                AutomationIds: new[] { "Save*" },
                ClassNames: new[] { "Button" }));
        var allowed = fixture.Evaluate(
            AgentAccessCapability.ActionExecute,
            new AgentAccessTarget(
                Role: "button",
                AutomationId: "SaveProject",
                ClassName: "Button",
                Action: UiActionKind.Invoke,
                Risk: UiActionRisk.Mutating));
        Assert(allowed.Allowed, "element scope failed");
    }

    static void EmptyScopesAreRejected()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        Expect<ArgumentException>(() => fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.WindowsRead,
            new AgentAccessScope(ProcessNames: Array.Empty<string>())));
        Expect<ArgumentException>(() => fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.WindowsRead,
            new AgentAccessScope(NativeWindowHandles: Array.Empty<long>())));
    }

    static void SensitiveGrantRequiresApproval()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.ActionExecute,
            new AgentAccessScope(),
            ApprovalRequirement.Sensitive);
        var decision = fixture.Evaluate(
            AgentAccessCapability.ActionExecute,
            new AgentAccessTarget(
                Action: UiActionKind.Invoke,
                Risk: UiActionRisk.Sensitive));
        Assert(decision.Decision == AuthorizationDecisionKind.RequireApproval,
            "sensitive action did not require approval");
    }

    static void MutatingGrantRequiresApproval()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.ActionExecute,
            new AgentAccessScope(),
            ApprovalRequirement.Mutating);
        var decision = fixture.Evaluate(
            AgentAccessCapability.ActionExecute,
            new AgentAccessTarget(
                Action: UiActionKind.SetValue,
                Risk: UiActionRisk.Mutating));
        Assert(decision.Decision == AuthorizationDecisionKind.RequireApproval,
            "mutating action did not require approval");
    }
}
