using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    public static int Run()
    {
        var tests = new List<(string Name, Action Run)>
        {
            ("Credential hashes verify and reject wrong secrets", CredentialHashesVerify),
            ("Credential hashes require strong secrets", CredentialHashesRequireStrength),
            ("Bootstrap creates owner and all-capability grant", BootstrapCreatesOwner),
            ("Bootstrap is one-time", BootstrapIsOneTime),
            ("Client secret is not stored in plaintext", ClientSecretIsNotStored),
            ("Disabled clients cannot authenticate", DisabledClientsCannotAuthenticate),
            ("Client secret rotation invalidates the old secret", ClientSecretRotationInvalidatesOld),
            ("Expired clients cannot authenticate", ExpiredClientsCannotAuthenticate),
            ("Established store deletion fails closed", EstablishedStoreDeletionFailsClosed),
            ("Allow grants authorize matching capability", AllowGrantAuthorizes),
            ("Deny grants override allow grants", DenyOverridesAllow),
            ("Missing grants fail closed", MissingGrantDenies),
            ("Expired grants do not authorize", ExpiredGrantDenies),
            ("Process scopes are case-insensitive exact matches", ProcessScopeMatches),
            ("Window title scopes support bounded globs", TitleScopeGlobMatches),
            ("Handle scopes match only exact handles", HandleScopeMatches),
            ("Element scopes match role automation ID and class", ElementScopeMatches),
            ("Supplied empty scopes are rejected", EmptyScopesAreRejected),
            ("Sensitive grant can require approval", SensitiveGrantRequiresApproval),
            ("Mutating grant can require approval", MutatingGrantRequiresApproval),
            ("Read capability never requires action approval", ReadDoesNotRequireApproval),
            ("Approval requests are reused by digest", ApprovalRequestsAreReused),
            ("Approval decisions are one-shot", ApprovalIsOneShot),
            ("Approval binding rejects other clients", ApprovalRejectsOtherClient),
            ("Requesting clients cannot decide their own approvals", ApprovalRejectsSelfDecision),
            ("Pending approvals are not evicted at capacity", PendingApprovalsAreNotEvicted),
            ("Expired approvals cannot be consumed", ExpiredApprovalCannotBeConsumed),
            ("Authentication limiter enforces identity rate", AuthenticationLimiterEnforcesRate),
            ("Authentication limiter enforces global concurrency", AuthenticationLimiterEnforcesConcurrency),
            ("Request limiter enforces rate", RequestLimiterEnforcesRate),
            ("Request limiter enforces concurrency", RequestLimiterEnforcesConcurrency),
            ("Idempotency replays completed results", IdempotencyReplays),
            ("Idempotency conflicts on digest mismatch", IdempotencyConflicts),
            ("Idempotency blocks in-progress duplicates", IdempotencyBlocksInProgress),
            ("Idempotency abandon permits retry", IdempotencyAbandonPermitsRetry),
            ("Idempotency inspection does not create a lease", IdempotencyInspectDoesNotCreate),
            ("In-progress idempotency records are not evicted", IdempotencyInProgressIsNotEvicted),
            ("Audit journal is bounded and reports cursor gaps", AuditJournalIsBounded),
            ("Audit records carry a per-process stream identifier", AuditRecordsHaveStreamId),
            ("Audit sink rotates JSONL files", AuditSinkRotates),
            ("Postconditions verify value and toggle", PostconditionsVerify),
            ("Postconditions fail closed without a target", PostconditionsFailClosed),
            ("Postcondition fallback rejects ambiguous elements", PostconditionsRejectAmbiguousFallback),
            ("Store round-trips clients and grants", StoreRoundTrips),
            ("Corrupt stores fail closed", CorruptStoreFailsClosed),
            ("Authorization JSON rejects unknown members", JsonRejectsUnknownMembers),
            ("Authorization JSON requires schema versions", JsonRequiresSchemaVersions),
            ("Capability enums serialize as camel-case text", CapabilityEnumsAreText),
            ("Audit hashes are deterministic and truncated", AuditHashesAreDeterministic),
            ("Established store deletion remains closed across restart", EstablishedStoreDeletionAcrossRestartFailsClosed),
            ("Stores reject excessive PBKDF2 iterations", StoreRejectsExcessivePbkdf2Iterations),
            ("Stores reject missing required grant fields", StoreRejectsMissingGrantFields),
            ("Stores reject unsupported schemas", StoreRejectsUnsupportedSchema),
            ("Stores reject duplicate JSON properties", StoreRejectsDuplicateJsonProperties),
            ("Stores reject duplicate record identifiers", StoreRejectsDuplicateIdentifiers),
            ("Stores reject grants with missing client references", StoreRejectsMissingClientReferences),
            ("Stores reject partial documents", StoreRejectsPartialDocuments),
            ("Unreadable stores fail closed", UnreadableStoreFailsClosed),
            ("Store write failures fail closed", StoreWriteFailureFailsClosed),
            ("Mixed blank and invalid scope entries are rejected", MixedInvalidScopesAreRejected),
            ("Every element scope dimension denies mismatches", ElementScopeMismatchesDeny),
            ("Approved approvals expire before consumption", ApprovedApprovalCannotBeConsumedAfterExpiry),
            ("Approval consumption enforces request digest", ApprovalRejectsDifferentDigest),
            ("Approval digests bind every executable request field", ApprovalDigestBindsExecutableFields),
            ("Successful authentication does not consume failure quota", SuccessfulAuthenticationDoesNotConsumeFailureQuota),
            ("Authentication limiter enforces global failure rate", AuthenticationLimiterEnforcesGlobalFailureRate),
            ("Request quotas are isolated by client", RequestQuotaIsClientIsolated),
            ("Completed idempotency records expire", CompletedIdempotencyExpires),
            ("Idempotency records are isolated by client", IdempotencyIsClientIsolated),
            ("Postconditions verify selection expansion focus and range", PostconditionsVerifyStateFamilies),
            ("Range postconditions enforce tolerance", RangePostconditionsEnforceTolerance),
            ("Range postconditions reject non-finite observed values", RangePostconditionsRejectNonFiniteActual),
            ("Durable audit redacts untrusted fields", DurableAuditRedactsUntrustedFields),
            ("Durable audit retention is bounded and ordered", DurableAuditRetentionIsBoundedAndOrdered),
        };

        var failures = 0;
        foreach (var (name, run) in tests)
        {
            try
            {
                run();
                Console.WriteLine($"PASS  {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FAIL  {name}: {ex.Message}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{tests.Count - failures}/{tests.Count} authorization self-tests passed.");
        return failures == 0 ? 0 : 1;
    }
}
