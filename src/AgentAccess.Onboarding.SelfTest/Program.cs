using System.Security.Cryptography;
using System.Text;
using AgentAccess.Credentials;
using AgentAccess.Installation.Contracts;
using AgentAccess.Onboarding;

return await OnboardingSelfTests.RunAsync();

internal static class OnboardingSelfTests
{
    public static async Task<int> RunAsync()
    {
        var tests = new (string Name, Func<Task> Run)[]
        {
            ("request validation", RequestValidationAsync),
            ("action profile required", ActionProfileRequiredAsync),
            ("configuration target exact", ConfigurationTargetAsync),
            ("successful enrollment", SuccessfulEnrollmentAsync),
            ("configuration contains no secret", ConfigurationNoSecretAsync),
            ("credential write failure rolls back", CredentialFailureRollbackAsync),
            ("configuration failure rolls back", ConfigurationFailureRollbackAsync),
            ("authentication failure rolls back", AuthenticationFailureRollbackAsync),
            ("rotation replaces protected secret", RotationAsync),
            ("rotation write failure disables client", RotationFailureAsync),
            ("disable invokes authority", DisableAsync),
            ("delete removes credential and config", DeleteAsync)
        };

        var failures = new List<string>();
        foreach (var test in tests)
        {
            try
            {
                await test.Run();
                Console.WriteLine("PASS " + test.Name);
            }
            catch (Exception ex)
            {
                failures.Add(test.Name + ": " + ex.Message);
                Console.Error.WriteLine("FAIL " + test.Name + ": " + ex.Message);
            }
        }

        Console.WriteLine(
            $"Onboarding self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
        if (failures.Count != 0)
        {
            Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
            return 1;
        }
        return 0;
    }

    private static Task RequestValidationAsync()
    {
        using var fixture = new OnboardingFixture();
        var request = fixture.Request();
        var validated = AgentAccessOnboardingValidation.ValidateRequest(request);
        Equal(request.DisplayName, validated.DisplayName);
        return Task.CompletedTask;
    }

    private static Task ActionProfileRequiredAsync()
    {
        using var fixture = new OnboardingFixture();
        ExpectCode(
            () => AgentAccessOnboardingValidation.ValidateRequest(
                fixture.Request() with
                {
                    Profile = AgentAccessOnboardingProfile.ReadOnlyInspector,
                    EnableActions = true
                }),
            "ONBOARDING_REQUEST_INVALID");
        return Task.CompletedTask;
    }

    private static Task ConfigurationTargetAsync()
    {
        using var fixture = new OnboardingFixture();
        ExpectCode(
            () => AgentAccessOnboardingValidation.ValidateConfiguration(
                fixture.Configuration() with
                {
                    CredentialTarget = "client_other"
                }),
            "ONBOARDING_CONFIGURATION_INVALID");
        return Task.CompletedTask;
    }

    private static async Task SuccessfulEnrollmentAsync()
    {
        using var fixture = new OnboardingFixture();
        var result = await fixture.Service.EnrollAsync(fixture.Request());
        Equal("client_onboarding", result.ClientId);
        Equal(2, result.GrantIds.Count);
        True(fixture.Credentials.Contains(result.CredentialTarget));
        True(File.Exists(result.ConfigurationPath));
        using var stored = await fixture.Credentials.ReadAsync(
            result.CredentialTarget);
        True(stored is not null);
        True(fixture.Authority.Authenticate(
            result.ClientId,
            Encoding.UTF8.GetString(stored!.Bytes.Span)));
    }

    private static async Task ConfigurationNoSecretAsync()
    {
        using var fixture = new OnboardingFixture();
        var result = await fixture.Service.EnrollAsync(fixture.Request());
        var content = await File.ReadAllTextAsync(result.ConfigurationPath);
        False(content.Contains(
            fixture.Authority.LastIssuedSecret!,
            StringComparison.Ordinal));
        True(content.Contains(result.CredentialTarget, StringComparison.Ordinal));
    }

    private static async Task CredentialFailureRollbackAsync()
    {
        using var fixture = new OnboardingFixture();
        fixture.Credentials.FailWrites = true;
        await ExpectCodeAsync(
            () => fixture.Service.EnrollAsync(fixture.Request()),
            "ONBOARDING_FAILED");
        True(fixture.Authority.ClientDeleted);
        True(fixture.Authority.BindingDeleted);
        Equal(2, fixture.Authority.DeletedGrants.Count);
    }

    private static async Task ConfigurationFailureRollbackAsync()
    {
        using var fixture = new OnboardingFixture();
        var path = fixture.ConfigurationStore.GetPath("client_onboarding");
        Directory.CreateDirectory(path);
        await ExpectCodeAsync(
            () => fixture.Service.EnrollAsync(fixture.Request()),
            "ONBOARDING_FAILED");
        True(fixture.Authority.ClientDeleted);
        False(fixture.Credentials.Contains("client_onboarding"));
    }

    private static async Task AuthenticationFailureRollbackAsync()
    {
        using var fixture = new OnboardingFixture();
        fixture.Authority.AuthenticationAllowed = false;
        await ExpectCodeAsync(
            () => fixture.Service.EnrollAsync(fixture.Request()),
            "ONBOARDING_AUTHENTICATION_FAILED");
        True(fixture.Authority.ClientDeleted);
        False(fixture.Credentials.Contains("client_onboarding"));
    }

    private static async Task RotationAsync()
    {
        using var fixture = new OnboardingFixture();
        var result = await fixture.Service.EnrollAsync(fixture.Request());
        var before = fixture.Authority.LastIssuedSecret;
        var rotation = await fixture.Service.RotateAsync(result.ClientId);
        False(string.Equals(
            before,
            fixture.Authority.LastIssuedSecret,
            StringComparison.Ordinal));
        Equal(result.CredentialTarget, rotation.CredentialTarget);
    }

    private static async Task RotationFailureAsync()
    {
        using var fixture = new OnboardingFixture();
        var result = await fixture.Service.EnrollAsync(fixture.Request());
        fixture.Credentials.FailWrites = true;
        await ExpectCodeAsync(
            () => fixture.Service.RotateAsync(result.ClientId),
            "ONBOARDING_ROTATION_REQUIRED");
        True(fixture.Authority.ClientDisabled);
        False(fixture.Credentials.Contains(result.CredentialTarget));
    }

    private static async Task DisableAsync()
    {
        using var fixture = new OnboardingFixture();
        var result = await fixture.Service.EnrollAsync(fixture.Request());
        await fixture.Service.DisableAsync(result.ClientId);
        True(fixture.Authority.ClientDisabled);
        True(fixture.Credentials.Contains(result.CredentialTarget));
    }

    private static async Task DeleteAsync()
    {
        using var fixture = new OnboardingFixture();
        var result = await fixture.Service.EnrollAsync(fixture.Request());
        await fixture.Service.DeleteAsync(
            result.ClientId,
            deleteProtectedCredential: true);
        True(fixture.Authority.ClientDeleted);
        False(fixture.Credentials.Contains(result.CredentialTarget));
        False(File.Exists(result.ConfigurationPath));
    }

    private static void ExpectCode(Action action, string expected)
    {
        try
        {
            action();
            throw new InvalidOperationException("Expected onboarding failure.");
        }
        catch (AgentAccessOnboardingException ex)
        {
            Equal(expected, ex.ErrorCode);
        }
    }

    private static async Task ExpectCodeAsync(
        Func<Task> action,
        string expected)
    {
        try
        {
            await action();
            throw new InvalidOperationException("Expected onboarding failure.");
        }
        catch (AgentAccessOnboardingException ex)
        {
            Equal(expected, ex.ErrorCode);
        }
    }

    private static void True(bool value)
    {
        if (!value)
        {
            throw new InvalidOperationException("Expected true.");
        }
    }

    private static void False(bool value) => True(!value);

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', received '{actual}'.");
        }
    }
}

