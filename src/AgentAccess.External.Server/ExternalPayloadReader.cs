using System.Globalization;
using System.Text.Json;
using AgentAccess.External.Protocol;

namespace AgentAccess.External.Server;

internal sealed class ExternalPayloadReader
{
    private readonly Dictionary<string, JsonElement> _properties;

    public ExternalPayloadReader(
        JsonElement payload,
        IReadOnlyCollection<string> allowed,
        IReadOnlyCollection<string>? required = null)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw Invalid();
        }

        _properties = payload.EnumerateObject()
            .ToDictionary(
                property => property.Name,
                property => property.Value,
                StringComparer.Ordinal);
        if (_properties.Keys.Any(name => !allowed.Contains(name))
            || required is not null
                && required.Any(name => !_properties.ContainsKey(name)))
        {
            throw Invalid();
        }
    }

    public string RequireId(string name, int maximum = 128)
    {
        var value = RequireString(name, maximum);
        if (!ExternalProtocolValidator.IsIdentifier(value, maximum))
        {
            throw Invalid();
        }

        return value;
    }

    public string RequireString(string name, int maximum)
    {
        if (!_properties.TryGetValue(name, out var property)
            || property.ValueKind != JsonValueKind.String
            || property.GetString() is not { } value
            || string.IsNullOrWhiteSpace(value)
            || value.Length > maximum
            || value.Any(char.IsControl))
        {
            throw Invalid();
        }

        return value;
    }

    public string? OptionalString(string name, int maximum)
    {
        if (!_properties.TryGetValue(name, out var property)
            || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return property.ValueKind == JsonValueKind.String
            && property.GetString() is { } value
            && !string.IsNullOrWhiteSpace(value)
            && value.Length <= maximum
            && !value.Any(char.IsControl)
                ? value
                : throw Invalid();
    }

    public long RequirePositiveInt64(string name)
    {
        if (!_properties.TryGetValue(name, out var property)
            || property.ValueKind != JsonValueKind.Number
            || !property.TryGetInt64(out var value)
            || value <= 0)
        {
            throw Invalid();
        }

        return value;
    }

    public int OptionalInt32(
        string name,
        int fallback,
        int minimum,
        int maximum)
    {
        if (!_properties.TryGetValue(name, out var property))
        {
            return fallback;
        }

        return property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out var value)
            && value >= minimum
            && value <= maximum
                ? value
                : throw Invalid();
    }

    public long OptionalInt64(
        string name,
        long fallback,
        long minimum,
        long maximum)
    {
        if (!_properties.TryGetValue(name, out var property))
        {
            return fallback;
        }

        return property.ValueKind == JsonValueKind.Number
            && property.TryGetInt64(out var value)
            && value >= minimum
            && value <= maximum
                ? value
                : throw Invalid();
    }

    public string Query(IEnumerable<(string Name, string? Value)> values)
    {
        var query = values
            .Where(item => item.Value is not null)
            .Select(item =>
                $"{Uri.EscapeDataString(item.Name)}={Uri.EscapeDataString(item.Value!)}")
            .ToArray();
        return query.Length == 0
            ? string.Empty
            : "?" + string.Join("&", query);
    }

    public string IntQuery(
        IEnumerable<(string Name, long? Value)> values)
    {
        return Query(values.Select(item => (
            item.Name,
            item.Value?.ToString(
                CultureInfo.InvariantCulture))));
    }

    private static ExternalProtocolException Invalid() =>
        new(
            "EXTERNAL_PAYLOAD_INVALID",
            "The external operation payload is invalid.");
}
