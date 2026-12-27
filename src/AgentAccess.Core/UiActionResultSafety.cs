namespace AgentAccess.Core;

/// <summary>Closed action status vocabulary; provider diagnostic text is never forwarded.</summary>
public static class UiActionResultSafety
{
    private static readonly HashSet<string> SafeCodes = new(StringComparer.Ordinal)
    {
        "WINDOWS_REQUIRED", "UNSTABLE_ELEMENT_ID", "UIA2_REQUIRED",
        "AUTO_FOCUS_DISABLE_FAILED", "TARGET_NOT_FOUND", "TARGET_IDENTITY_CHANGED",
        "ELEMENT_NOT_FOUND", "ELEMENT_LIMIT_EXCEEDED", "SCROLL_ROOT_ID_UNAVAILABLE",
        "SCROLL_ANCESTOR_BOUNDARY_UNRESOLVED", "FOREGROUND_CHANGED",
        "ACTION_OUTCOME_UNKNOWN", "PROVIDER_FAILURE", "VALUE_REQUIRED",
        "PATTERN_UNAVAILABLE", "READ_ONLY", "INVALID_RANGE", "OUT_OF_RANGE",
        "INVALID_TOGGLE_STATE", "LEAF_NODE", "NOT_SCROLLABLE", "POSTCONDITION_FAILED",
        "UNSUPPORTED_ACTION", "SCHEMA_MISMATCH", "STALE_SNAPSHOT", "STALE_ELEMENT",
        "INVALID_OPERATION", "INVALID_ARGUMENT", "ACTION_FAILED",
        "PROVIDER_GENERATION_STALE", "PROVIDER_ACTION_AUTHORITY_REVOKED"
    };

    public static UiActionResult Redact(UiActionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var code = result.Succeeded ? null
            : result.ErrorCode is { } known && SafeCodes.Contains(known)
                ? known : "PROVIDER_FAILURE";
        var message = code switch
        {
            null => "The semantic provider operation completed; fresh verification is a separate outcome.",
            "FOREGROUND_CHANGED" => "Foreground safety failed. The action authority is revoked and the dispatched outcome may be uncertain.",
            "ACTION_OUTCOME_UNKNOWN" => "The dispatched outcome could not be verified. Do not retry with a different idempotency key.",
            _ => "The semantic provider operation was rejected or could not be safely completed."
        };
        return result with { ErrorCode = code, Message = message };
    }
}
