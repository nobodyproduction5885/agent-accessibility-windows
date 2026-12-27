using System.Text;
using AgentAccess.Credentials;
using AgentAccess.Installation.Contracts;

var tests = new (string Name, Func<Task> Run)[]
{
    ("canonical logical target", CanonicalTargetAsync),
    ("canonical Windows target", WindowsTargetAsync),
    ("target round trip", TargetRoundTripAsync),
    ("invalid client rejected", InvalidClientRejectedAsync),
    ("foreign target rejected", ForeignTargetRejectedAsync),
    ("bounded secret accepted", SecretAcceptedAsync),
    ("control secret rejected", ControlSecretRejectedAsync),
    ("oversized secret rejected", OversizedSecretRejectedAsync),
    ("in-memory round trip", InMemoryRoundTripAsync),
    ("descriptor target mismatch rejected", DescriptorMismatchAsync),
    ("missing credential is typed absence", MissingAsync),
    ("disposed secret is unavailable", DisposedSecretAsync)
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
    $"Credential self-tests: {tests.Length - failures.Count}/{tests.Length} passed");
if (failures.Count != 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
    return 1;
}
return 0;

static Task CanonicalTargetAsync()
{
    Equal("client_test", AgentAccessCredentialTargetPolicy.TargetForClient(
        "client_test"));
    return Task.CompletedTask;
}

static Task WindowsTargetAsync()
{
    Equal(
        "Nobodyworld/AgentAccess/client/client_test",
        AgentAccessCredentialTargetPolicy.WindowsTargetForClient("client_test"));
    return Task.CompletedTask;
}

static Task TargetRoundTripAsync()
{
    Equal(
        "client_roundtrip",
        AgentAccessCredentialTargetPolicy.ClientIdFromTarget(
            AgentAccessCredentialTargetPolicy.TargetForClient(
                "client_roundtrip")));
    return Task.CompletedTask;
}

static Task InvalidClientRejectedAsync()
{
    ExpectCode(
        () => AgentAccessCredentialTargetPolicy.TargetForClient("client/escape"),
        "CREDENTIAL_CLIENT_ID_INVALID");
    return Task.CompletedTask;
}

static Task ForeignTargetRejectedAsync()
{
    ExpectCode(
        () => AgentAccessCredentialTargetPolicy.ClientIdFromTarget(
            "OtherProduct/client_test"),
        "CREDENTIAL_CLIENT_ID_INVALID");
    return Task.CompletedTask;
}

static Task SecretAcceptedAsync()
{
    True(AgentAccessCredentialTargetPolicy.IsSecret(new string('a', 64)));
    return Task.CompletedTask;
}

static Task ControlSecretRejectedAsync()
{
    False(AgentAccessCredentialTargetPolicy.IsSecret("secret\nvalue"));
    return Task.CompletedTask;
}

static Task OversizedSecretRejectedAsync()
{
    False(AgentAccessCredentialTargetPolicy.IsSecret(
        new string(
            'a',
            AgentAccessCredentialConstants.MaximumSecretCharacters + 1)));
    return Task.CompletedTask;
}

static async Task InMemoryRoundTripAsync()
{
    var vault = new InMemoryCredentialVault();
    var bytes = Encoding.UTF8.GetBytes("secret_0123456789abcdef");
    var descriptor = new CredentialDescriptor(
        "client_memory",
        "client_memory",
        "test",
        DateTimeOffset.UtcNow);
    await vault.WriteAsync(descriptor, bytes);
    using var stored = await vault.ReadAsync(descriptor.Target);
    True(stored is not null);
    Equal("secret_0123456789abcdef", Encoding.UTF8.GetString(stored!.Bytes.Span));
    await vault.DeleteAsync(descriptor.Target);
    True(await vault.ReadAsync(descriptor.Target) is null);
}

static async Task DescriptorMismatchAsync()
{
    var vault = new InMemoryCredentialVault();
    await ExpectCodeAsync(
        () => vault.WriteAsync(
            new CredentialDescriptor(
                "client_other",
                "client_expected",
                "test",
                DateTimeOffset.UtcNow),
            Encoding.UTF8.GetBytes("secret_0123456789abcdef")),
        "CREDENTIAL_RECORD_INVALID");
}

static async Task MissingAsync()
{
    var vault = new InMemoryCredentialVault();
    True(await vault.ReadAsync("client_missing") is null);
}

static Task DisposedSecretAsync()
{
    var secret = new CredentialSecret(
        Encoding.UTF8.GetBytes("secret_0123456789abcdef"));
    secret.Dispose();
    try
    {
        _ = secret.Bytes;
        throw new InvalidOperationException("Expected disposed secret failure.");
    }
    catch (ObjectDisposedException)
    {
        return Task.CompletedTask;
    }
}

static void ExpectCode(Action action, string expected)
{
    try
    {
        action();
        throw new InvalidOperationException("Expected credential failure.");
    }
    catch (AgentAccessCredentialException ex)
    {
        Equal(expected, ex.ErrorCode);
    }
}

static async Task ExpectCodeAsync(Func<Task> action, string expected)
{
    try
    {
        await action();
        throw new InvalidOperationException("Expected credential failure.");
    }
    catch (AgentAccessCredentialException ex)
    {
        Equal(expected, ex.ErrorCode);
    }
}

static void True(bool value)
{
    if (!value)
    {
        throw new InvalidOperationException("Expected true.");
    }
}

static void False(bool value) => True(!value);

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException(
            $"Expected '{expected}', received '{actual}'.");
    }
}
