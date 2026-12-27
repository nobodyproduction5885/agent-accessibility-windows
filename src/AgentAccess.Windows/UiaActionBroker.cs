using System.Windows.Automation;
using AgentAccess.Core;

namespace AgentAccess.Windows;

// The provider owns registry lookup; only its child may perform non-Focus mutation.
internal sealed class UiaActionBroker
{
    private readonly UiaElementRegistry _registry;
    private readonly UiaOperationExecutor _executor;

    internal UiaActionBroker(UiaElementRegistry registry, UiaOperationExecutor executor)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    }

    internal Task<NativeActionPreparation> PrepareNativeAsync(
        UiActionRequest request, CancellationToken cancellationToken) =>
        _executor.ExecuteAsync(() =>
        {
            var failure = Lookup(request, out var registered);
            if (failure is not null) return new NativeActionPreparation(null, failure);
            if (request.Action == UiActionKind.Focus || !Enum.IsDefined(request.Action))
                return new NativeActionPreparation(null, Fail(request, "INVALID_ARGUMENT",
                    "The native action request is invalid."));
            var binding = registered!.ToActionBinding();
            return binding.HasStableMutationIdentity
                ? new NativeActionPreparation(binding, null)
                : new NativeActionPreparation(null, Fail(request, "UNSTABLE_ELEMENT_ID",
                    "The captured native identity is incomplete."));
        }, cancellationToken);

    internal Task<UiActionResult> ExecuteFocusAsync(
        UiActionRequest request, CancellationToken cancellationToken) =>
        _executor.ExecuteAsync(() =>
        {
            var failure = Lookup(request, out var registered);
            if (failure is not null) return failure;
            if (request.Action != UiActionKind.Focus)
                return Fail(request, "UNSUPPORTED_ACTION", "This route accepts explicit Focus only.");
            // Hold the exact captured COM reference only in its owning process.
            _registry.Invalidate();
            try
            {
                registered!.Element.SetFocus();
                return Success(request, "Focus moved to the explicitly requested target element.");
            }
            catch (ElementNotAvailableException)
            {
                return Fail(request, "STALE_ELEMENT", "The captured focus target is unavailable.");
            }
            catch (Exception)
            {
                return Fail(request, "PROVIDER_FAILURE", "The explicit Focus operation failed.");
            }
        }, cancellationToken);

    private UiActionResult? Lookup(UiActionRequest request, out UiaRegisteredElement? registered)
    {
        ArgumentNullException.ThrowIfNull(request);
        registered = null;
        if (request.SchemaVersion != AgentAccessVersion.UiActionRequestSchema)
            return Fail(request, "SCHEMA_MISMATCH", "The action schema is unsupported.");
        var lookup = _registry.TryGet(request.SnapshotId, request.ElementId, out registered);
        return lookup switch
        {
            UiaElementLookupStatus.SnapshotMismatch => Fail(request, "STALE_SNAPSHOT",
                "The action registry belongs to another snapshot."),
            UiaElementLookupStatus.ElementNotFound => Fail(request, "ELEMENT_NOT_FOUND",
                "The exact snapshot-bound element is absent."),
            _ => null
        };
    }

    internal static UiActionResult Success(UiActionRequest request, string message) =>
        new(true, request.SnapshotId, request.ElementId, request.Action, message);

    internal static UiActionResult Fail(UiActionRequest request, string code, string message) =>
        new(false, request.SnapshotId, request.ElementId, request.Action, message, code);
}

internal sealed record NativeActionPreparation(UiNativeActionBinding? Binding, UiActionResult? Failure);
