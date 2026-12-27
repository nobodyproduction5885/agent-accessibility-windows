using System.Security.Cryptography;
using System.Text;
using AgentAccess.Credentials;
using AgentAccess.Credentials.Windows;
using AgentAccess.Installation.Contracts;

var clientId = "client_runtime_" + Guid.NewGuid().ToString("N");
var target = AgentAccessCredentialTargetPolicy.TargetForClient(clientId);
var secretBytes = Encoding.UTF8.GetBytes(
    "secret_" + Guid.NewGuid().ToString("N")
    + Guid.NewGuid().ToString("N"));
var descriptor = new CredentialDescriptor(
    target,
    clientId,
    "AgentAccess credential runtime acceptance",
    DateTimeOffset.UtcNow);
var vault = new WindowsCredentialVault();
var failures = new List<string>();
try
{
    await RunAsync("initial target missing", async () =>
        True(await vault.ReadAsync(target) is null));
    await RunAsync("native write and exact read", async () =>
    {
        await vault.WriteAsync(descriptor, secretBytes);
        using var stored = await vault.ReadAsync(target);
        True(stored is not null);
        True(CryptographicOperations.FixedTimeEquals(
            stored!.Bytes.Span,
            secretBytes));
    });
    await RunAsync("native read exposes bounded disposable secret", async () =>
    {
        using var stored = await vault.ReadAsync(target);
        True(stored is not null);
        True(stored!.Bytes.Length <= AgentAccessCredentialConstants.MaximumSecretBytes);
        False(stored.ToString()!.Contains(
            Encoding.UTF8.GetString(secretBytes),
            StringComparison.Ordinal));
    });
    await RunAsync("native delete removes exact target", async () =>
    {
        await vault.DeleteAsync(target);
        True(await vault.ReadAsync(target) is null);
        await vault.DeleteAsync(target);
    });
}
finally
{
    try
    {
        await vault.DeleteAsync(target);
    }
    catch
    {
        // The exact randomized target is the only cleanup authority.
    }
    CryptographicOperations.ZeroMemory(secretBytes);
}

Console.WriteLine(
    $"Credential runtime acceptance: {4 - failures.Count}/4 passed");
if (failures.Count != 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
    return 1;
}
return 0;

async Task RunAsync(string name, Func<Task> action)
{
    try
    {
        await action();
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex)
    {
        failures.Add(name + ": " + ex.Message);
        Console.Error.WriteLine("FAIL " + name + ": " + ex.Message);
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
