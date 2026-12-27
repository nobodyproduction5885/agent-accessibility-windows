namespace AgentAccess.Windows;

public sealed record UiaSnapshotOptions(int MaxDepth = 12, int MaxElements = 1200, int MaxValueLength = 4000)
{
    public UiaSnapshotOptions Clamp() => new(
        Math.Clamp(MaxDepth, 1, 40),
        Math.Clamp(MaxElements, 10, 10000),
        Math.Clamp(MaxValueLength, 0, 20000));
}
