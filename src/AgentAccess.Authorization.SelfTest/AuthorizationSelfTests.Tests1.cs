using System.Text.Json;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static void CredentialHashesVerify()
    {
        var secret = new string('a', 40);
        var credential = AgentAccessCredentialHasher.HashSecret(secret, 100_000);
        Assert(AgentAccessCredentialHasher.VerifySecret(
            secret,
            credential.Salt,
            credential.Hash,
            credential.Iterations), "correct secret was rejected");
        Assert(!AgentAccessCredentialHasher.VerifySecret(
            new string('b', 40),
            credential.Salt,
            credential.Hash,
            credential.Iterations), "wrong secret was accepted");
    }

    static void CredentialHashesRequireStrength()
    {
        Expect<ArgumentException>(() =>
            AgentAccessCredentialHasher.HashSecret("short", 100_000));
        Expect<ArgumentOutOfRangeException>(() =>
            AgentAccessCredentialHasher.HashSecret(new string('x', 40), 99_999));
    }

    static void BootstrapCreatesOwner()
    {
        using var fixture = Fixture.Create();
        var issued = fixture.Service.BootstrapOwner("Owner");
        var document = fixture.Store.Snapshot();
        Assert(document.Clients.Count == 1, "bootstrap client missing");
        Assert(document.Grants.Count == 1, "bootstrap grant missing");
        Assert(document.Grants[0].Capabilities == AgentAccessCapability.All,
            "bootstrap did not receive all capabilities");
        Assert(fixture.Service.Authenticate(
            issued.ClientId,
            issued.Secret,
            DateTimeOffset.UtcNow) is not null, "bootstrap secret did not authenticate");
    }

    static void BootstrapIsOneTime()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        Expect<InvalidOperationException>(() =>
            fixture.Service.BootstrapOwner("Second"));
    }

    static void ClientSecretIsNotStored()
    {
        using var fixture = Fixture.Create();
        var issued = fixture.Service.BootstrapOwner("Owner");
        var text = File.ReadAllText(fixture.Store.Path);
        Assert(!text.Contains(issued.Secret, StringComparison.Ordinal),
            "plaintext secret was persisted");
    }

    static void DisabledClientsCannotAuthenticate()
    {
        using var fixture = Fixture.Create();
        var issued = fixture.Service.BootstrapOwner("Owner");
        _ = fixture.Service.DisableClient(issued.ClientId, DateTimeOffset.UtcNow);
        Assert(fixture.Service.Authenticate(
            issued.ClientId,
            issued.Secret,
            DateTimeOffset.UtcNow) is null, "disabled client authenticated");
        Assert(fixture.Service.Authenticate(
            "client_00000000000000000000000000000000",
            issued.Secret,
            DateTimeOffset.UtcNow) is null, "unknown client authenticated");
    }

    static void ClientSecretRotationInvalidatesOld()
    {
        using var fixture = Fixture.Create();
        var issued = fixture.Service.BootstrapOwner("Owner");
        var rotated = fixture.Service.RotateClientSecret(issued.ClientId);
        Assert(fixture.Service.Authenticate(
            issued.ClientId,
            issued.Secret,
            DateTimeOffset.UtcNow) is null, "old secret still authenticated");
        Assert(fixture.Service.Authenticate(
            rotated.ClientId,
            rotated.Secret,
            DateTimeOffset.UtcNow) is not null, "rotated secret did not authenticate");
        var summary = fixture.Service.ListClients().Single();
        Assert(summary.SecretRotatedAtUtc is not null,
            "rotation timestamp was not recorded");
    }

    static void ExpiredClientsCannotAuthenticate()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var expiry = DateTimeOffset.UtcNow.AddMinutes(1);
        var issued = fixture.Service.CreateClient(new CreateAgentAccessClientRequest(
            "Expired",
            ExpiresAtUtc: expiry));
        Assert(fixture.Service.Authenticate(
            issued.ClientId,
            issued.Secret,
            expiry.AddSeconds(1)) is null, "expired client authenticated");
    }

    static void EstablishedStoreDeletionFailsClosed()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        File.Delete(fixture.Store.Path);
        Expect<AuthorizationStoreException>(() => fixture.Store.Snapshot());
    }

    static void AllowGrantAuthorizes()
    {
        using var fixture = ScopedFixture.Create();
        var decision = fixture.Evaluate(
            AgentAccessCapability.WindowsRead,
            new AgentAccessTarget(ProcessName: "notepad"));
        Assert(decision.Decision == AuthorizationDecisionKind.Allow,
            $"unexpected decision {decision.Decision}");
    }
}
