using AgentAccess.Core;

namespace AgentAccess.Windows;

public sealed class UiaObservationWindowProbe : IUiObservationWindowProbe
{
    public bool IsWindowAlive(long nativeWindowHandle) =>
        NativeMethods.IsValidWindowHandle(nativeWindowHandle);
}
