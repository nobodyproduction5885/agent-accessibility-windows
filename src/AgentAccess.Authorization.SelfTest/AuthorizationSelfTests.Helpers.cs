using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static AgentAccessAuditEvent Audit(long sequence, string? error = null) =>
        new(
            sequence,
            DateTimeOffset.UtcNow,
            "client",
            "test",
            AgentAccessCapability.WindowsRead,
            AuthorizationAuditOutcome.Allowed,
            "ALLOW",
            "sample",
            "hash",
            null,
            null,
            error,
            1,
            null);

    static UiElement Element(
        string value = "value",
        UiToggleState? toggle = null) =>
        new(
            "ui_1",
            null,
            "button",
            "Synthetic",
            value,
            "SyntheticButton",
            "Button",
            "WPF",
            "button",
            new UiBounds(0, 0, 10, 10),
            new UiElementState(
                Enabled: true,
                Offscreen: false,
                Focused: false,
                KeyboardFocusable: true,
                Password: false,
                ReadOnly: false,
                ToggleState: toggle),
            Array.Empty<string>(),
            new[] { UiActionKind.Invoke },
            Array.Empty<string>(),
            0,
            1,
            42,
            Array.Empty<int>(),
            "fingerprint");

    static UiSnapshot Snapshot(UiElement element) =>
        new(
            "snap_1",
            DateTimeOffset.UtcNow,
            new UiWindow(element.Id, "Synthetic", 1, "sample", 42),
            null,
            new[] { element },
            false,
            10,
            100);

    static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    static void Expect<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Expected {typeof(TException).Name}.");
    }

    sealed class Fixture : IDisposable
    {
        private Fixture(string directory)
        {
            Directory = directory;
            Store = new JsonAuthorizationStore(
                System.IO.Path.Combine(directory, "authorization.json"));
            Service = new AgentAccessAuthorizationService(Store);
        }

        public string Directory { get; }
        public JsonAuthorizationStore Store { get; }
        public AgentAccessAuthorizationService Service { get; }

        public static Fixture Create()
        {
            var directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "agentaccess-auth-test-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            return new Fixture(directory);
        }

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }

    sealed class ScopedFixture : IDisposable
    {
        private readonly Fixture _fixture;

        private ScopedFixture(Fixture fixture, AgentAccessIssuedCredential client)
        {
            _fixture = fixture;
            Client = client;
            Principal = fixture.Service.Authenticate(
                client.ClientId,
                client.Secret,
                DateTimeOffset.UtcNow)
                ?? throw new InvalidOperationException("fixture client did not authenticate");
        }

        public AgentAccessIssuedCredential Client { get; }
        public AgentAccessPrincipal Principal { get; }

        public static ScopedFixture Create()
        {
            var fixture = Fixture.Create();
            _ = fixture.Service.BootstrapOwner("Owner");
            var client = fixture.Service.CreateClient(
                new CreateAgentAccessClientRequest("Scoped"));
            var result = new ScopedFixture(fixture, client);
            result.AddGrant(
                AuthorizationEffect.Allow,
                AgentAccessCapability.WindowsRead,
                new AgentAccessScope(ProcessNames: new[] { "notepad" }));
            return result;
        }

        public static ScopedFixture CreateWithoutDefaultGrant()
        {
            var fixture = Fixture.Create();
            _ = fixture.Service.BootstrapOwner("Owner");
            var client = fixture.Service.CreateClient(
                new CreateAgentAccessClientRequest("Scoped"));
            return new ScopedFixture(fixture, client);
        }

        public AgentAccessGrantRecord AddGrant(
            AuthorizationEffect effect,
            AgentAccessCapability capabilities,
            AgentAccessScope scope,
            ApprovalRequirement approval = ApprovalRequirement.None,
            DateTimeOffset? expiresAtUtc = null) =>
            _fixture.Service.CreateGrant(new CreateAgentAccessGrantRequest(
                Client.ClientId,
                effect,
                capabilities,
                scope,
                approval,
                expiresAtUtc));

        public AgentAccessAuthorizationDecision Evaluate(
            AgentAccessCapability capability,
            AgentAccessTarget target) =>
            EvaluateAt(capability, target, DateTimeOffset.UtcNow);

        public AgentAccessAuthorizationDecision EvaluateAt(
            AgentAccessCapability capability,
            AgentAccessTarget target,
            DateTimeOffset now) =>
            _fixture.Service.Evaluate(
                new AgentAccessAuthorizationContext(
                    Principal,
                    capability,
                    target),
                now);

        public void Dispose() => _fixture.Dispose();
    }
}
