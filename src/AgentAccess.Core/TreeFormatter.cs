using System.Text;

namespace AgentAccess.Core;

public static class TreeFormatter
{
    public static string Format(UiSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var builder = new StringBuilder();
        builder.AppendLine($"Window: {Sanitize(snapshot.Window.Title)} [{snapshot.Window.ProcessName ?? "unknown"}:{snapshot.Window.ProcessId}] hwnd={snapshot.Window.NativeWindowHandle}");
        builder.AppendLine($"Snapshot: {snapshot.Id} schema={snapshot.SchemaVersion} @ {snapshot.CapturedAtUtc:O}");
        builder.AppendLine($"Elements: {snapshot.Elements.Count}{(snapshot.Truncated ? " (truncated)" : string.Empty)}");
        builder.AppendLine();

        foreach (var element in snapshot.Elements)
        {
            var prefix = new string(' ', Math.Max(0, element.Depth) * 2);
            var focused = element.State.Focused ? " [focused]" : string.Empty;
            var disabled = element.State.Enabled ? string.Empty : " [disabled]";
            var offscreen = element.State.Offscreen ? " [offscreen]" : string.Empty;
            var selected = element.State.Selected == true ? " [selected]" : string.Empty;
            var toggle = element.State.ToggleState is null ? string.Empty : $" [toggle={element.State.ToggleState}]";
            var expansion = element.State.ExpandCollapseState is null ? string.Empty : $" [expand={element.State.ExpandCollapseState}]";
            var range = element.State.RangeValue is null ? string.Empty : $" [range={element.State.RangeValue:0.###}]";
            var value = string.IsNullOrWhiteSpace(element.Value) ? string.Empty : $" = \"{Sanitize(element.Value)}\"";
            var name = string.IsNullOrWhiteSpace(element.Name)
                ? FirstNonEmpty(element.AutomationId, element.LocalizedControlType, element.ClassName, "unnamed")
                : element.Name;

            builder.Append(prefix)
                .Append(element.Id)
                .Append(' ')
                .Append(element.Role)
                .Append(" \"")
                .Append(Sanitize(name))
                .Append('"')
                .Append(value)
                .Append(focused)
                .Append(disabled)
                .Append(offscreen)
                .Append(selected)
                .Append(toggle)
                .Append(expansion)
                .Append(range)
                .AppendLine();
        }

        return builder.ToString();
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    private static string Sanitize(string value) =>
        value.Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
}
