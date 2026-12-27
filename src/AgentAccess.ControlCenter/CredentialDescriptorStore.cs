using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.ControlCenter;

internal sealed record CredentialDescriptorDocument(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] IReadOnlyList<CredentialDescriptor> Credentials);

internal sealed class CredentialDescriptorStore
{
    private readonly string _path;

    public CredentialDescriptorStore(string path)
    {
        _path = Path.GetFullPath(path);
    }

    public IReadOnlyList<CredentialDescriptor> List()
    {
        if (!File.Exists(_path)) return Array.Empty<CredentialDescriptor>();
        var bytes = File.ReadAllBytes(_path);
        if (bytes.Length is < 1 or > 256 * 1024) throw Invalid();
        var document = InstallationJson.Deserialize<CredentialDescriptorDocument>(bytes);
        if (document.SchemaVersion != "1.0"
            || document.Credentials.Count > 64
            || document.Credentials.Select(value => value.Target).Distinct(StringComparer.Ordinal).Count() != document.Credentials.Count
            || document.Credentials.Any(value => !InstallationValidators.IsIdentifier(value.Target) || !InstallationValidators.IsIdentifier(value.ClientId)))
        {
            throw Invalid();
        }
        return document.Credentials.ToArray();
    }

    public void Upsert(CredentialDescriptor descriptor)
    {
        var values = List().Where(value => value.Target != descriptor.Target).Append(descriptor).OrderBy(value => value.Target, StringComparer.Ordinal).ToArray();
        Save(new CredentialDescriptorDocument("1.0", values));
    }

    public void Remove(string target)
    {
        Save(new CredentialDescriptorDocument("1.0", List().Where(value => value.Target != target).ToArray()));
    }

    private void Save(CredentialDescriptorDocument document)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var json = JsonSerializer.Serialize(document, InstallationJson.CreateOptions(writeIndented: true));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Write(Environment.NewLine);
                writer.Flush();
                stream.Flush(true);
            }
            if (File.Exists(_path)) File.Replace(temp, _path, null); else File.Move(temp, _path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static InvalidOperationException Invalid() => new("Installed credential metadata is invalid.");
}
