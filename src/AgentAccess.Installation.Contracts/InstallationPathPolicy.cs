namespace AgentAccess.Installation.Contracts;

public static class InstallationPathPolicy
{
    private static readonly HashSet<string> ReservedDeviceNames = new(
        StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string NormalizeManifestPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > AgentAccessInstallationVersion.MaximumPathLength
            || value.Any(char.IsControl)
            || value.Contains(':', StringComparison.Ordinal)
            || value.StartsWith("\\\\", StringComparison.Ordinal)
            || Path.IsPathRooted(value))
        {
            throw InvalidPath();
        }

        var normalized = value.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.None);
        if (segments.Length == 0)
        {
            throw InvalidPath();
        }

        foreach (var segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment)
                || segment is "." or ".."
                || segment.EndsWith(' ')
                || segment.EndsWith('.')
                || ReservedDeviceNames.Contains(
                    Path.GetFileNameWithoutExtension(segment)))
            {
                throw InvalidPath();
            }
        }

        return string.Join('/', segments);
    }

    public static string ComparisonKey(string value) =>
        NormalizeManifestPath(value).ToUpperInvariant();

    public static bool IsExecutableOrLibrary(string value)
    {
        var extension = Path.GetExtension(NormalizeManifestPath(value));
        return extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".com", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".scr", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsForbiddenProductionPath(string value)
    {
        var normalized = NormalizeManifestPath(value);
        return normalized.Contains("SelfTest", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("SampleTarget", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("FaultTarget", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("evidence/", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("tests/", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".p12", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".key", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".pem", StringComparison.OrdinalIgnoreCase);
    }

    private static InstallationContractException InvalidPath() =>
        new(
            "INSTALLATION_PATH_INVALID",
            "The installation path is outside the bounded relative-path contract.");
}
