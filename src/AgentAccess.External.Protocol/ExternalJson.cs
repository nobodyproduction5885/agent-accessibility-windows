using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentAccess.External.Protocol;

public static class ExternalJson
{
    public static JsonSerializerOptions Options { get; } =
        CreateOptions();

    public static JsonSerializerOptions CreateOptions(
        bool writeIndented = false)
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

    public static T ReadPayload<T>(ExternalEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        try
        {
            return envelope.Payload.Deserialize<T>(Options)
                ?? throw new ExternalProtocolException(
                    "EXTERNAL_PAYLOAD_INVALID",
                    "The external message payload was null.");
        }
        catch (ExternalProtocolException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new ExternalProtocolException(
                "EXTERNAL_PAYLOAD_INVALID",
                "The external message payload was invalid.",
                ex);
        }
    }
}
