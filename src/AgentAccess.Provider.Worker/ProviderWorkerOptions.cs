using System.Globalization;
using AgentAccess.Provider.Protocol;

namespace AgentAccess.Provider.Worker;

internal sealed record ProviderWorkerOptions(
    string PipeName,
    string Nonce,
    long Generation,
    int ParentProcessId,
    int MaximumFrameBytes,
    TimeSpan HeartbeatInterval)
{
    public const int DefaultHeartbeatIntervalMilliseconds = 2000;
    public const int MinimumHeartbeatIntervalMilliseconds = 250;
    public const int MaximumHeartbeatIntervalMilliseconds = 60000;

    public static ProviderWorkerOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var values = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index++)
        {
            var name = args[index];
            if (!name.StartsWith("--", StringComparison.Ordinal)
                || index + 1 >= args.Length)
            {
                throw new ArgumentException(
                    $"Expected a bounded --name value pair near '{name}'.");
            }

            if (!values.TryAdd(name, args[++index]))
            {
                throw new ArgumentException(
                    $"Provider option '{name}' was supplied more than once.");
            }
        }

        var allowed = new HashSet<string>(
            [
                "--pipe",
                "--nonce",
                "--generation",
                "--parent-pid",
                "--max-frame-bytes",
                "--heartbeat-interval-ms"
            ],
            StringComparer.OrdinalIgnoreCase);
        var unknown = values.Keys.FirstOrDefault(key => !allowed.Contains(key));
        if (unknown is not null)
        {
            throw new ArgumentException(
                $"Unknown provider option '{unknown}'.");
        }

        var pipeName = Require(values, "--pipe");
        if (pipeName.Length > 200
            || pipeName.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not '-' and not '_' and not '.'))
        {
            throw new ArgumentException(
                "Provider pipe name contains invalid or excessive characters.");
        }

        var nonce = Require(values, "--nonce");
        if (nonce.Length is < 32 or > ProviderProtocolConstants.MaximumNonceLength
            || nonce.Any(character =>
                !char.IsAsciiLetterOrDigit(character)
                && character is not '-' and not '_'))
        {
            throw new ArgumentException(
                "Provider nonce violates the bounded startup contract.");
        }

        var generation = ParsePositiveLong(
            Require(values, "--generation"),
            "--generation");
        var parentProcessId = ParsePositiveInt(
            Require(values, "--parent-pid"),
            "--parent-pid");
        var maximumFrameBytes = ParsePositiveInt(
            Require(values, "--max-frame-bytes"),
            "--max-frame-bytes");
        if (maximumFrameBytes is < 1024
            or > ProviderProtocolConstants.MaximumFrameBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumFrameBytes));
        }

        var heartbeatIntervalMilliseconds = values.ContainsKey(
            "--heartbeat-interval-ms")
                ? ParsePositiveInt(
                    Require(values, "--heartbeat-interval-ms"),
                    "--heartbeat-interval-ms")
                : DefaultHeartbeatIntervalMilliseconds;
        if (heartbeatIntervalMilliseconds
                is < MinimumHeartbeatIntervalMilliseconds
                or > MaximumHeartbeatIntervalMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(heartbeatIntervalMilliseconds));
        }

        return new ProviderWorkerOptions(
            pipeName,
            nonce,
            generation,
            parentProcessId,
            maximumFrameBytes,
            TimeSpan.FromMilliseconds(heartbeatIntervalMilliseconds));
    }

    private static string Require(
        IReadOnlyDictionary<string, string> values,
        string name) =>
        values.TryGetValue(name, out var value)
        && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException(
                $"Required provider option '{name}' is missing.");

    private static long ParsePositiveLong(string raw, string name) =>
        long.TryParse(
            raw,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var value)
        && value > 0
            ? value
            : throw new ArgumentException(
                $"Provider option '{name}' must be a positive decimal integer.");

    private static int ParsePositiveInt(string raw, string name) =>
        int.TryParse(
            raw,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out var value)
        && value > 0
            ? value
            : throw new ArgumentException(
                $"Provider option '{name}' must be a positive decimal integer.");
}
