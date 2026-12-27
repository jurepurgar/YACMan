using YACMan.Core.ConnectionTree;

namespace YACMan.App;

public partial class MainForm
{
    private readonly ToolStrip sessionTabs = new()
    {
        AccessibleName = "Open sessions",
        Dock = DockStyle.Top,
        GripStyle = ToolStripGripStyle.Hidden,
        RenderMode = ToolStripRenderMode.System,
        Visible = false
    };

    private void InitializeSessionTabs()
    {
        workspaceSplit.Panel2.Controls.Add(sessionTabs);
        sessionTabs.SendToBack();
    }

    private void UpdateSessionTabs()
    {
        if (workspace?.ShowSessionTabs != true)
        {
            sessionTabs.Visible = false;
            return;
        }

        List<(object Selection, string Text, string ToolTip, string Icon)> desired = [];
        foreach (TreeSelection server in sessionManager.Selections.Concat(sessionManager.PendingOperations).Distinct())
        {
            if (FindEntryNode(server) is { } node)
            {
                desired.Add((server, node.Text, node.FullPath, node.ImageKey));
            }
        }
        foreach (SshChildSessionState state in sshChildSessions.Values.SelectMany(items => items))
        {
            AddChildSessionTab(desired, state.Server, state.Id);
        }
        foreach (PowerShellSessionState state in powerShellSessions.Values.SelectMany(items => items))
        {
            AddChildSessionTab(desired, state.Server, state.Id);
        }

        HashSet<object> selections = [.. desired.Select(item => item.Selection)];
        foreach (ToolStripItem item in sessionTabs.Items.Cast<ToolStripItem>().ToArray())
        {
            if (item.Tag is null || !selections.Contains(item.Tag))
            {
                sessionTabs.Items.Remove(item);
                item.Dispose();
            }
        }
        object? selected = connectionTree.SelectedNode?.Tag;
        foreach ((object selection, string text, string toolTip, string icon) in desired)
        {
            ToolStripButton? button = sessionTabs.Items.OfType<ToolStripButton>()
                .FirstOrDefault(item => Equals(item.Tag, selection));
            if (button is null)
            {
                button = new ToolStripButton
                {
                    Tag = selection,
                    DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                    ImageScaling = ToolStripItemImageScaling.None,
                    Padding = new Padding(6, 2, 6, 2)
                };
                button.Click += SessionTab_Click;
                sessionTabs.Items.Add(button);
            }
            button.Text = text.Replace("&", "&&");
            button.ImageKey = icon;
            button.ToolTipText = toolTip;
            button.Checked = Equals(selection, selected);
        }
        sessionTabs.Visible = desired.Count > 0;
    }

    private void AddChildSessionTab(List<(object Selection, string Text, string ToolTip, string Icon)> desired, TreeSelection server, Guid id)
    {
        if (FindEntryNode(server) is not { } node)
        {
            return;
        }
        SessionNodeSelection selection = new(server, id);
        TreeNode? child = node.Nodes.Cast<TreeNode>().FirstOrDefault(item => Equals(item.Tag, selection));
        if (child is not null)
        {
            desired.Add((selection, $"{node.Text} - {child.Text}", child.FullPath, child.ImageKey));
        }
    }

    private void SessionTab_Click(object? sender, EventArgs e)
    {
        object? selection = (sender as ToolStripItem)?.Tag;
        TreeNode? node = selection switch
        {
            TreeSelection server => FindEntryNode(server),
            SessionNodeSelection child => FindEntryNode(child.Server)?.Nodes.Cast<TreeNode>()
                .FirstOrDefault(item => Equals(item.Tag, child)),
            _ => null
        };
        if (node is not null)
        {
            connectionTree.SelectedNode = node;
            node.EnsureVisible();
            ShowSelectedSession();
        }
    }
}
