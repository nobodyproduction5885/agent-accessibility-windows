using System.Security.Cryptography;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public static class InstallationFileSafety
{
    public static string NormalizeAbsoluteRoot(
        string path,
        string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, parameterName);
        var fullPath = Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(fullPath))
        {
            throw Failure("INSTALLATION_PATH_INVALID");
        }
        return fullPath.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
    }

    public static void EnsureDirectoryWithoutReparsePoints(
        string path,
        string allowedRoot,
        bool requireExists)
    {
        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(allowedRoot);
        if (!string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase)
            && !InstallationLayout.IsWithin(fullPath, fullRoot))
        {
            throw Failure("INSTALLATION_PATH_ESCAPE");
        }

        if (requireExists && !Directory.Exists(fullPath))
        {
            throw Failure("INSTALLATION_DIRECTORY_MISSING");
        }

        var cursor = fullPath;
        while (cursor.Length >= fullRoot.Length)
        {
            if (Directory.Exists(cursor)
                && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
            {
                throw Failure("INSTALLATION_REPARSE_POINT_REJECTED");
            }

            if (string.Equals(cursor, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            cursor = Path.GetDirectoryName(cursor)
                ?? throw Failure("INSTALLATION_PATH_INVALID");
        }
    }

    public static string ResolveManifestPath(string root, string manifestPath)
    {
        var normalized = InstallationPathPolicy.NormalizeManifestPath(manifestPath);
        var candidate = Path.GetFullPath(Path.Combine(
            root,
            normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!InstallationLayout.IsWithin(candidate, root))
        {
            throw Failure("INSTALLATION_PATH_ESCAPE");
        }

        var parent = Path.GetDirectoryName(candidate)
            ?? throw Failure("INSTALLATION_PATH_INVALID");
        EnsureDirectoryWithoutReparsePoints(parent, root, requireExists: false);
        return candidate;
    }

    public static void EnsurePathWithoutReparsePoints(
        string path,
        string allowedRoot,
        bool requireExists)
    {
        var fullPath = Path.GetFullPath(path);
        var fullRoot = Path.GetFullPath(allowedRoot);
        if (!string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase)
            && !InstallationLayout.IsWithin(fullPath, fullRoot))
        {
            throw Failure("INSTALLATION_PATH_ESCAPE");
        }
        if (requireExists && !File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            throw Failure("INSTALLATION_PATH_MISSING");
        }
        var directory = Directory.Exists(fullPath)
            ? fullPath
            : Path.GetDirectoryName(fullPath)
                ?? throw Failure("INSTALLATION_PATH_INVALID");
        EnsureDirectoryWithoutReparsePoints(
            directory,
            fullRoot,
            requireExists: requireExists);
        if (File.Exists(fullPath)
            && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
        {
            throw Failure("INSTALLATION_REPARSE_POINT_REJECTED");
        }
    }

    public static async Task<byte[]> ReadBoundedAsync(
        string path,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is < 1 || info.Length > maximumBytes)
        {
            throw Failure("INSTALLATION_FILE_BOUND_INVALID");
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var bytes = new byte[checked((int)info.Length)];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    public static async Task<string> Sha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken)
            .ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static void DeleteTreeSafe(string path, string allowedRoot)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        EnsureDirectoryWithoutReparsePoints(path, allowedRoot, requireExists: true);
        Directory.Delete(path, recursive: true);
    }

    private static InstallationContractException Failure(string code) =>
        new(code, "The installation filesystem operation failed closed.");
}
