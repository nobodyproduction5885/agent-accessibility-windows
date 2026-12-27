using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static void PostconditionsVerify()
    {
        var element = Element(
            value: "done",
            toggle: UiToggleState.On);
        var snapshot = Snapshot(element);
        var result = UiActionPostconditionEvaluator.Evaluate(
            new UiActionPostcondition(
                ExpectedValue: "done",
                ExpectedToggleState: UiToggleState.On),
            snapshot,
            element);
        Assert(result.Evaluated && result.Satisfied, "valid postcondition failed");
    }

    static void PostconditionsFailClosed()
    {
        var result = UiActionPostconditionEvaluator.Evaluate(
            new UiActionPostcondition(ExpectedFocused: true),
            snapshot: null,
            preActionElement: null);
        Assert(result.Evaluated && !result.Satisfied,
            "missing target satisfied postcondition");
    }

    static void PostconditionsRejectAmbiguousFallback()
    {
        var pre = Element() with { Id = "old_id" };
        var first = Element() with { Id = "new_1" };
        var second = Element() with { Id = "new_2" };
        var snapshot = Snapshot(first) with
        {
            Elements = new[] { first, second }
        };
        var result = UiActionPostconditionEvaluator.Evaluate(
            new UiActionPostcondition(ExpectedValue: "value"),
            snapshot,
            pre);
        Assert(result.Evaluated && !result.Satisfied
            && result.ErrorCode == "POSTCONDITION_TARGET_UNAVAILABLE",
            "ambiguous fallback selected an arbitrary element");
    }

    static void StoreRoundTrips()
    {
        using var fixture = Fixture.Create();
        var owner = fixture.Service.BootstrapOwner("Owner");
        var client = fixture.Service.CreateClient(
            new CreateAgentAccessClientRequest("Reader"));
        _ = fixture.Service.CreateGrant(new CreateAgentAccessGrantRequest(
            client.ClientId,
            AuthorizationEffect.Allow,
            AgentAccessCapability.WindowsRead));
        var reloaded = new JsonAuthorizationStore(fixture.Store.Path);
        Assert(reloaded.Snapshot().Clients.Count == 2, "client round-trip failed");
        Assert(reloaded.Snapshot().Grants.Count == 2, "grant round-trip failed");
        Assert(fixture.Service.Authenticate(
            owner.ClientId,
            owner.Secret,
            DateTimeOffset.UtcNow) is not null, "owner changed during round-trip");
        Expect<ArgumentException>(() => new JsonAuthorizationStore(
            System.IO.Path.Combine(fixture.Directory, "authorization.txt")));
    }

    static void CorruptStoreFailsClosed()
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "agentaccess-corrupt-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{bad");
        try
        {
            Expect<AuthorizationStoreException>(() => new JsonAuthorizationStore(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    static void JsonRejectsUnknownMembers()
    {
        const string json =
            "{\"displayName\":\"x\",\"unknown\":1,\"schemaVersion\":\"1.0\"}";
        Expect<JsonException>(() =>
            JsonSerializer.Deserialize<CreateAgentAccessClientRequest>(
                json,
                AuthorizationJson.CreateOptions()));
    }

    static void JsonRequiresSchemaVersions()
    {
        const string client =
            "{\"displayName\":\"x\"}";
        const string action =
            "{\"action\":{\"schemaVersion\":\"1.0\",\"snapshotId\":\"snap_1\",\"elementId\":\"ui_1\",\"action\":\"focus\",\"confirmed\":false}}";
        Expect<JsonException>(() =>
            JsonSerializer.Deserialize<CreateAgentAccessClientRequest>(
                client,
                AuthorizationJson.CreateOptions()));
        Expect<JsonException>(() =>
            JsonSerializer.Deserialize<SecureUiActionRequest>(
                action,
                AuthorizationJson.CreateOptions()));
    }

    static void CapabilityEnumsAreText()
    {
        var json = JsonSerializer.Serialize(
            AgentAccessCapability.WindowsRead,
            AuthorizationJson.CreateOptions());
        Assert(json == "\"windowsRead\"", "capability enum was not camel-case text");
    }

    static void AuditHashesAreDeterministic()
    {
        var first = AgentAccessCredentialHasher.HashForAudit("secret");
        var second = AgentAccessCredentialHasher.HashForAudit("secret");
        Assert(first == second, "audit hash is not deterministic");
        Assert(first.Length == 24, "audit hash is not a 96-bit prefix");
    }
}