internal sealed class OnboardingFixture : IDisposable
{
    private readonly string _root;

    public OnboardingFixture()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "agentaccess-onboarding-selftest-" + Guid.NewGuid().ToString("N"));
        StateRoot = Path.Combine(_root, "state");
        Directory.CreateDirectory(StateRoot);
        ClientExecutable = Path.Combine(_root, "AgentAccess.Mcp.exe");
        BootstrapCommand = Path.Combine(_root, "AgentAccess.Bootstrap.exe");
        File.WriteAllText(ClientExecutable, "client");
        File.WriteAllText(BootstrapCommand, "bootstrap");
        Authority = new FakeEnrollmentAuthority();
        Credentials = new TrackingCredentialVault();
        ConfigurationStore = new AgentAccessInstalledMcpConfigurationStore(
            StateRoot);
        Service = new AgentAccessOnboardingService(
            Authority,
            Credentials,
            ConfigurationStore);
    }

    public string StateRoot { get; }
    public string ClientExecutable { get; }
    public string BootstrapCommand { get; }
    public FakeEnrollmentAuthority Authority { get; }
    public TrackingCredentialVault Credentials { get; }
    public AgentAccessInstalledMcpConfigurationStore ConfigurationStore { get; }
    public AgentAccessOnboardingService Service { get; }

    public AgentAccessOnboardingRequest Request() => new(
        "Onboarding test client",
        AgentAccessOnboardingProfile.Observer,
        ClientExecutable,
        new string('a', 64),
        BootstrapCommand,
        "agentaccess-external-v1",
        EnableActions: false,
        RequestTimeoutSeconds: 15);

    public InstalledMcpConfiguration Configuration() => new(
        AgentAccessInstallationVersion.InstalledMcpSchema,
        BootstrapCommand,
        ["launch", "mcp"],
        "agentaccess-external-v1",
        "client_onboarding",
        "client_onboarding",
        EnableActions: false);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // Test process exit releases any remaining handles.
        }
    }
}

