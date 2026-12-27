using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.DeveloperView;

public static class AgentViewDiagnosticExporter
{
    private static readonly JsonSerializerOptions Json =
        AgentAccessJson.CreateOptions(writeIndented: true);

    public static AgentViewDiagnosticBundle CreateBundle(
        UiSnapshot snapshot,
        IReadOnlyList<AgentViewDiagnostic> diagnostics,
        ProviderHealthSnapshot? providerHealth = null,
        AgentViewSnapshotComparison? comparison = null,
        AgentViewExportOptions? options = null,
        DateTimeOffset? createdAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(diagnostics);
        options ??= new AgentViewExportOptions();
        var maximumElements = Math.Clamp(options.MaxElements, 1, 50_000);
        var maximumDiagnostics = Math.Clamp(options.MaxDiagnostics, 1, 50_000);
        var maximumChanges = Math.Clamp(options.MaxChanges, 1, 50_000);
        var elements = snapshot.Elements
            .Take(maximumElements)
            .Select(element => ExportElement(element, options))
            .ToArray();
        var safeComparison = comparison is null
            ? null
            : comparison with
            {
                Changes = comparison.Changes.Take(maximumChanges).ToArray(),
                Truncated = comparison.Truncated
                    || comparison.Changes.Count > maximumChanges
            };
        var included = new List<string>
        {
            "versions",
            "timestamps",
            "targetProcessName",
            "hashedTargetIdentity",
            "snapshotMetadata",
            "normalizedRoleStateBoundsPatternsActions",
            "hashedElementIdentity",
            "diagnostics",
            "providerHealth",
            "snapshotComparison"
        };
        if (options.IncludeElementNames)
        {
            included.Add("nonPasswordElementNames");
        }
        if (options.IncludeElementValues)
        {
            included.Add("nonPasswordElementValues");
        }

        var excluded = new List<string>
        {
            "clientCredentials",
            "authorizationStore",
            "approvalNotes",
            "durableAuditPayload",
            "windowTitles",
            "passwordValues",
            "screenshots",
            "ocrText",
            "rawUiaObjects",
            "rawRuntimeIds",
            "stackTraces",
            "unrelatedEnvironmentData"
        };
        if (!options.IncludeElementNames)
        {
            excluded.Add("elementNames");
        }
        if (!options.IncludeElementValues)
        {
            excluded.Add("elementValues");
        }

        return new AgentViewDiagnosticBundle(
            AgentAccessVersion.Product,
            AgentAccessVersion.UiSnapshotSchema,
            createdAtUtc ?? DateTimeOffset.UtcNow,
            snapshot.Window.ProcessName ?? "unknown",
            Hash(
                (snapshot.Window.ProcessName ?? string.Empty)
                + "\n"
                + snapshot.Window.NativeWindowHandle.ToString(
                    System.Globalization.CultureInfo.InvariantCulture)),
            snapshot.Id,
            snapshot.CapturedAtUtc,
            snapshot.Elements.Count,
            snapshot.Truncated,
            providerHealth,
            elements,
            diagnostics.Take(maximumDiagnostics).ToArray(),
            safeComparison,
            included,
            excluded,
            snapshot.Elements.Count > maximumElements
                || diagnostics.Count > maximumDiagnostics
                || comparison?.Changes.Count > maximumChanges);
    }

    public static string Serialize(AgentViewDiagnosticBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return JsonSerializer.Serialize(bundle, Json);
    }

    private static AgentViewExportElement ExportElement(
        UiElement element,
        AgentViewExportOptions options) =>
        new(
            element.Id,
            element.ParentId,
            element.Role,
            element.Depth,
            element.State,
            element.SupportedPatterns,
            element.SupportedActions,
            element.Bounds,
            !string.IsNullOrWhiteSpace(element.Name),
            element.Value is not null,
            element.State.Password,
            Hash(element.Fingerprint),
            options.IncludeElementNames && !element.State.Password
                ? Bound(element.Name, 512)
                : null,
            options.IncludeElementValues && !element.State.Password
                ? Bound(element.Value, 1024)
                : null);

    private static string? Bound(string? value, int maximum)
    {
        if (value is null)
        {
            return null;
        }

        return value.Length <= maximum
            ? value
            : value[..maximum];
    }

    private static string Hash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes.AsSpan(0, 12)).ToLowerInvariant();
    }
}
