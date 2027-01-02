using YACMan.Core.ConnectionSettings.Mcp;

namespace YACMan.App.Mcp;

internal static class McpToolTips
{
    internal static string Describe(string toolId) => toolId switch
    {
        McpToolIds.ReadConnectionTree => "Find MCP-visible files, groups and servers and their active sessions. Always enabled.",
        McpToolIds.ListEventLogs => "List or search Windows event logs on a server.",
        McpToolIds.ReadEventLog => "Read events from Windows event logs on a server.",
        McpToolIds.ListFiles => "List files and folders on a server, optionally including subfolders.",
        McpToolIds.ReadFile => "Read a range of text lines from a file on a server.",
        McpToolIds.EditFile => "Replace one exact text match in an existing file on a server.",
        McpToolIds.CopyFileFromServer => "Copy a file from a server to the computer running YACMan, replacing the local destination.",
        McpToolIds.CopyFileToServer => "Copy a file from the computer running YACMan to a server, replacing the remote destination.",
        McpToolIds.RunCommand => "Run a PowerShell or SSH command on a server; commands can change remote data.",
        _ => "This tool is not recognized by this version of YACMan."
    };

    public static ToolTip Attach(CheckedListBox list, Func<object, string> toolId)
    {
        ToolTip tooltip = new();
        int hovered = -1;
        list.MouseMove += (_, e) =>
        {
            int index = list.IndexFromPoint(e.Location);
            if (index == hovered)
            {
                return;
            }
            tooltip.Hide(list);
            hovered = index;
            if (index >= 0)
            {
                string description = Describe(toolId(list.Items[index]));
                tooltip.SetToolTip(list, description);
                if (list.IsHandleCreated && list.Visible)
                {
                    tooltip.Show(description, list, e.X + 16, e.Y + 20, 8000);
                }
            }
            else
            {
                tooltip.SetToolTip(list, string.Empty);
            }
        };
        list.MouseLeave += (_, _) =>
        {
            tooltip.Hide(list);
            tooltip.SetToolTip(list, string.Empty);
            hovered = -1;
        };
        list.SelectedIndexChanged += (_, _) => list.AccessibleDescription = list.SelectedItem is { } item
            ? Describe(toolId(item)) : string.Empty;
        list.Disposed += (_, _) => tooltip.Dispose();
        return tooltip;
    }
}
