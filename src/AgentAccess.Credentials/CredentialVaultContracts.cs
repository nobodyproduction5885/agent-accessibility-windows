using System.Security.Cryptography;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Credentials;

public static class AgentAccessCredentialConstants
{
    public const int MaximumClientIdLength = 80;
    public const int MaximumTargetLength = 80;
    public const int MaximumSecretCharacters = 512;
    public const int MaximumSecretBytes = 1024;
}

public interface ICredentialVault
{
    Task WriteAsync(
        CredentialDescriptor descriptor,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken = default);

    Task<CredentialSecret?> ReadAsync(
        string target,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string target,
        CancellationToken cancellationToken = default);
}

public sealed class CredentialSecret : IDisposable
{
    private byte[]? _bytes;

    public CredentialSecret(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length is < 16
            or > AgentAccessCredentialConstants.MaximumSecretBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(bytes));
        }
        _bytes = bytes.ToArray();
    }

    public ReadOnlyMemory<byte> Bytes =>
        _bytes ?? throw new ObjectDisposedException(nameof(CredentialSecret));

    public void Dispose()
    {
        var bytes = Interlocked.Exchange(ref _bytes, null);
        if (bytes is not null)
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}

public sealed class AgentAccessCredentialException : Exception
{
    public AgentAccessCredentialException(
        string errorCode,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        if (!AgentAccessCredentialTargetPolicy.IsErrorCode(errorCode))
        {
            throw new ArgumentException(
                "Credential error code is invalid.",
                nameof(errorCode));
        }

        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

public sealed class InMemoryCredentialVault : ICredentialVault
{
    private readonly Dictionary<string, byte[]> _secrets =
        new(StringComparer.Ordinal);

    public Task WriteAsync(
        CredentialDescriptor descriptor,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        cancellationToken.ThrowIfCancellationRequested();
        var target = AgentAccessCredentialTargetPolicy.TargetForClient(
            descriptor.ClientId);
        if (!string.Equals(target, descriptor.Target, StringComparison.Ordinal)
            || secret.Length is < 16
                or > AgentAccessCredentialConstants.MaximumSecretBytes)
        {
            throw new AgentAccessCredentialException(
                "CREDENTIAL_RECORD_INVALID",
                "The protected credential record is invalid.");
        }

        var replacement = secret.ToArray();
        if (_secrets.Remove(target, out var previous))
        {
            CryptographicOperations.ZeroMemory(previous);
        }
        _secrets.Add(target, replacement);
        return Task.CompletedTask;
    }

    public Task<CredentialSecret?> ReadAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var canonical = AgentAccessCredentialTargetPolicy.TargetForClient(
            AgentAccessCredentialTargetPolicy.ClientIdFromTarget(target));
        return Task.FromResult(_secrets.TryGetValue(canonical, out var bytes)
            ? new CredentialSecret(bytes)
            : null);
    }

    public Task DeleteAsync(
        string target,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var canonical = AgentAccessCredentialTargetPolicy.TargetForClient(
            AgentAccessCredentialTargetPolicy.ClientIdFromTarget(target));
        if (_secrets.Remove(canonical, out var bytes))
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
        return Task.CompletedTask;
    }
}
