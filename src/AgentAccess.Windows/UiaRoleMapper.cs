using System.Windows.Automation;

namespace AgentAccess.Windows;

internal static class UiaRoleMapper
{
    public static string Map(ControlType? type)
    {
        if (type is null) return "unknown";
        if (type == ControlType.Button) return "button";
        if (type == ControlType.Calendar) return "calendar";
        if (type == ControlType.CheckBox) return "checkbox";
        if (type == ControlType.ComboBox) return "combobox";
        if (type == ControlType.Custom) return "custom";
        if (type == ControlType.DataGrid) return "datagrid";
        if (type == ControlType.DataItem) return "dataitem";
        if (type == ControlType.Document) return "document";
        if (type == ControlType.Edit) return "textbox";
        if (type == ControlType.Group) return "group";
        if (type == ControlType.Header) return "header";
        if (type == ControlType.HeaderItem) return "headeritem";
        if (type == ControlType.Hyperlink) return "link";
        if (type == ControlType.Image) return "image";
        if (type == ControlType.List) return "list";
        if (type == ControlType.ListItem) return "listitem";
        if (type == ControlType.Menu) return "menu";
        if (type == ControlType.MenuBar) return "menubar";
        if (type == ControlType.MenuItem) return "menuitem";
        if (type == ControlType.Pane) return "pane";
        if (type == ControlType.ProgressBar) return "progressbar";
        if (type == ControlType.RadioButton) return "radiobutton";
        if (type == ControlType.ScrollBar) return "scrollbar";
        if (type == ControlType.Separator) return "separator";
        if (type == ControlType.Slider) return "slider";
        if (type == ControlType.Spinner) return "spinner";
        if (type == ControlType.SplitButton) return "splitbutton";
        if (type == ControlType.StatusBar) return "statusbar";
        if (type == ControlType.Tab) return "tablist";
        if (type == ControlType.TabItem) return "tab";
        if (type == ControlType.Table) return "table";
        if (type == ControlType.Text) return "text";
        if (type == ControlType.Thumb) return "thumb";
        if (type == ControlType.TitleBar) return "titlebar";
        if (type == ControlType.ToolBar) return "toolbar";
        if (type == ControlType.ToolTip) return "tooltip";
        if (type == ControlType.Tree) return "tree";
        if (type == ControlType.TreeItem) return "treeitem";
        if (type == ControlType.Window) return "window";
        return type.ProgrammaticName.Replace("ControlType.", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
    }
}
