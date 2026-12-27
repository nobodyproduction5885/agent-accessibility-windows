using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public static class AgentAccessCredentialHasher
{
    public const int DefaultIterations = 210_000;
    public const int MaximumIterations = 1_000_000;
    private const int SaltLength = 16;
    private const int HashLength = 32;

    public static string GenerateSecret()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return ToBase64Url(bytes);
    }

    public static (string Salt, string Hash, int Iterations) HashSecret(
        string secret,
        int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        if (secret.Length < 32)
        {
            throw new ArgumentException(
                "Client secrets must contain at least 32 characters.",
                nameof(secret));
        }

        if (iterations is < 100_000 or > MaximumIterations)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations));
        }

        Span<byte> salt = stackalloc byte[SaltLength];
        RandomNumberGenerator.Fill(salt);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(secret),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashLength);
        return (
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash),
            iterations);
    }

    public static bool VerifySecret(
        string secret,
        string saltBase64,
        string hashBase64,
        int iterations)
    {
        if (string.IsNullOrWhiteSpace(secret)
            || string.IsNullOrWhiteSpace(saltBase64)
            || string.IsNullOrWhiteSpace(hashBase64)
            || iterations is < 100_000 or > MaximumIterations)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(saltBase64);
            var expected = Convert.FromBase64String(hashBase64);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(secret),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static string HashForAudit(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash.AsSpan(0, 12)).ToLowerInvariant();
    }

    private static string ToBase64Url(ReadOnlySpan<byte> value) =>
        Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
