using System.Text;
using System.Text.Json;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation;

public sealed class JsonActiveVersionStore
{
    private readonly string _path;
    private readonly string _lockPath;

    public JsonActiveVersionStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _lockPath = _path + ".lock";
        if (Directory.Exists(_path))
        {
            throw Failure("INSTALLATION_ACTIVE_PATH_INVALID");
        }
    }

    public ActiveVersionRecord? Read()
    {
        using var lease = AcquireLock();
        return ReadUnsafe();
    }

    public void Write(ActiveVersionRecord record, long expectedGeneration)
    {
        InstallationValidators.ValidateActiveRecord(record);
        using var lease = AcquireLock();
        var current = ReadUnsafe();
        var currentGeneration = current?.Generation ?? 0;
        if (currentGeneration != expectedGeneration
            || record.Generation != checked(expectedGeneration + 1))
        {
            throw Failure("INSTALLATION_ACTIVE_REVISION_CONFLICT");
        }

        SaveUnsafe(record);
    }

    public void Delete(long expectedGeneration)
    {
        using var lease = AcquireLock();
        var current = ReadUnsafe();
        if ((current?.Generation ?? 0) != expectedGeneration)
        {
            throw Failure("INSTALLATION_ACTIVE_REVISION_CONFLICT");
        }

        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    private ActiveVersionRecord? ReadUnsafe()
    {
        if (!File.Exists(_path))
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(_path);
            if (bytes.Length is < 1 or > 256 * 1024)
            {
                throw Failure("INSTALLATION_ACTIVE_RECORD_INVALID");
            }

            var record = InstallationJson.Deserialize<ActiveVersionRecord>(bytes);
            InstallationValidators.ValidateActiveRecord(record);
            return record;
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
                "INSTALLATION_ACTIVE_RECORD_INVALID",
                "The active version record could not be loaded.",
                ex);
        }
    }

    private void SaveUnsafe(ActiveVersionRecord record)
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw Failure("INSTALLATION_ACTIVE_PATH_INVALID");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(
            directory,
            $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(
                record,
                InstallationJson.CreateOptions(writeIndented: true));
            using (var stream = new FileStream(
                temp,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                16 * 1024,
                FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Write(Environment.NewLine);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_path))
            {
                File.Replace(temp, _path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temp, _path);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch
            {
                // Stale temp is safer than deleting unrelated content.
            }
        }
    }

    private FileStream AcquireLock()
    {
        var directory = Path.GetDirectoryName(_lockPath)
            ?? throw Failure("INSTALLATION_ACTIVE_PATH_INVALID");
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InstallationContractException(
                    "INSTALLATION_SETUP_LOCK_FAILED",
                    "The active-version lock could not be acquired.",
                    ex);
            }
        }
    }

    private static InstallationContractException Failure(string code) =>
        new(code, "The active version store failed closed.");
}
