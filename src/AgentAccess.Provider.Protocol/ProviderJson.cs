using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentAccess.Provider.Protocol;

public static class ProviderJson
{
    private static readonly JsonSerializerOptions Compact = CreateOptions();

    public static JsonSerializerOptions CreateOptions(bool writeIndented = false)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            AllowDuplicateProperties = false,
            MaxDepth = 64,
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

    public static JsonElement ToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, Compact);

    public static T ReadPayload<T>(ProviderEnvelope envelope)
    {
        if (envelope.Payload is not JsonElement payload
            || payload.ValueKind is JsonValueKind.Null
                or JsonValueKind.Undefined)
        {
            throw new ProviderProtocolException(
                "PROVIDER_PAYLOAD_REQUIRED",
                $"Provider message '{envelope.Kind}' for '{envelope.Operation}' "
                + "did not include a payload.");
        }

        try
        {
            return payload.Deserialize<T>(Compact)
                ?? throw new ProviderProtocolException(
                    "PROVIDER_PAYLOAD_NULL",
                    "The provider payload deserialized to null.");
        }
        catch (ProviderProtocolException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new ProviderProtocolException(
                "PROVIDER_PAYLOAD_INVALID",
                "The provider payload did not match the expected strict contract.",
                ex);
        }
    }
}
