using System.Text.Json;
using AgentAccess.Core;
using AgentAccess.Policy;
using AgentAccess.Provider.Protocol;

internal static class ActionWorkerContractTests
{
    internal static async Task RunAsync()
    {
        var sourceIds = new[] { 42, 17 };
        var binding = new UiNativeActionBinding(17, 18, 19, sourceIds, [1, 2]);
        sourceIds[0] = -1;
        Require(binding.RootRuntimeId[0] == 42, "Binding retained a mutable source array.");
        Require(binding.RootRuntimeId is not int[], "Binding exposes mutable runtime IDs.");
        var action = new UiActionRequest("snapshot", "element", UiActionKind.SetValue, "synthetic", true);
        var request = new ActionWorkerRequest(ActionWorkerProtocol.Version, action, binding,
            new string('a', 64), new ActionWorkerWitness(20, 0, 0), string.Empty);
        request = Seal(request);
        ActionWorkerProtocol.Validate(request);
        var copy = JsonSerializer.Deserialize<ActionWorkerRequest>(
            JsonSerializer.Serialize(request, ProviderJson.CreateOptions()), ProviderJson.CreateOptions())!;
        ActionWorkerProtocol.Validate(copy);
        Reject(() => ActionWorkerProtocol.Validate(request with { Action = action with { Value = "changed" } }));
        Reject(() => ActionWorkerProtocol.Validate(Seal(request with { Action = action with { Action = UiActionKind.Focus } })));
        Reject(() => ActionWorkerProtocol.Validate(Seal(request with { Binding = new UiNativeActionBinding(0, 18, 19, [1], [2]) })));
        Reject(() => ActionWorkerProtocol.Validate(Seal(request with { Binding = new UiNativeActionBinding(17, 18, 0, [1], [2]) })));
        Reject(() => ActionWorkerProtocol.Validate(Seal(request with { Binding = new UiNativeActionBinding(17, 18, 19, new int[65], [2]) })));
        Reject(() => ActionWorkerProtocol.Validate(Seal(request with { Witness = new ActionWorkerWitness(0, 0, 0) })));
        var nonce = ActionWorkerProtocol.NewNonce();
        var envelope = ProviderEnvelope.Create(ProviderMessageKind.Request, "request", 7,
            ProviderOperation.ExecuteAction, request, nonce);
        ActionWorkerProtocol.ValidateEnvelope(envelope, ProviderMessageKind.Request, 7, nonce, "request");
        Reject(() => ActionWorkerProtocol.ValidateEnvelope(envelope, ProviderMessageKind.Request, 8, nonce, "request"));
        Reject(() => ActionWorkerProtocol.ValidateEnvelope(envelope, ProviderMessageKind.Request, 7, new string('0', 64), "request"));
        Reject(() => ActionWorkerProtocol.ValidateEnvelope(envelope, ProviderMessageKind.Request, 7, nonce, "different"));
        using var stream = new MemoryStream();
        await ProviderFrameCodec.WriteAsync(stream, envelope, ActionWorkerProtocol.MaximumFrameBytes);
        stream.Position = 0;
        Require((await ProviderFrameCodec.ReadAsync(stream, ActionWorkerProtocol.MaximumFrameBytes))!.RequestId == "request",
            "Action frame round trip failed.");
        var safe = UiActionResultSafety.Redact(new UiActionResult(true, action.SnapshotId, action.ElementId, action.Action, ""));
        var result = new ActionWorkerResult(ActionWorkerProtocol.Version, request.Digest, safe, true, 1);
        ActionWorkerProtocol.ValidateResult(result, request);
        Reject(() => ActionWorkerProtocol.ValidateResult(result with { RegistryConsumed = false }, request));
        Reject(() => ActionWorkerProtocol.ValidateResult(result with { Result = safe with { ElementId = "different" } }, request));
        Reject(() => ActionWorkerProtocol.ValidateResult(result with { Result = safe with { Message = "provider text" } }, request));
        Reject(() => ActionWorkerProtocol.ValidateResult(result with { DurationMs = double.NaN }, request));
        ConfirmationMatchesHostPolicy(request);
        Console.WriteLine("PASS action worker immutable binding, digest, identity, strict frame, redaction and host confirmation mapping");
    }

    private static void ConfirmationMatchesHostPolicy(ActionWorkerRequest sample)
    {
        var element = new UiElement("element", null, "test", "Neutral", null,
            "Neutral", "Neutral", "Neutral", "Neutral", new UiBounds(0, 0, 1, 1),
            new UiElementState(true, false, false, false, false, false, RangeMinimum: 0, RangeMaximum: 100),
            [], Enum.GetValues<UiActionKind>(), [], 0, 1, 1, [1], "fixture");
        var snapshot = new UiSnapshot("snapshot", DateTimeOffset.UtcNow,
            new UiWindow("element", "Neutral", 1, "Synthetic", 1), null, [element], false, 1, 10);
        foreach (var action in Enum.GetValues<UiActionKind>().Where(value => value != UiActionKind.Focus))
            foreach (var confirmed in new[] { false, true })
            {
                var value = action switch
                {
                    UiActionKind.SetValue => "synthetic",
                    UiActionKind.SetRangeValue => "1",
                    UiActionKind.Toggle => "on",
                    _ => null
                };
                var request = new UiActionRequest("snapshot", "element", action, value, confirmed);
                var decision = new DefaultUiActionPolicy().Evaluate(new UiActionContext(true,
                    request, snapshot, element, snapshot.Id));
                var childRequest = Seal(sample with { Action = request });
                if (decision.Decision == UiPolicyDecisionKind.Allow) ActionWorkerProtocol.Validate(childRequest);
                else Reject(() => ActionWorkerProtocol.Validate(childRequest));
            }
    }

    private static ActionWorkerRequest Seal(ActionWorkerRequest value) =>
        value with { Digest = ActionWorkerProtocol.Digest(value) };

    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (ProviderProtocolException) { return; }
        throw new InvalidOperationException("An invalid action-worker contract was accepted.");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
