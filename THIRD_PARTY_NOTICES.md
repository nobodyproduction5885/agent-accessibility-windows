# Third-party notices

This private source tree references third-party packages that retain their own licenses.

## Interop.UIAutomationClient

`AgentAccess.Windows` references `Interop.UIAutomationClient` version `10.19041.0` for managed COM interop definitions for the native Windows UI Automation client interfaces, including `CUIAutomation8` and `IUIAutomation2`.

The package is distributed under the MIT License. The package's own license and notice terms remain authoritative.

AgentAccess uses the interop definitions only inside the isolated Windows provider boundary. The dependency does not add a shell, remote-control surface, raw-input injection, screenshot/OCR capability, or elevation broker.
