using YACMan.Core.ConnectionTree;

namespace YACMan.App;

public partial class MainForm
{
    private sealed record SessionNodeSelection(TreeSelection Server, Guid Id);

    private void SyncSessionNodes(TreeSelection server, TreeNode? node)
    {
        if (node is null)
        {
            return;
        }
        object? previous = connectionTree.SelectedNode?.Tag;
        bool selectedChild = node.TreeView == connectionTree && previous is SessionNodeSelection child && child.Server == server;
        if (GetConnectionEntry(server) is { } entry)
        {
            UpdateEntryIcon(server, entry, node);
        }
        List<PowerShellSessionState> sessions = powerShellSessions.GetValueOrDefault(server) ?? [];
        List<(SessionNodeSelection Selection, string Text, string Icon)> desired = [];
        desired.AddRange(sessions.Select(item => (new SessionNodeSelection(server, item.Id),
            $"PowerShell {item.Number}{(item.CleanupPending ? " (disconnecting)" : item.Error is not null ? " (error)" : "")}",
            TreeIcons.EntryKey(ConnectionType.Ssh, item.Connected || (!item.CleanupPending && item.Error is null)))));
        desired.AddRange((sshChildSessions.GetValueOrDefault(server) ?? []).Select(item =>
            (new SessionNodeSelection(server, item.Id),
            $"SSH {item.Number}{(item.Removing || item.Manager.HasPendingCleanup ? " (disconnecting)" : item.Connecting ? "" : item.Manager.HasError(server) ? " (error)" : item.Manager.IsConnected(server) ? "" : " (disconnected)")}",
            TreeIcons.EntryKey(ConnectionType.Ssh, item.Manager.IsConnected(server) ||
                (item.Connecting && !item.Manager.HasError(server))))));
        bool same = node.Nodes.Count == desired.Count && node.Nodes.Cast<TreeNode>().Zip(desired)
            .All(pair => Equals(pair.First.Tag, pair.Second.Selection) && pair.First.Text == pair.Second.Text && pair.First.ImageKey == pair.Second.Icon);
        if (same)
        {
            if (node.TreeView == connectionTree)
            {
                UpdateSessionTabs();
            }
            return;
        }
        node.Nodes.Clear();
        foreach ((SessionNodeSelection selection, string text, string icon) in desired)
        {
            node.Nodes.Add(new TreeNode(text) { Tag = selection, ImageKey = icon, SelectedImageKey = icon });
        }
        if (selectedChild)
        {
            connectionTree.SelectedNode = node.Nodes.Cast<TreeNode>().FirstOrDefault(item => Equals(item.Tag, previous)) ?? node;
        }
        if (node.TreeView == connectionTree)
        {
            UpdateSessionTabs();
        }
    }

    private void SelectSessionNode(TreeSelection server, Guid id)
    {
        TreeNode? serverNode = FindEntryNode(server);
        if (serverNode is null)
        {
            return;
        }
        serverNode.Expand();
        TreeNode? child = serverNode.Nodes.Cast<TreeNode>()
            .FirstOrDefault(item => item.Tag is SessionNodeSelection selected && selected.Id == id);
        if (child is not null)
        {
            connectionTree.SelectedNode = child;
            child.EnsureVisible();
            ShowSelectedSession();
        }
    }

    private void DisplaySelectedSession()
    {
        object? tag = connectionTree.SelectedNode?.Tag;
        SessionNodeSelection? child = tag as SessionNodeSelection;
        TreeSelection? server = tag as TreeSelection ?? child?.Server;
        foreach (PowerShellSessionState state in powerShellSessions.Values.SelectMany(items => items))
        {
            state.Terminal.Visible = child is not null && state.Id == child.Id;
        }
        foreach (SshChildSessionState state in sshChildSessions.Values.SelectMany(items => items))
        {
            state.Panel.Visible = child is not null && state.Id == child.Id;
        }
        if (child is not null && FindPowerShellState(child) is { } selected)
        {
            sessionManager.ShowSelection(null);
            selected.Terminal.BringToFront();
            selected.Terminal.Focus();
        }
        else if (child is not null && FindSshChild(child) is { } ssh)
        {
            sessionManager.ShowSelection(null);
            ssh.Manager.ShowSelection(ssh.Server);
            ssh.Panel.BringToFront();
            ssh.Panel.SelectNextControl(null, true, true, true, false);
        }
        else
        {
            sessionManager.ShowSelection(server);
        }
    }

    private string GetServerName(TreeSelection selection)
    {
        if (selection.EntryId is { } entryId && workspace is not null)
        {
            ConnectionDocument file = workspace.Workspace.Files.FirstOrDefault(item => item.Id == selection.FileId)
                ?? throw new KeyNotFoundException("The selected connection file is not open.");
            return file.FindEntry(entryId).Name;
        }
        return "server";
    }
}
