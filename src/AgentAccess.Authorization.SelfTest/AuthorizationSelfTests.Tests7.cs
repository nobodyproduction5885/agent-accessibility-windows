using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static void ApprovedApprovalCannotBeConsumedAfterExpiry()
    {
        var queue = new AgentAccessApprovalQueue(
            lifetime: TimeSpan.FromSeconds(15));
        var now = DateTimeOffset.UtcNow;
        var record = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest",
            new ApprovalDisplayTarget(
                null,
                null,
                null,
                null,
                null,
                UiActionKind.Invoke,
                UiActionRisk.Sensitive),
            now);
        _ = queue.Decide(
            record.ApprovalId,
            "operator",
            approved: true,
            note: null,
            now.AddSeconds(1));
        Assert(!queue.ConsumeApproved(
            record.ApprovalId,
            "client_1",
            "digest",
            now.AddSeconds(16)),
            "an approved but expired request was consumed");
        Assert(queue.Get(record.ApprovalId, now.AddSeconds(16))?.State
            == ApprovalState.Expired,
            "expired approved request was not marked expired");
    }

    static void ApprovalRejectsDifferentDigest()
    {
        var queue = new AgentAccessApprovalQueue();
        var now = DateTimeOffset.UtcNow;
        var record = queue.CreateOrGetPending(
            "client_1",
            AgentAccessCapability.ActionExecute,
            "digest_one",
            new ApprovalDisplayTarget(
                null,
                null,
                null,
                null,
                null,
                UiActionKind.Invoke,
                UiActionRisk.Sensitive),
            now);
        _ = queue.Decide(record.ApprovalId, "operator", true, null, now);
        Assert(!queue.ConsumeApproved(
            record.ApprovalId,
            "client_1",
            "digest_two",
            now),
            "approval crossed request-digest boundary");
        Assert(queue.ConsumeApproved(
            record.ApprovalId,
            "client_1",
            "digest_one",
            now),
            "digest mismatch consumed the valid approval");
    }

    static void SuccessfulAuthenticationDoesNotConsumeFailureQuota()
    {
        var limiter = new AgentAccessAuthenticationLimiter(
            globalRequestsPerMinute: 10,
            perIdentityRequestsPerMinute: 5,
            maxConcurrent: 1);
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 20; index++)
        {
            using var lease = limiter.TryAcquire("client", now);
            Assert(lease.IsAccepted,
                "a successful authentication exhausted the failure quota");
            lease.MarkAuthenticated();
        }

        for (var index = 0; index < 5; index++)
        {
            using var failed = limiter.TryAcquire("client", now);
            Assert(failed.IsAccepted, "failure quota was consumed by successes");
        }

        using var rejected = limiter.TryAcquire("client", now);
        Assert(!rejected.IsAccepted
            && rejected.ReasonCode == "AUTHENTICATION_IDENTITY_RATE_LIMIT",
            "actual failures did not remain charged");
    }

    static void AuthenticationLimiterEnforcesGlobalFailureRate()
    {
        var limiter = new AgentAccessAuthenticationLimiter(
            globalRequestsPerMinute: 10,
            perIdentityRequestsPerMinute: 100,
            maxConcurrent: 1);
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 10; index++)
        {
            using var failed = limiter.TryAcquire($"client_{index}", now);
            Assert(failed.IsAccepted, "global failure rate rejected early");
        }

        using var rejected = limiter.TryAcquire("client_overflow", now);
        Assert(!rejected.IsAccepted
            && rejected.ReasonCode == "AUTHENTICATION_GLOBAL_RATE_LIMIT"
            && rejected.RetryAfter > TimeSpan.Zero,
            "global failure rate limit did not trigger with retry metadata");
    }

    static void RequestQuotaIsClientIsolated()
    {
        var limiter = new AgentAccessRequestLimiter();
        var now = DateTimeOffset.UtcNow;
        var firstClient = new AgentAccessPrincipal(
            "client_1",
            "First",
            new AgentAccessClientLimits(1, 1),
            now);
        var secondClient = new AgentAccessPrincipal(
            "client_2",
            "Second",
            new AgentAccessClientLimits(1, 1),
            now);
        using var first = limiter.TryAcquire(firstClient, now);
        using var firstRejected = limiter.TryAcquire(firstClient, now);
        using var second = limiter.TryAcquire(secondClient, now);
        Assert(first.IsAccepted && !firstRejected.IsAccepted,
            "first client quota did not trigger");
        Assert(second.IsAccepted,
            "one client quota pressure affected another client");
    }

    static void CompletedIdempotencyExpires()
    {
        var store = new BoundedIdempotencyStore(
            lifetime: TimeSpan.FromSeconds(1));
        var now = DateTimeOffset.UtcNow;
        const string key = "completed_key_001";
        _ = store.Begin("client", key, "digest", now);
        store.Complete("client", key, "digest", "{}", 200, now);
        Assert(store.Begin("client", key, "digest", now.AddSeconds(2)).Status
            == IdempotencyBeginStatus.Started,
            "expired completed record did not permit a fresh lease");
    }

    static void IdempotencyIsClientIsolated()
    {
        var store = new BoundedIdempotencyStore();
        var now = DateTimeOffset.UtcNow;
        const string key = "shared_key_00001";
        Assert(store.Begin("client_1", key, "digest_one", now).Status
            == IdempotencyBeginStatus.Started,
            "first client lease did not start");
        Assert(store.Begin("client_2", key, "digest_two", now).Status
            == IdempotencyBeginStatus.Started,
            "second client inherited another client's idempotency record");
        store.Complete("client_1", key, "digest_one", "{\"one\":true}", 200, now);
        Assert(store.Inspect("client_1", key, "digest_one", now).Status
            == IdempotencyBeginStatus.Replay,
            "first client completion was unavailable");
        Assert(store.Inspect("client_2", key, "digest_two", now).Status
            == IdempotencyBeginStatus.InProgress,
            "first client completion changed the second client lease");
    }

    static void PostconditionsVerifyStateFamilies()
    {
        var element = Element() with
        {
            State = Element().State with
            {
                Selected = true,
                ExpandCollapseState = UiExpandCollapseState.Expanded,
                Focused = true,
                RangeValue = 42.5
            }
        };
        var result = UiActionPostconditionEvaluator.Evaluate(
            new UiActionPostcondition(
                ExpectedSelected: true,
                ExpectedExpandCollapseState: UiExpandCollapseState.Expanded,
                ExpectedFocused: true,
                ExpectedRangeValue: 42.5),
            Snapshot(element),
            element);
        Assert(result.Evaluated && result.Satisfied,
            "selection, expansion, focus, or range postcondition failed");
    }

    static void RangePostconditionsEnforceTolerance()
    {
        var element = Element() with
        {
            State = Element().State with { RangeValue = 10.005 }
        };
        var accepted = UiActionPostconditionEvaluator.Evaluate(
            new UiActionPostcondition(
                ExpectedRangeValue: 10,
                RangeTolerance: 0.01),
            Snapshot(element),
            element);
        var rejected = UiActionPostconditionEvaluator.Evaluate(
            new UiActionPostcondition(
                ExpectedRangeValue: 10,
                RangeTolerance: 0.001),
            Snapshot(element),
            element);
        Assert(accepted.Satisfied, "value within tolerance was rejected");
        Assert(!rejected.Satisfied
            && rejected.FailedFields.Contains("rangeValue", StringComparer.Ordinal),
            "value outside tolerance was accepted");
    }

    static void RangePostconditionsRejectNonFiniteActual()
    {
        foreach (var actual in new[]
        {
            double.NaN,
            double.PositiveInfinity,
            double.NegativeInfinity
        })
        {
            var element = Element() with
            {
                State = Element().State with { RangeValue = actual }
            };
            var result = UiActionPostconditionEvaluator.Evaluate(
                new UiActionPostcondition(ExpectedRangeValue: 1),
                Snapshot(element),
                element);
            Assert(!result.Satisfied
                && result.FailedFields.Contains("rangeValue", StringComparer.Ordinal),
                "a non-finite observed range value satisfied the postcondition");
        }
    }

    static void ApprovalDigestBindsExecutableFields()
    {
        var action = new UiActionRequest(
            "snapshot-one",
            "element-one",
            UiActionKind.Toggle,
            "on",
            Confirmed: true);
        var request = new SecureUiActionRequest(
            action,
            new UiActionPostcondition(ExpectedToggleState: UiToggleState.On));
        var variants = new[]
        {
            request with
            {
                Action = action with { SnapshotId = "snapshot-two" }
            },
            request with
            {
                Action = action with { ElementId = "element-two" }
            },
            request with
            {
                Action = action with { Action = UiActionKind.Focus }
            },
            request with
            {
                Action = action with { Value = "off" }
            },
            request with
            {
                Postcondition = new UiActionPostcondition(
                    ExpectedToggleState: UiToggleState.Off)
            }
        };
        var original = AuthorizationRequestDigest.Compute(
            request with { ApprovalId = null });
        Assert(variants.All(variant => !string.Equals(
                original,
                AuthorizationRequestDigest.Compute(
                    variant with { ApprovalId = null }),
                StringComparison.Ordinal)),
            "an executable request-field change preserved the approval digest");
    }

    static void DurableAuditRedactsUntrustedFields()
    {
        var directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "agentaccess-audit-redaction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = System.IO.Path.Combine(directory, "audit.jsonl");
            var secret = new string('s', 43);
            var sink = new RotatingJsonlAuditSink(path);
            sink.Append(Audit(1, secret) with
            {
                ClientId = secret,
                Operation = "/v1/unknown/" + secret,
                ReasonCode = secret,
                TargetHash = secret,
                IdempotencyKeyHash = secret,
                AuditStreamId = secret
            });
            var text = File.ReadAllText(path);
            Assert(!text.Contains(secret, StringComparison.Ordinal),
                "durable audit retained an untrusted secret or request path");
            using var json = JsonDocument.Parse(text);
            Assert(json.RootElement.GetProperty("operation").GetString()
                == "operation.unknown",
                "unknown audit operation was not canonicalized");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    static void DurableAuditRetentionIsBoundedAndOrdered()
    {
        var directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "agentaccess-audit-retention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = System.IO.Path.Combine(directory, "audit.jsonl");
            var sink = new RotatingJsonlAuditSink(
                path,
                maxBytes: 64 * 1024,
                retainedFiles: 2);
            for (var sequence = 1; sequence <= 2_000; sequence++)
            {
                sink.Append(Audit(sequence) with
                {
                    Operation = "actions.execute",
                    ReasonCode = "ACTION_VERIFIED",
                    ErrorCode = null,
                    AuditStreamId = "audit_00000000000000000000000000000000"
                });
            }

            var files = Directory.GetFiles(directory, "audit.jsonl*");
            Assert(files.Length <= 3, "audit retained too many files");
            Assert(!File.Exists(path + ".3"), "audit retained a stale file");
            var orderedFiles = new[] { path + ".2", path + ".1", path }
                .Where(File.Exists)
                .ToArray();
            long previous = 0;
            foreach (var file in orderedFiles)
            {
                foreach (var line in File.ReadLines(file))
                {
                    using var json = JsonDocument.Parse(line);
                    var sequence = json.RootElement
                        .GetProperty("sequence")
                        .GetInt64();
                    Assert(sequence > previous,
                        "rotated JSONL audit sequence was not ordered");
                    previous = sequence;
                }
            }

            Assert(previous == 2_000,
                "the active audit file did not contain the latest event");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
