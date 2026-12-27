using System.Text;
using System.Text.Json;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public sealed class JsonReleaseTrustStateStore
{
    private const int MaximumStateBytes = 256 * 1024;
    private readonly string _path;
    private readonly string _lockPath;

    public JsonReleaseTrustStateStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _lockPath = _path + ".lock";
        if (Directory.Exists(_path))
        {
            throw Failure("RELEASE_TRUST_STATE_PATH_INVALID");
        }
    }

    public ReleaseTrustState? Read()
    {
        using var lease = AcquireLock();
        return ReadUnsafe();
    }

    public void Write(
        ReleaseTrustState state,
        ReleaseTrustState? expected)
    {
        ReleaseTrustValidators.ValidateReleaseTrustState(state);
        using var lease = AcquireLock();
        var current = ReadUnsafe();
        if (!SameRevision(current, expected))
        {
            throw Failure("RELEASE_TRUST_STATE_CONFLICT");
        }
        SaveUnsafe(state);
    }

    private ReleaseTrustState? ReadUnsafe()
    {
        if (!File.Exists(_path))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(_path);
            if (info.Length is < 1 or > MaximumStateBytes)
            {
                throw Failure("RELEASE_TRUST_STATE_INVALID");
            }
            var state = InstallationJson.Deserialize<ReleaseTrustState>(
                File.ReadAllBytes(_path));
            ReleaseTrustValidators.ValidateReleaseTrustState(state);
            return state;
        }
        catch (InstallationContractException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            throw new InstallationContractException(
                "RELEASE_TRUST_STATE_INVALID",
                "The release trust state could not be loaded.",
                ex);
        }
    }

    private void SaveUnsafe(ReleaseTrustState state)
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw Failure("RELEASE_TRUST_STATE_PATH_INVALID");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(
                state,
                InstallationJson.CreateOptions(writeIndented: true));
            using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                16 * 1024,
                FileOptions.WriteThrough))
            using (var writer = new StreamWriter(
                stream,
                new UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Write(Environment.NewLine);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_path))
            {
                File.Replace(temporaryPath, _path, null);
            }
            else
            {
                File.Move(temporaryPath, _path);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch
            {
                // A bounded owned temporary file is safer than broad cleanup.
            }
        }
    }

    private FileStream AcquireLock()
    {
        var directory = Path.GetDirectoryName(_lockPath)
            ?? throw Failure("RELEASE_TRUST_STATE_PATH_INVALID");
        Directory.CreateDirectory(directory);
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            try
            {
                return new FileStream(
                    _lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.WriteThrough);
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
            catch (Exception ex) when (ex is IOException
                or UnauthorizedAccessException)
            {
                throw new InstallationContractException(
                    "RELEASE_TRUST_STATE_LOCK_FAILED",
                    "The release trust state lock could not be acquired.",
                    ex);
            }
        }
    }

    private static bool SameRevision(
        ReleaseTrustState? left,
        ReleaseTrustState? right) =>
        left is null && right is null
        || left is not null
            && right is not null
            && left.ActivePolicyGeneration == right.ActivePolicyGeneration
            && left.HighestRevocationRevision
                == right.HighestRevocationRevision
            && string.Equals(
                left.ActivePolicyId,
                right.ActivePolicyId,
                StringComparison.Ordinal);

    private static InstallationContractException Failure(string code) =>
        new(code, "The release trust state store failed closed.");
}
