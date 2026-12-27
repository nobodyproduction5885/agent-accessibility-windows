using System.IO;
using System.Text;
using AgentAccess.DeveloperView;

namespace AgentAccess.Overlay;

internal static class AgentViewDiagnosticFileWriter
{
    public static Task WriteAsync(
        string path,
        AgentViewDiagnosticBundle bundle,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(bundle);
        return File.WriteAllTextAsync(
            path,
            AgentViewDiagnosticExporter.Serialize(bundle),
            new UTF8Encoding(false),
            cancellationToken);
    }
}
