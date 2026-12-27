using System.Text.Json;
using System.Text.Json.Nodes;
using AgentAccess.Authorization;
using AgentAccess.Core;

internal static partial class AuthorizationSelfTests
{
    static void EstablishedStoreDeletionAcrossRestartFailsClosed()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        Assert(File.Exists(fixture.Store.Path + ".lock"),
            "established-store marker was not persisted");
        File.Delete(fixture.Store.Path);
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));
    }

    static void StoreRejectsExcessivePbkdf2Iterations()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var document = fixture.Store.Snapshot();
        var invalid = document with
        {
            Clients = new[]
            {
                document.Clients[0] with
                {
                    SecretIterations = AgentAccessCredentialHasher.MaximumIterations + 1
                }
            }
        };
        WriteStore(fixture.Store.Path, invalid);
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));
    }

    static void StoreRejectsMissingGrantFields()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var original = File.ReadAllText(fixture.Store.Path);
        foreach (var propertyName in new[] { "effect", "approvalRequirement" })
        {
            var root = JsonNode.Parse(original)?.AsObject()
                ?? throw new InvalidOperationException("store JSON was empty");
            var grants = root["grants"]?.AsArray()
                ?? throw new InvalidOperationException("grants were absent");
            _ = grants[0]?.AsObject().Remove(propertyName);
            File.WriteAllText(fixture.Store.Path, root.ToJsonString());
            Expect<AuthorizationStoreException>(() =>
                new JsonAuthorizationStore(fixture.Store.Path));
        }
    }

    static void StoreRejectsUnsupportedSchema()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var document = fixture.Store.Snapshot() with { SchemaVersion = "999.0" };
        WriteStore(fixture.Store.Path, document);
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));
    }

    static void StoreRejectsDuplicateJsonProperties()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var text = File.ReadAllText(fixture.Store.Path);
        var closingBrace = text.LastIndexOf('}');
        Assert(closingBrace >= 0, "store JSON was malformed before the test");
        var duplicated = text.Insert(
            closingBrace,
            ",\n  \"schemaVersion\": \"1.0\"\n");
        File.WriteAllText(fixture.Store.Path, duplicated);
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));
    }

    static void StoreRejectsDuplicateIdentifiers()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var document = fixture.Store.Snapshot();
        WriteStore(fixture.Store.Path, document with
        {
            Clients = document.Clients.Append(document.Clients[0]).ToArray()
        });
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));

        WriteStore(fixture.Store.Path, document with
        {
            Grants = document.Grants.Append(document.Grants[0]).ToArray()
        });
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));
    }

    static void StoreRejectsMissingClientReferences()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var document = fixture.Store.Snapshot();
        WriteStore(fixture.Store.Path, document with
        {
            Grants = new[]
            {
                document.Grants[0] with
                {
                    ClientId = "client_00000000000000000000000000000000"
                }
            }
        });
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));
    }

    static void StoreRejectsPartialDocuments()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        var original = File.ReadAllText(fixture.Store.Path);
        const string partial =
            "{\"clients\":[],\"grants\":[],\"schemaVersion\":\"1.0\"}";
        File.WriteAllText(fixture.Store.Path, partial);
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));

        var root = JsonNode.Parse(original)?.AsObject()
            ?? throw new InvalidOperationException("store JSON was empty");
        var limits = root["clients"]?[0]?["limits"]?.AsObject()
            ?? throw new InvalidOperationException("client limits were absent");
        _ = limits.Remove("requestsPerMinute");
        File.WriteAllText(fixture.Store.Path, root.ToJsonString());
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));
    }

    static void UnreadableStoreFailsClosed()
    {
        using var fixture = Fixture.Create();
        _ = fixture.Service.BootstrapOwner("Owner");
        using var exclusive = new FileStream(
            fixture.Store.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None);
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(fixture.Store.Path));

        var directoryPath = System.IO.Path.Combine(
            fixture.Directory,
            "directory.json");
        Directory.CreateDirectory(directoryPath);
        Expect<AuthorizationStoreException>(() =>
            new JsonAuthorizationStore(directoryPath));
    }

    static void StoreWriteFailureFailsClosed()
    {
        using var fixture = Fixture.Create();
        var blockingPath = System.IO.Path.Combine(fixture.Directory, "blocked");
        File.WriteAllText(blockingPath, "not a directory");
        var store = new JsonAuthorizationStore(
            System.IO.Path.Combine(blockingPath, "authorization.json"));
        var service = new AgentAccessAuthorizationService(store);
        Expect<AuthorizationStoreException>(() => service.BootstrapOwner("Owner"));
    }

    static void MixedInvalidScopesAreRejected()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        var invalidScopes = new[]
        {
            new AgentAccessScope(ProcessNames: new[] { "sample", " " }),
            new AgentAccessScope(WindowTitlePatterns: new[] { "Sample*", "" }),
            new AgentAccessScope(Roles: new[] { "button", "\t" }),
            new AgentAccessScope(AutomationIds: new[] { "Save", null! }),
            new AgentAccessScope(ClassNames: new[] { "Button", " " }),
            new AgentAccessScope(NativeWindowHandles: new[] { 42L, 0L }),
            new AgentAccessScope(ProcessNames: new[] { "sample", "SAMPLE" }),
            new AgentAccessScope(NativeWindowHandles: new[] { 42L, 42L }),
            new AgentAccessScope(Roles: new[] { new string('r', 257) })
        };
        foreach (var scope in invalidScopes)
        {
            Expect<ArgumentException>(() => fixture.AddGrant(
                AuthorizationEffect.Allow,
                AgentAccessCapability.WindowsRead,
                scope));
        }
    }

    static void ElementScopeMismatchesDeny()
    {
        using var fixture = ScopedFixture.CreateWithoutDefaultGrant();
        fixture.AddGrant(
            AuthorizationEffect.Allow,
            AgentAccessCapability.ElementSearch,
            new AgentAccessScope(
                Roles: new[] { "button" },
                AutomationIds: new[] { "Save*" },
                ClassNames: new[] { "Button" }));
        var valid = new AgentAccessTarget(
            Role: "button",
            AutomationId: "SaveProject",
            ClassName: "Button");
        Assert(fixture.Evaluate(AgentAccessCapability.ElementSearch, valid).Allowed,
            "valid element scope did not match");
        Assert(!fixture.Evaluate(
            AgentAccessCapability.ElementSearch,
            valid with { Role = "edit" }).Allowed,
            "role mismatch was authorized");
        Assert(!fixture.Evaluate(
            AgentAccessCapability.ElementSearch,
            valid with { AutomationId = "DeleteProject" }).Allowed,
            "automation-ID mismatch was authorized");
        Assert(!fixture.Evaluate(
            AgentAccessCapability.ElementSearch,
            valid with { ClassName = "TextBox" }).Allowed,
            "class mismatch was authorized");
    }

    private static void WriteStore(
        string path,
        AgentAccessStoreDocument document) =>
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(
                document,
                AuthorizationJson.CreateOptions(writeIndented: true)));
}
