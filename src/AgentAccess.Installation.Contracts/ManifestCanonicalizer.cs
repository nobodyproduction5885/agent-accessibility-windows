using System.Security.Cryptography;
using System.Text.Json;

namespace AgentAccess.Installation.Contracts;

public static class ManifestCanonicalizer
{
    public static byte[] Canonicalize(ReleaseManifest manifest)
    {
        InstallationValidators.ValidateManifest(manifest);
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions
        {
            Indented = false,
            SkipValidation = false
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("schemaVersion", manifest.SchemaVersion);
            writer.WriteString("productId", manifest.ProductId);
            writer.WriteString("productVersion", manifest.ProductVersion);
            writer.WriteString("packageId", manifest.PackageId);
            writer.WriteString("architecture", ToCamel(manifest.Architecture));
            writer.WriteString("signerPolicyId", manifest.SignerPolicyId);
            writer.WriteString("createdAtUtc", manifest.CreatedAtUtc);
            writer.WriteString("minimumRollbackVersion", manifest.MinimumRollbackVersion);
            writer.WriteNumber("compatibilityVersion", manifest.CompatibilityVersion);
            writer.WriteNumber("stateMigrationVersion", manifest.StateMigrationVersion);
            writer.WriteString("sbomPath", InstallationPathPolicy.NormalizeManifestPath(manifest.SbomPath));
            writer.WriteString("sbomSha256", manifest.SbomSha256.ToLowerInvariant());
            writer.WritePropertyName("files");
            writer.WriteStartArray();
            foreach (var file in manifest.Files)
            {
                writer.WriteStartObject();
                writer.WriteString("path", InstallationPathPolicy.NormalizeManifestPath(file.Path));
                writer.WriteString("role", ToCamel(file.Role));
                writer.WriteNumber("size", file.Size);
                writer.WriteString("sha256", file.Sha256.ToLowerInvariant());
                writer.WriteBoolean("authenticodeRequired", file.AuthenticodeRequired);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WritePropertyName("entryPoints");
            writer.WriteStartArray();
            foreach (var entry in manifest.EntryPoints.OrderBy(value => value.Role))
            {
                writer.WriteStartObject();
                writer.WriteString("role", ToCamel(entry.Role));
                writer.WriteString("path", InstallationPathPolicy.NormalizeManifestPath(entry.Path));
                writer.WritePropertyName("arguments");
                writer.WriteStartArray();
                foreach (var argument in entry.Arguments ?? Array.Empty<string>())
                {
                    writer.WriteStringValue(argument);
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return output.ToArray();
    }

    public static string Sha256(ReleaseManifest manifest) =>
        Convert.ToHexString(SHA256.HashData(Canonicalize(manifest)))
            .ToLowerInvariant();

    private static string ToCamel<T>(T value) where T : struct, Enum
    {
        var text = value.ToString();
        return char.ToLowerInvariant(text[0]) + text[1..];
    }
}
