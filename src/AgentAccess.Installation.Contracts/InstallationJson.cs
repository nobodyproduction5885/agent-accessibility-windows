using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentAccess.Installation.Contracts;

public static class InstallationJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static JsonSerializerOptions CreateOptions(bool writeIndented = false)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            AllowDuplicateProperties = false,
            PropertyNameCaseInsensitive = false,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = writeIndented
        };
        options.Converters.Add(new JsonStringEnumConverter(
            JsonNamingPolicy.CamelCase,
            allowIntegerValues: false));
        return options;
    }

    public static T Deserialize<T>(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options)
                ?? throw new InstallationContractException(
                    "INSTALLATION_JSON_NULL",
                    "The installation document deserialized to null.");
        }
        catch (InstallationContractException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new InstallationContractException(
                "INSTALLATION_JSON_INVALID",
                "The installation document is invalid.",
                ex);
        }
    }
}
