using System.Diagnostics;
using AgentAccess.Installation.Contracts;

namespace AgentAccess.Installation.Windows;

public sealed class WindowsInstallHealthProbe :
    AgentAccess.Installation.IInstallHealthProbe
{
    public Task<AgentAccess.Installation.InstallationHealthResult> ProbeAsync(
        string versionRoot,
        ReleaseManifest manifest,
        CancellationToken cancellationToken = default)
    {
        InstallationValidators.ValidateManifest(manifest);
        string? exactInformationalVersion = null;
        foreach (var entry in manifest.EntryPoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(Path.Combine(
                versionRoot,
                InstallationPathPolicy.NormalizeManifestPath(entry.Path)
                    .Replace('/', Path.DirectorySeparatorChar)));
            if (!AgentAccess.Installation.InstallationLayout.IsWithin(path, versionRoot)
                || !File.Exists(path))
            {
                return Task.FromResult(new AgentAccess.Installation.InstallationHealthResult(
                    false,
                    "INSTALLATION_HEALTH_ENTRY_POINT_MISSING",
                    "A required AgentAccess entry point is unavailable."));
            }
            var version = FileVersionInfo.GetVersionInfo(path).ProductVersion;
            if (string.IsNullOrWhiteSpace(version)
                || !IsManifestVersion(version, manifest.ProductVersion)
                || exactInformationalVersion is not null
                    && !string.Equals(
                        exactInformationalVersion,
                        version,
                        StringComparison.Ordinal))
            {
                return Task.FromResult(new AgentAccess.Installation.InstallationHealthResult(
                    false,
                    "INSTALLATION_HEALTH_VERSION_MISMATCH",
                    "The AgentAccess entry-point versions do not match the release manifest."));
            }
            exactInformationalVersion ??= version;
        }
        return Task.FromResult(new AgentAccess.Installation.InstallationHealthResult(
            true,
            "INSTALLATION_HEALTH_OK",
            "The staged AgentAccess entry points are present."));
    }

    private static bool IsManifestVersion(
        string informationalVersion,
        string manifestVersion) =>
        string.Equals(
            informationalVersion,
            manifestVersion,
            StringComparison.Ordinal)
        || informationalVersion.StartsWith(
            manifestVersion + "+",
            StringComparison.Ordinal);
}
