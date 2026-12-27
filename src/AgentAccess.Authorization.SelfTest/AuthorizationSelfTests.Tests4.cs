using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static void RequestLimiterEnforcesConcurrency()
    {
        var limiter = new AgentAccessRequestLimiter();
        var principal = new AgentAccessPrincipal(
            "client_1",
            "Test",
            new AgentAccessClientLimits(10, 1),
            DateTimeOffset.UtcNow);
        using var first = limiter.TryAcquire(principal, DateTimeOffset.UtcNow);
        using var second = limiter.TryAcquire(principal, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert(first.IsAccepted, "first request rejected");
        Assert(!second.IsAccepted && second.ReasonCode == "REQUEST_CONCURRENCY_LIMIT",
            "concurrency limit did not trigger");
    }

    static void IdempotencyReplays()
    {
        var store = new BoundedIdempotencyStore();
        var now = DateTimeOffset.UtcNow;
        var first = store.Begin("client", new string('k', 16), "digest", now);
        Assert(first.Status == IdempotencyBeginStatus.Started, "lease did not start");
        store.Complete("client", new string('k', 16), "digest", "{\"ok\":true}", 200, now);
        var replay = store.Begin("client", new string('k', 16), "digest", now);
        Assert(replay.Status == IdempotencyBeginStatus.Replay, "result did not replay");
        Assert(replay.StatusCode == 200 && replay.ResponseJson == "{\"ok\":true}",
            "replay payload changed");
    }

    static void IdempotencyConflicts()
    {
        var store = new BoundedIdempotencyStore();
        var now = DateTimeOffset.UtcNow;
        _ = store.Begin("client", new string('k', 16), "one", now);
        var conflict = store.Begin("client", new string('k', 16), "two", now);
        Assert(conflict.Status == IdempotencyBeginStatus.Conflict,
            "digest mismatch did not conflict");
    }

    static void IdempotencyBlocksInProgress()
    {
        var store = new BoundedIdempotencyStore();
        var now = DateTimeOffset.UtcNow;
        _ = store.Begin("client", new string('k', 16), "digest", now);
        var duplicate = store.Begin("client", new string('k', 16), "digest", now);
        Assert(duplicate.Status == IdempotencyBeginStatus.InProgress,
            "in-progress duplicate was not blocked");
    }

    static void IdempotencyAbandonPermitsRetry()
    {
        var store = new BoundedIdempotencyStore();
        var key = new string('k', 16);
        var now = DateTimeOffset.UtcNow;
        _ = store.Begin("client", key, "digest", now);
        store.Abandon("client", key, "digest");
        Assert(store.Begin("client", key, "digest", now).Status ==
            IdempotencyBeginStatus.Started, "abandoned lease did not retry");
    }

    static void IdempotencyInspectDoesNotCreate()
    {
        var store = new BoundedIdempotencyStore();
        var key = new string('k', 16);
        var now = DateTimeOffset.UtcNow;
        Assert(store.Inspect("client", key, "digest", now).Status
            == IdempotencyBeginStatus.Started, "new key inspection was not empty");
        Assert(store.Begin("client", key, "digest", now).Status
            == IdempotencyBeginStatus.Started, "inspection created a lease");
    }

    static void IdempotencyInProgressIsNotEvicted()
    {
        var store = new BoundedIdempotencyStore(
            capacity: 32,
            lifetime: TimeSpan.FromSeconds(1));
        var now = DateTimeOffset.UtcNow;
        for (var index = 0; index < 32; index++)
        {
            var key = $"key_{index:D12}";
            Assert(key.Length >= 16, "test key is too short");
            _ = store.Begin("client", key, $"digest_{index}", now);
        }

        Expect<InvalidOperationException>(() =>
            store.Begin(
                "client",
                "key_overflow_0001",
                "digest_overflow",
                now));
        Assert(store.Inspect(
            "client",
            "key_000000000000",
            "digest_0",
            now.AddMinutes(1)).Status == IdempotencyBeginStatus.InProgress,
            "an in-progress record was evicted or expired");
    }

    static void AuditJournalIsBounded()
    {
        var journal = new AuthorizationAuditJournal(capacity: 100);
        for (var index = 0; index < 120; index++)
        {
            journal.Append(sequence => Audit(sequence));
        }

        var page = journal.Read(0, 1000);
        Assert(page.Events.Count == 100, "audit journal did not remain bounded");
        Assert(page.CursorGap, "stale audit cursor did not report a gap");
        Assert(page.Events[0].Sequence == 21, "unexpected earliest sequence");
    }

    static void AuditRecordsHaveStreamId()
    {
        var journal = new AuthorizationAuditJournal();
        var record = journal.Append(sequence => Audit(sequence));
        Assert(record.AuditStreamId.StartsWith(
            "audit_",
            StringComparison.Ordinal), "audit stream ID was not assigned");
    }

    static void AuditSinkRotates()
    {
        var directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "agentaccess-audit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = System.IO.Path.Combine(directory, "audit.jsonl");
            var sink = new RotatingJsonlAuditSink(path, maxBytes: 64 * 1024, retainedFiles: 2);
            var journal = new AuthorizationAuditJournal(sink: sink);
            for (var index = 0; index < 1000; index++)
            {
                journal.Append(sequence => Audit(sequence, new string('x', 200)));
            }

            Assert(File.Exists(path), "active audit file missing");
            Assert(File.Exists(path + ".1"), "audit rotation did not occur");
            Expect<ArgumentException>(() =>
                new RotatingJsonlAuditSink(
                    System.IO.Path.Combine(directory, "audit.log")));

            var blockingFile = System.IO.Path.Combine(directory, "blocked");
            File.WriteAllText(blockingFile, "not a directory");
            var degraded = new AuthorizationAuditJournal(
                sink: new RotatingJsonlAuditSink(
                    System.IO.Path.Combine(blockingFile, "audit.jsonl")));
            _ = degraded.Append(sequence => Audit(sequence));
            Assert(!degraded.DurableSinkHealthy
                && degraded.DurableSinkErrorCode == "AUDIT_SINK_WRITE_FAILED",
                "durable audit failure was not surfaced without losing in-memory audit");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
