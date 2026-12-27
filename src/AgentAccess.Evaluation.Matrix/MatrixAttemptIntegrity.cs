using System.Security.Cryptography;
using System.Text;
using AgentAccess.Evaluation.Contracts;

namespace AgentAccess.Evaluation.Matrix;

public static class MatrixAttemptIntegrity
{
    private static readonly string EmptySetHash = Convert.ToHexString(
            SHA256.HashData([]))
        .ToLowerInvariant();

    public static MatrixAttemptLedger CreateLedger(
        string matrixRunId,
        MatrixPlan plan,
        MatrixSufficiencyProfile profile,
        IReadOnlyList<MatrixAttemptRecord> attempts)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(attempts);
        var ordered = Order(attempts);
        var entries = new List<MatrixAttemptEnvelope>(ordered.Length);
        string? previous = null;
        foreach (var attempt in ordered)
        {
            var hash = HashAttempt(previous, attempt);
            entries.Add(new MatrixAttemptEnvelope(previous, hash, attempt));
            previous = hash;
        }
        var ledger = new MatrixAttemptLedger(
            AgentAccessMatrixVersion.Schema,
            matrixRunId,
            plan.PlanId,
            plan.SourceCommitSha,
            plan.SourcePackageId,
            plan.EvaluationSchemaVersion,
            plan.WeightProfileId,
            plan.RecipeCatalogVersion,
            plan.SufficiencyProfileId,
            HashPlan(plan),
            HashProfile(profile),
            entries);
        ValidateLedger(ledger, plan, profile);
        return ledger;
    }

    public static void ValidateLedger(
        MatrixAttemptLedger ledger,
        MatrixPlan plan,
        MatrixSufficiencyProfile profile)
    {
        MatrixValidators.ValidateAttemptLedger(ledger);
        MatrixValidators.ValidatePlan(plan, FixedMatrixRecipeCatalog.Create());
        MatrixValidators.ValidateSufficiencyProfile(profile);
        if (!string.Equals(ledger.MatrixPlanHash, HashPlan(plan), StringComparison.Ordinal)
            || !string.Equals(ledger.SufficiencyProfileHash, HashProfile(profile), StringComparison.Ordinal)
            || !string.Equals(plan.SufficiencyProfileId, profile.ProfileId, StringComparison.Ordinal))
        {
            throw Failure("MATRIX_RESUME_BINDING_INVALID");
        }
        if (!string.Equals(
                ledger.MatrixPlanId,
                plan.PlanId,
                StringComparison.Ordinal)
            || !string.Equals(
                ledger.SourceCommitSha,
                plan.SourceCommitSha,
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                ledger.SourcePackageId,
                plan.SourcePackageId,
                StringComparison.Ordinal)
            || !string.Equals(
                ledger.EvaluationSchemaVersion,
                plan.EvaluationSchemaVersion,
                StringComparison.Ordinal)
            || !string.Equals(
                ledger.WeightProfileId,
                plan.WeightProfileId,
                StringComparison.Ordinal)
            || !string.Equals(
                ledger.RecipeCatalogVersion,
                plan.RecipeCatalogVersion,
                StringComparison.Ordinal)
            || !string.Equals(
                ledger.SufficiencyProfileId,
                plan.SufficiencyProfileId,
                StringComparison.Ordinal))
        {
            throw Failure("MATRIX_RESUME_BINDING_INVALID");
        }

        string? previous = null;
        foreach (var entry in ledger.Entries)
        {
            var expected = HashAttempt(previous, entry.Attempt);
            if (!string.Equals(
                    entry.PreviousAttemptHash,
                    previous,
                    StringComparison.OrdinalIgnoreCase)
                || !string.Equals(
                    entry.AttemptHash,
                    expected,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw Failure("MATRIX_ATTEMPT_HASH_INVALID");
            }
            previous = expected;
        }
    }

    public static string ComputeSetHash(
        IReadOnlyList<MatrixAttemptRecord> attempts)
    {
        ArgumentNullException.ThrowIfNull(attempts);
        var ordered = Order(attempts);
        string? previous = null;
        foreach (var attempt in ordered)
        {
            previous = HashAttempt(previous, attempt);
        }
        return previous ?? EmptySetHash;
    }

    public static IReadOnlyList<MatrixAttemptRecord> ReadAttempts(
        MatrixAttemptLedger ledger,
        MatrixPlan plan,
        MatrixSufficiencyProfile profile)
    {
        ValidateLedger(ledger, plan, profile);
        return ledger.Entries.Select(value => value.Attempt).ToArray();
    }

    // Versioned canonical JSON: typed complete records include defaults, properties have
    // ordinal names, arrays retain their validated order, and plan time is normalized to UTC.
    public static string HashPlan(MatrixPlan plan)
    {
        MatrixValidators.ValidatePlan(plan, FixedMatrixRecipeCatalog.Create());
        return CanonicalHash("matrix-plan-1.1", plan with { CreatedAtUtc = plan.CreatedAtUtc.ToUniversalTime() });
    }

    public static string HashProfile(MatrixSufficiencyProfile profile)
    {
        MatrixValidators.ValidateSufficiencyProfile(profile);
        return CanonicalHash("matrix-sufficiency-profile-1", profile);
    }

    private static string CanonicalHash<T>(string domain, T value)
    {
        using var document = System.Text.Json.JsonDocument.Parse(EvaluationJson.Serialize(value));
        using var stream = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            WriteCanonical(writer, document.RootElement);
        }
        var prefix = Encoding.UTF8.GetBytes(domain + "\n");
        var bytes = stream.ToArray();
        return Convert.ToHexString(SHA256.HashData(prefix.Concat(bytes).ToArray())).ToLowerInvariant();
    }

    private static void WriteCanonical(System.Text.Json.Utf8JsonWriter writer, System.Text.Json.JsonElement value)
    {
        if (value.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                writer.WritePropertyName(property.Name);
                WriteCanonical(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) WriteCanonical(writer, item);
            writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }

    private static string HashAttempt(
        string? previous,
        MatrixAttemptRecord attempt)
    {
        var prefix = Encoding.ASCII.GetBytes(previous ?? string.Empty);
        var document = EvaluationJson.Serialize(attempt);
        var input = new byte[prefix.Length + 1 + document.Length];
        prefix.CopyTo(input, 0);
        document.CopyTo(input, prefix.Length + 1);
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    }

    private static MatrixAttemptRecord[] Order(
        IEnumerable<MatrixAttemptRecord> attempts) => attempts
        .OrderBy(value => value.ApplicationAlias, StringComparer.Ordinal)
        .ThenBy(value => value.Warmup ? 0 : 1)
        .ThenBy(value => value.AttemptNumber)
        .ThenBy(value => value.AttemptId, StringComparer.Ordinal)
        .ToArray();

    private static MatrixContractException Failure(string code) => new(
        code,
        "The matrix attempt ledger violates its integrity binding.");
}