internal sealed class FakeEnrollmentAuthority : IAgentAccessEnrollmentAuthority
{
    private readonly Dictionary<string, string> _secrets =
        new(StringComparer.Ordinal);
    private int _grantSequence;

    public bool AuthenticationAllowed { get; set; } = true;
    public bool ClientDisabled { get; private set; }
    public bool ClientDeleted { get; private set; }
    public bool BindingDeleted { get; private set; }
    public List<string> DeletedGrants { get; } = [];
    public string? LastIssuedSecret { get; private set; }
    public long CurrentRevision { get; private set; }

    public AgentAccessIssuedClient CreateClient(
        string displayName,
        DateTimeOffset? expiresAtUtc)
    {
        _ = displayName;
        _ = expiresAtUtc;
        const string clientId = "client_onboarding";
        var secret = "secret_" + Guid.NewGuid().ToString("N");
        _secrets.Add(clientId, secret);
        LastIssuedSecret = secret;
        CurrentRevision++;
        return new AgentAccessIssuedClient(clientId, secret);
    }

    public string CreateWindowsIdentityBinding(
        string clientId,
        string executablePath,
        string? executableSha256,
        string description,
        DateTimeOffset? expiresAtUtc)
    {
        _ = clientId;
        _ = executablePath;
        _ = executableSha256;
        _ = description;
        _ = expiresAtUtc;
        CurrentRevision++;
        return "binding_" + Guid.NewGuid().ToString("N");
    }

    public IReadOnlyList<string> CreateProfileGrants(
        string clientId,
        AgentAccessOnboardingProfile profile)
    {
        _ = clientId;
        _ = profile;
        CurrentRevision++;
        return Enumerable.Range(0, 2)
            .Select(_ => "grant_"
                + (++_grantSequence).ToString("x32"))
            .ToArray();
    }

    public bool Authenticate(string clientId, string secret) =>
        AuthenticationAllowed
        && _secrets.TryGetValue(clientId, out var expected)
        && string.Equals(expected, secret, StringComparison.Ordinal)
        && !ClientDisabled
        && !ClientDeleted;

    public string RotateClientSecret(string clientId)
    {
        var secret = "secret_" + Guid.NewGuid().ToString("N");
        _secrets[clientId] = secret;
        LastIssuedSecret = secret;
        CurrentRevision++;
        return secret;
    }

    public void DisableClient(string clientId)
    {
        _ = clientId;
        ClientDisabled = true;
        CurrentRevision++;
    }

    public void DeleteClient(string clientId)
    {
        _secrets.Remove(clientId);
        ClientDeleted = true;
        CurrentRevision++;
    }

    public void DeleteWindowsIdentityBinding(string bindingId)
    {
        _ = bindingId;
        BindingDeleted = true;
        CurrentRevision++;
    }

    public void DeleteGrant(string grantId)
    {
        DeletedGrants.Add(grantId);
        CurrentRevision++;
    }
}

internal sealed class TrackingCredentialVault : ICredentialVault
{
    private readonly Dictionary<string, byte[]> _items =
        new(StringComparer.Ordinal);

    public bool FailWrites { get; set; }

    public bool Contains(string target) => _items.ContainsKey(target);

    public Task WriteAsync(
        CredentialDescriptor descriptor,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailWrites)
        {
            throw new AgentAccessCredentialException(
                "CREDENTIAL_WRITE_FAILED",
                "Synthetic credential write failure.");
        }
        if (_items.Remove(descriptor.Target, out var previous))
        {
            CryptographicOperations.ZeroMemory(previous);
        }
        _items.Add(descriptor.Target, secret.ToArray());
        return Task.CompletedTask;
    }

    public Task<CredentialSecret?> ReadAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_items.TryGetValue(target, out var bytes)
            ? new CredentialSecret(bytes)
            : null);
    }

    public Task DeleteAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_items.Remove(target, out var bytes))
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
        return Task.CompletedTask;
    }
}
