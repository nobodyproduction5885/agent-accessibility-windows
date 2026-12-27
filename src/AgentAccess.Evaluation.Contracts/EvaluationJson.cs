using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentAccess.Evaluation.Contracts;

public static class EvaluationJson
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
                ?? throw new EvaluationContractException(
                    "EVALUATION_JSON_NULL",
                    "The evaluation document deserialized to null.");
        }
        catch (EvaluationContractException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new EvaluationContractException(
                "EVALUATION_JSON_INVALID",
                "The evaluation document is invalid.",
                ex);
        }
    }

    public static byte[] Serialize<T>(T value, bool writeIndented = false) =>
        JsonSerializer.SerializeToUtf8Bytes(value, CreateOptions(writeIndented));
}

public sealed class EvaluationContractException : Exception
{
    public EvaluationContractException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public EvaluationContractException(
        string errorCode,
        string message,
        Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}
