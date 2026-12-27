using System.Text;
using System.Text.Json;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed class JsonWindowsRevocationCache : IWindowsRevocationCache
{
    private const int MaximumEntries = 128;
    private const int MaximumBytes = 256 * 1024;
    private readonly string _path;
    private readonly string _lockPath;

    public JsonWindowsRevocationCache(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _lockPath = _path + ".lock";
        if (Directory.Exists(_path))
        {
            throw Failure("RELEASE_REVOCATION_CACHE_INVALID");
        }
    }

    public WindowsRevocationCacheEntry? Read(string certificateThumbprint)
    {
        var key = NormalizeHex(certificateThumbprint);
        using var lease = AcquireLock();
        return LoadUnsafe().SingleOrDefault(value => string.Equals(
            value.CertificateThumbprint,
            key,
            StringComparison.Ordinal));
    }

    public void Write(WindowsRevocationCacheEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var normalized = entry with
        {
            CertificateThumbprint = NormalizeHex(
                entry.CertificateThumbprint),
            CheckedAtUtc = entry.CheckedAtUtc.ToUniversalTime()
        };
        if (!IsThumbprint(normalized.CertificateThumbprint))
        {
            throw Failure("RELEASE_REVOCATION_CACHE_INVALID");
        }

        using var lease = AcquireLock();
        var entries = LoadUnsafe()
            .Where(value => !string.Equals(
                value.CertificateThumbprint,
                normalized.CertificateThumbprint,
                StringComparison.Ordinal))
            .Append(normalized)
            .OrderByDescending(value => value.CheckedAtUtc)
            .Take(MaximumEntries)
            .OrderBy(value => value.CertificateThumbprint, StringComparer.Ordinal)
            .ToArray();
        SaveUnsafe(entries);
    }

    private IReadOnlyList<WindowsRevocationCacheEntry> LoadUnsafe()
    {
        if (!File.Exists(_path))
        {
            return [];
        }
        try
        {
            var info = new FileInfo(_path);
            if (info.Length is < 1 or > MaximumBytes)
            {
                throw Failure("RELEASE_REVOCATION_CACHE_INVALID");
            }
            var document = JsonSerializer.Deserialize<CacheDocument>(
                File.ReadAllBytes(_path),
                InstallationJson.Options)
                ?? throw Failure("RELEASE_REVOCATION_CACHE_INVALID");
            if (!string.Equals(
                    document.SchemaVersion,
                    AgentAccessReleaseTrustVersion.Schema,
                    StringComparison.Ordinal)
                || document.Entries is null
                || document.Entries.Count > MaximumEntries
                || document.Entries.Any(value =>
                    value is null
                    || !IsThumbprint(value.CertificateThumbprint))
                || document.Entries.Select(value =>
                        NormalizeHex(value.CertificateThumbprint))
                    .Distinct(StringComparer.Ordinal).Count()
                    != document.Entries.Count)
            {
                throw Failure("RELEASE_REVOCATION_CACHE_INVALID");
            }
            return document.Entries.Select(value => value with
            {
                CertificateThumbprint = NormalizeHex(
                    value.CertificateThumbprint),
                CheckedAtUtc = value.CheckedAtUtc.ToUniversalTime()
            }).ToArray();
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
                "RELEASE_REVOCATION_CACHE_INVALID",
                "The revocation cache failed closed.",
                ex);
        }
    }

    private void SaveUnsafe(
        IReadOnlyList<WindowsRevocationCacheEntry> entries)
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw Failure("RELEASE_REVOCATION_CACHE_INVALID");
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(
                new CacheDocument(
                    AgentAccessReleaseTrustVersion.Schema,
                    entries),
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
                // Preserve a bounded owned temporary file on cleanup failure.
            }
        }
    }

    private FileStream AcquireLock()
    {
        var directory = Path.GetDirectoryName(_lockPath)
            ?? throw Failure("RELEASE_REVOCATION_CACHE_INVALID");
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
                    "RELEASE_REVOCATION_CACHE_LOCK_FAILED",
                    "The revocation cache lock failed closed.",
                    ex);
            }
        }
    }

    private static bool IsThumbprint(string value) =>
        value is { Length: >= 40 and <= 128 }
        && value.All(char.IsAsciiHexDigit);

    private static string NormalizeHex(string value) =>
        value.Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

    private static InstallationContractException Failure(string code) =>
        new(code, "The revocation cache failed closed.");

    private sealed record CacheDocument(
        string SchemaVersion,
        IReadOnlyList<WindowsRevocationCacheEntry> Entries);
}
