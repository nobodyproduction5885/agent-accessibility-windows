namespace AgentAccess.Core;

public static class UiWindowSelector
{
    public static IReadOnlyList<UiWindowCandidate> Match(
        IEnumerable<UiWindowCandidate> windows,
        string? title = null,
        string? processName = null,
        long? nativeWindowHandle = null)
    {
        ArgumentNullException.ThrowIfNull(windows);

        IEnumerable<UiWindowCandidate> query = windows;
        if (nativeWindowHandle is not null)
        {
            query = query.Where(window => window.NativeWindowHandle == nativeWindowHandle.Value);
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            query = query.Where(window => window.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(processName))
        {
            query = query.Where(window =>
                window.ProcessName?.Contains(processName, StringComparison.OrdinalIgnoreCase) == true);
        }

        return query
            .OrderBy(window => window.ZOrder)
            .ThenBy(window => window.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
