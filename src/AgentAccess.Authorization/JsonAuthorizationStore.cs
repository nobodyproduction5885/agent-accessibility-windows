using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentAccess.Authorization;

public sealed partial class JsonAuthorizationStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _lockPath;
    private AgentAccessStoreDocument _document;
    private DateTime _lastWriteUtc;
    private long _lastLength;
    private bool _storeEstablished;

    public JsonAuthorizationStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = System.IO.Path.GetFullPath(path);
        if (!string.Equals(
                System.IO.Path.GetExtension(_path),
                ".json",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Authorization store path must use the .json extension.",
                nameof(path));
        }

        _lockPath = _path + ".lock";
        if (Directory.Exists(_path))
        {
            throw new AuthorizationStoreException(
                "The authorization store path resolves to a directory. Secure mode fails closed.");
        }

        _storeEstablished = File.Exists(_path) || File.Exists(_lockPath);
        _document = LoadFromDisk();
        UpdateStampUnsafe();
    }

    public string Path => _path;

    public AgentAccessStoreDocument Snapshot()
    {
        lock (_gate)
        {
            ReloadIfChangedUnsafe();
            return Clone(_document);
        }
    }

    public TResult Mutate<TResult>(
        Func<AgentAccessStoreDocument,
            (AgentAccessStoreDocument Document, TResult Result)> mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        lock (_gate)
        {
            using var crossProcessLock = AcquireCrossProcessLock();
            _document = LoadFromDisk();
            UpdateStampUnsafe();

            var (candidate, result) = mutation(Clone(_document));
            var normalized = candidate with
            {
                Revision = checked(_document.Revision + 1),
                SchemaVersion =
                    AgentAccessAuthorizationVersion.StoreSchema,
                Clients = candidate.Clients.ToArray(),
                Grants = candidate.Grants.ToArray(),
                WindowsIdentityBindings =
                    candidate.WindowsIdentityBindings?.ToArray()
                    ?? Array.Empty<
                        AgentAccessWindowsIdentityBindingRecord>()
            };
            Validate(normalized);
            SaveToDisk(normalized);
            _document = normalized;
            UpdateStampUnsafe();
            return result;
        }
    }

    private AgentAccessStoreDocument LoadFromDisk()
    {
        if (!File.Exists(_path))
        {
            if (_storeEstablished)
            {
                throw new AuthorizationStoreException(
                    "The established authorization store is missing. Secure mode fails closed.");
            }

            return Empty();
        }

        try
        {
            var json = File.ReadAllText(_path, Encoding.UTF8);
            ValidateRequiredJson(json);
            var normalizedJson = NormalizeLegacyJson(json);
            var document = JsonSerializer.Deserialize<
                AgentAccessStoreDocument>(
                normalizedJson,
                AuthorizationJson.CreateOptions())
                ?? throw new AuthorizationStoreException(
                    "The authorization store deserialized to null.");
            Validate(document);
            return Clone(document);
        }
        catch (AuthorizationStoreException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException)
        {
            throw new AuthorizationStoreException(
                "The authorization store could not be loaded. Secure mode fails closed.",
                ex);
        }
    }

    private static string NormalizeLegacyJson(string json)
    {
        using var parsed = JsonDocument.Parse(
            json,
            new JsonDocumentOptions
            {
                AllowDuplicateProperties = false
            });
        if (parsed.RootElement.ValueKind != JsonValueKind.Object
            || !parsed.RootElement.TryGetProperty(
                "schemaVersion",
                out var versionElement)
            || versionElement.ValueKind != JsonValueKind.String)
        {
            return json;
        }

        var version = versionElement.GetString();
        if (!string.Equals(
                version,
                AgentAccessAuthorizationVersion.LegacyStoreSchema,
                StringComparison.Ordinal))
        {
            return json;
        }

        var root = JsonNode.Parse(json)
            as JsonObject
            ?? throw new AuthorizationStoreException(
                "The authorization store root must be an object.");
        root["schemaVersion"] =
            AgentAccessAuthorizationVersion.StoreSchema;
        root["windowsIdentityBindings"] ??= new JsonArray();
        return root.ToJsonString(AuthorizationJson.CreateOptions());
    }

    private void ReloadIfChangedUnsafe()
    {
        if (!File.Exists(_path))
        {
            if (_storeEstablished)
            {
                throw new AuthorizationStoreException(
                    "The established authorization store is missing. Secure mode fails closed.");
            }

            return;
        }

        var info = new FileInfo(_path);
        if (info.LastWriteTimeUtc != _lastWriteUtc
            || info.Length != _lastLength)
        {
            _document = LoadFromDisk();
            UpdateStampUnsafe();
        }
    }

    private FileStream AcquireCrossProcessLock()
    {
        var directory = System.IO.Path.GetDirectoryName(_lockPath)
            ?? throw new AuthorizationStoreException(
                "The authorization lock path does not have a parent directory.");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException)
        {
            throw new AuthorizationStoreException(
                "The authorization store lock directory could not be created.",
                ex);
        }

        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            try
            {
                return new FileStream(
                    _lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.WriteThrough);
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new AuthorizationStoreException(
                    "The authorization store lock could not be acquired.",
                    ex);
            }
            catch (IOException ex)
            {
                throw new AuthorizationStoreException(
                    "Timed out acquiring the authorization store lock.",
                    ex);
            }
        }
    }

    private void SaveToDisk(AgentAccessStoreDocument document)
    {
        var directory = System.IO.Path.GetDirectoryName(_path)
            ?? throw new AuthorizationStoreException(
                "The authorization store path does not have a parent directory.");
        var temp = System.IO.Path.Combine(
            directory,
            $".{System.IO.Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(
                document,
                AuthorizationJson.CreateOptions(writeIndented: true));
            using (var stream = new FileStream(
                temp,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 16 * 1024,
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
                File.Replace(temp, _path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temp, _path);
            }
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException)
        {
            throw new AuthorizationStoreException(
                "The authorization store could not be written atomically.",
                ex);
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
                // A stale temporary file is safer than deleting unrelated data.
            }
        }
    }

    private void UpdateStampUnsafe()
    {
        if (!File.Exists(_path))
        {
            _lastWriteUtc = default;
            _lastLength = 0;
            return;
        }

        var info = new FileInfo(_path);
        _storeEstablished = true;
        _lastWriteUtc = info.LastWriteTimeUtc;
        _lastLength = info.Length;
    }
}
