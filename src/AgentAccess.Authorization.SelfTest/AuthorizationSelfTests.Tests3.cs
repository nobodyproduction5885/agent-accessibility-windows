using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static void ReadDoesNotRequireApproval()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.WindowsRead,
            new AgentAccessScope(),
            ApprovalRequirement.AllActions);
        var decision = fixture.Evaluate(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget());
        Assert(decision.Decision == AuthorizationDecisionKind.Allow,
            "read request incorrectly required action approval");
    }

    static void ApprovalRequestsAreReused()
    {
        var queue = new AgentAccessApprovalQueue();
        var now = DateTimeOffset.UtcNow;
        var first = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest",
            new ApprovalDisplayTarget(
                "sample",
                new string('w', 600),
                new string('e', 600),
                "button",
                "Save",
                UiActionKind.Invoke,
                UiActionRisk.Sensitive),
            now);
        Assert(first.DisplayTarget.WindowTitle?.Length == 512,
            "approval window title was not bounded");
        Assert(first.DisplayTarget.ElementName?.Length == 512,
            "approval element name was not bounded");
        var second = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest",
            first.DisplayTarget,
            now.AddSeconds(1));
        Assert(first.ApprovalId == second.ApprovalId, "pending approval was duplicated");
    }

    static void ApprovalIsOneShot()
    {
        var queue = new AgentAccessApprovalQueue();
        var now = DateTimeOffset.UtcNow;
        var record = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest",
            new ApprovalDisplayTarget(null, null, null, null, null, UiActionKind.Invoke, UiActionRisk.Sensitive),
            now);
        _ = queue.Decide(record.ApprovalId, "operator", true, null, now);
        Assert(queue.ConsumeApproved(record.ApprovalId, "client_1", "digest", now),
            "approved request was not consumed");
        Assert(!queue.ConsumeApproved(record.ApprovalId, "client_1", "digest", now),
            "approval was consumed twice");
    }

    static void ApprovalRejectsOtherClient()
    {
        var queue = new AgentAccessApprovalQueue();
        var now = DateTimeOffset.UtcNow;
        var record = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest",
            new ApprovalDisplayTarget(null, null, null, null, null, UiActionKind.Invoke, UiActionRisk.Sensitive),
            now);
        _ = queue.Decide(record.ApprovalId, "operator", true, null, now);
        Assert(!queue.ConsumeApproved(record.ApprovalId, "client_2", "digest", now),
            "approval crossed client boundary");
    }

    static void ApprovalRejectsSelfDecision()
    {
        var queue = new AgentAccessApprovalQueue();
        var now = DateTimeOffset.UtcNow;
        var record = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest",
            new ApprovalDisplayTarget(null, null, null, null, null, UiActionKind.Invoke, UiActionRisk.Sensitive),
            now);
        Expect<InvalidOperationException>(() =>
            queue.Decide(record.ApprovalId, "client_1", true, null, now));
    }

    static void PendingApprovalsAreNotEvicted()
    {
        var queue = new AgentAccessApprovalQueue(capacity: 16);
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 16; index++)
        {
            _ = queue.CreateOrGetPending(
                $"client_{index}",
                AgentAccessCapability.ActionExecute,
                $"digest_{index}",
                new ApprovalDisplayTarget(null, null, null, null, null, UiActionKind.Invoke, UiActionRisk.Sensitive),
                now);
        }

        Expect<InvalidOperationException>(() =>
            queue.CreateOrGetPending(
                "client_overflow",
                AgentAccessCapability.ActionExecute,
                "digest_overflow",
                new ApprovalDisplayTarget(null, null, null, null, null, UiActionKind.Invoke, UiActionRisk.Sensitive),
                now));
        Assert(queue.ListPending(now).Count == 16,
            "a pending approval was evicted");
    }

    static void ExpiredApprovalCannotBeConsumed()
    {
        var queue = new AgentAccessApprovalQueue(
            lifetime: TimeSpan.FromSeconds(15));
        var now = DateTimeOffset.UtcNow;
        var record = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest",
            new ApprovalDisplayTarget(null, null, null, null, null, UiActionKind.Invoke, UiActionRisk.Sensitive),
            now);
        Assert(!queue.ConsumeApproved(
            record.ApprovalId,
            "client_1",
            "digest",
            now.AddSeconds(16)), "expired approval was consumed");
    }

    static void AuthenticationLimiterEnforcesRate()
    {
        var limiter = new AgentAccessAuthenticationLimiter(
            globalRequestsPerMinute: 100,
            perIdentityRequestsPerMinute: 5,
            maxConcurrent: 10);
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 5; index++)
        {
            using var accepted = limiter.TryAcquire("client", now);
            Assert(accepted.IsAccepted, "authentication attempt was rejected early");
        }

        using var rejected = limiter.TryAcquire("client", now);
        Assert(!rejected.IsAccepted
            && rejected.ReasonCode == "AUTHENTICATION_IDENTITY_RATE_LIMIT",
            "authentication identity rate limit did not trigger");
    }

    static void AuthenticationLimiterEnforcesConcurrency()
    {
        var limiter = new AgentAccessAuthenticationLimiter(
            globalRequestsPerMinute: 100,
            perIdentityRequestsPerMinute: 100,
            maxConcurrent: 1);
        using var first = limiter.TryAcquire("client_1", DateTimeOffset.UtcNow);
        using var second = limiter.TryAcquire("client_2", DateTimeOffset.UtcNow);
        Assert(first.IsAccepted, "first authentication attempt was rejected");
        Assert(!second.IsAccepted
            && second.ReasonCode == "AUTHENTICATION_CONCURRENCY_LIMIT",
            "authentication concurrency limit did not trigger");
    }

    static void RequestLimiterEnforcesRate()
    {
        var limiter = new AgentAccessRequestLimiter();
        var principal = new AgentAccessPrincipal(
            "client_1",
            "Test",
            new AgentAccessClientLimits(1, 2),
            DateTimeOffset.UtcNow);
        using var first = limiter.TryAcquire(principal, DateTimeOffset.UtcNow);
        Assert(first.IsAccepted, "first request rejected");
        using var second = limiter.TryAcquire(principal, DateTimeOffset.UtcNow);
        Assert(!second.IsAccepted && second.ReasonCode == "REQUEST_RATE_LIMIT",
            "rate limit did not trigger");
    }
}
