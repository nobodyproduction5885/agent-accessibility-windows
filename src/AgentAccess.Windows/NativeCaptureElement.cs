using System.Windows;
using System.Windows.Automation;
using ManagedElement = System.Windows.Automation.AutomationElement;
using UIA = Interop.UIAutomationClient;

namespace AgentAccess.Windows;

// One bounded traversal keeps its existing snapshot semantics. Only explicit
// action-capable capture owns a native client; observation retains managed reads.
internal sealed class NativeCaptureElement
{
    static NativeCaptureElement()
    {
        // LookupById reads the metadata registry; populate the well-known control
        // types even when no managed AutomationElement has ever been created.
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(ControlType).TypeHandle);
    }

    private readonly UIA.IUIAutomation? _client;
    private readonly UIA.IUIAutomationElement? _native;
    private readonly ManagedElement? _observation;

    internal NativeCaptureElement(UIA.IUIAutomation client, UIA.IUIAutomationElement native)
    {
        _client = client;
        _native = native;
    }

    private NativeCaptureElement(ManagedElement observation) => _observation = observation;

    // Accessing this during observation fails closed. The registry stores only
    // this native reference and immutable capture-time identity, never this wrapper.
    internal UIA.IUIAutomationElement Native => _native
        ?? throw new InvalidOperationException("Observation capture has no mutation authority.");

    internal static NativeCaptureElement FromHandle(IntPtr handle, bool actionAuthority)
    {
        if (!actionAuthority)
            return new NativeCaptureElement(ManagedElement.FromHandle(handle));
        UIA.IUIAutomation client = new UIA.CUIAutomation8();
        var client2 = (UIA.IUIAutomation2)client;
        client2.AutoSetFocus = 0;
        BackgroundSafeUiaActionClient.RequireAutomaticFocusDisabled(client2);
        return new NativeCaptureElement(client, client.ElementFromHandle(handle));
    }

    internal NativeCaptureElement? FirstChild()
    {
        if (_observation is { } observation)
        {
            var child = TreeWalker.ControlViewWalker.GetFirstChild(observation);
            return child is null ? null : new NativeCaptureElement(child);
        }
        var native = _client!.ControlViewWalker.GetFirstChildElement(Native);
        return native is null ? null : new NativeCaptureElement(_client, native);
    }

    internal NativeCaptureElement? NextSibling()
    {
        if (_observation is { } observation)
        {
            var sibling = TreeWalker.ControlViewWalker.GetNextSibling(observation);
            return sibling is null ? null : new NativeCaptureElement(sibling);
        }
        var native = _client!.ControlViewWalker.GetNextSiblingElement(Native);
        return native is null ? null : new NativeCaptureElement(_client, native);
    }

    internal int[] FocusedRuntimeId() => _observation is not null
        ? ManagedElement.FocusedElement?.GetRuntimeId() ?? []
        : _client!.GetFocusedElement()?.GetRuntimeId() ?? [];

    internal int[] GetRuntimeId() => _observation is { } observation
        ? observation.GetRuntimeId() : Native.GetRuntimeId() ?? [];

    internal Properties Current => new(_native, _observation);

    internal object GetCurrentPropertyValue(AutomationProperty property, bool ignoreDefaultValue)
    {
        if (_observation is { } observation)
            return observation.GetCurrentPropertyValue(property, ignoreDefaultValue);
        var value = Native.GetCurrentPropertyValueEx(property.Id, ignoreDefaultValue ? 1 : 0);
        if (value is int number)
        {
            if (property == TogglePattern.ToggleStateProperty) return (ToggleState)number;
            if (property == ExpandCollapsePattern.ExpandCollapseStateProperty)
                return (ExpandCollapseState)number;
        }
        return value;
    }

    internal readonly record struct Properties(UIA.IUIAutomationElement? Element, ManagedElement? Observation)
    {
        internal string Name => Element is { } native ? native.CurrentName : Observation!.Current.Name;
        internal string AutomationId => Element is { } native ? native.CurrentAutomationId : Observation!.Current.AutomationId;
        internal string ClassName => Element is { } native ? native.CurrentClassName : Observation!.Current.ClassName;
        internal string FrameworkId => Element is { } native ? native.CurrentFrameworkId : Observation!.Current.FrameworkId;
        internal string LocalizedControlType => Element is { } native ? native.CurrentLocalizedControlType : Observation!.Current.LocalizedControlType;
        internal ControlType ControlType => Element is { } native ? ControlType.LookupById(native.CurrentControlType) : Observation!.Current.ControlType;
        internal bool IsEnabled => Element is { } native ? native.CurrentIsEnabled != 0 : Observation!.Current.IsEnabled;
        internal bool IsOffscreen => Element is { } native ? native.CurrentIsOffscreen != 0 : Observation!.Current.IsOffscreen;
        internal bool HasKeyboardFocus => Element is { } native ? native.CurrentHasKeyboardFocus != 0 : Observation!.Current.HasKeyboardFocus;
        internal bool IsKeyboardFocusable => Element is { } native ? native.CurrentIsKeyboardFocusable != 0 : Observation!.Current.IsKeyboardFocusable;
        internal bool IsPassword => Element is { } native ? native.CurrentIsPassword != 0 : Observation!.Current.IsPassword;
        internal int ProcessId => Element is { } native ? native.CurrentProcessId : Observation!.Current.ProcessId;
        internal long NativeWindowHandle => Element is { } native ? native.CurrentNativeWindowHandle.ToInt64() : Observation!.Current.NativeWindowHandle;
        internal Rect BoundingRectangle
        {
            get
            {
                if (Observation is { } observation) return observation.Current.BoundingRectangle;
                var bounds = Element!.CurrentBoundingRectangle;
                return new Rect(bounds.left, bounds.top,
                    Math.Max(0, bounds.right - bounds.left), Math.Max(0, bounds.bottom - bounds.top));
            }
        }
    }
}
