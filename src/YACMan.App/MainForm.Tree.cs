using System.ComponentModel;
using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Storage;

namespace YACMan.App;

public partial class MainForm
{
    private sealed record TreeSelection(Guid FileId, Guid? GroupId, Guid? EntryId);
    private readonly ContextMenuStrip treeMenu = new();
    private readonly ToolStripMenuItem connectItem = new("&Connect");
    private readonly ToolStripMenuItem disconnectItem = new("&Disconnect");
    private readonly ToolStripMenuItem addGroupItem = new("Add &group...");
    private readonly ToolStripMenuItem addServerItem = new("Add &server...");
    private readonly ToolStripMenuItem editItem = new("&Edit...");
    private readonly ToolStripMenuItem profilesItem = new("Credential &profiles...");
    private readonly ToolStripMenuItem deleteItem = new("&Delete...");

    private void InitializeTreeCommands()
    {
        treeMenu.Items.AddRange([connectItem, disconnectItem, addGroupItem, addServerItem, editItem, profilesItem, deleteItem]);
        treeMenu.Opening += TreeMenu_Opening;
        connectItem.Click += ConnectItem_Click;
        disconnectItem.Click += DisconnectItem_Click;
        addGroupItem.Click += AddGroup_Click;
        addServerItem.Click += AddServer_Click;
        editItem.Click += EditTreeItem_Click;
        profilesItem.Click += FileProfiles_Click;
        deleteItem.Click += DeleteTreeItem_Click;
        connectionTree.ContextMenuStrip = treeMenu;
        connectionTree.MouseDown += ConnectionTree_MouseDown;
        connectionTree.NodeMouseDoubleClick += ConnectionTree_NodeMouseDoubleClick;
        connectionTree.GotFocus += ConnectionTree_FocusChanged;
        connectionTree.LostFocus += ConnectionTree_FocusChanged;
        connectionTree.SystemColorsChanged += ConnectionTree_SystemColorsChanged;
        connectionTree.Disposed += ConnectionTree_Disposed;
        UpdateTreeColors();
    }

    private void ConnectionTree_FocusChanged(object? sender, EventArgs e) => UpdateTreeColors();

    private void ConnectionTree_SystemColorsChanged(object? sender, EventArgs e)
    {
        UpdateTreeColors();
        RebuildTreeIcons(connectionTree.DeviceDpi);
    }

    private void UpdateTreeColors()
    {
        connectionTree.BackColor = SystemColors.Window;
        connectionTree.ForeColor = connectionTree.Focused || SystemInformation.HighContrast
            ? SystemColors.WindowText : SystemColors.GrayText;
    }

    private void InitializeTreeIcons()
    {
        RebuildTreeIcons(DeviceDpi);
        DpiChanged += MainForm_DpiChanged;
    }

    private void MainForm_DpiChanged(object? sender, DpiChangedEventArgs e) => RebuildTreeIcons(e.DeviceDpiNew);

    private void RebuildTreeIcons(int dpi)
    {
        TreeIcons icons = new(dpi);
        TreeIcons? previous = treeIcons;
        treeIcons = icons;
        connectionTree.ImageList = icons.Images;
        previous?.Dispose();
    }

    private void UpdateActiveEntryIcon()
    {
        if (activeSelection is not { } active || workspace is null)
        {
            return;
        }
        ConnectionEntry? entry = workspace.Files.FirstOrDefault(file => file.Document.Id == active.FileId)?.Document.Groups
            .FirstOrDefault(group => group.Id == active.GroupId)?.Entries.FirstOrDefault(item => item.Id == active.EntryId);
        TreeNode? node = connectionTree.Nodes.Cast<TreeNode>()
            .SelectMany(root => root.Nodes.Cast<TreeNode>())
            .SelectMany(group => group.Nodes.Cast<TreeNode>())
            .FirstOrDefault(item => item.Tag is TreeSelection selection && IsActiveEntry(selection));
        if (entry is not null && node is not null)
        {
            string key = TreeIcons.EntryKey(entry.ConnectionType, sessionConnected);
            node.ImageKey = node.SelectedImageKey = key;
        }
    }

    private void ConnectionTree_Disposed(object? sender, EventArgs e)
    {
        treeMenu.Dispose();
        treeIcons?.Dispose();
        treeIcons = null;
    }

    private void ConnectionTree_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            connectionTree.SelectedNode = connectionTree.GetNodeAt(e.Location);
        }
    }

    private void TreeMenu_Opening(object? sender, CancelEventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is not TreeSelection selection)
        {
            e.Cancel = true;
            return;
        }
        bool isEntry = selection.EntryId is not null;
        connectItem.Visible = disconnectItem.Visible = isEntry;
        connectItem.Enabled = isEntry && workspace is not null && secrets is not null && !connectionActive && !connectionBusy && !cleanupFailed;
        disconnectItem.Enabled = isEntry && connectionActive && !connectionBusy && !cleanupPending && !cleanupFailed && IsActiveEntry(selection);
        addGroupItem.Visible = selection.GroupId is null;
        addServerItem.Visible = selection.GroupId is not null && selection.EntryId is null;
        editItem.Visible = true;
        editItem.Text = "&Edit...";
        profilesItem.Visible = selection.GroupId is null;
        deleteItem.Visible = selection.GroupId is not null;
    }

    private async void ConnectItem_Click(object? sender, EventArgs e) => await ConnectSelectedAsync();

    private void DisconnectItem_Click(object? sender, EventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is TreeSelection selection && IsActiveEntry(selection) &&
            connectionActive && !connectionBusy && !cleanupPending && !cleanupFailed)
        {
            DisconnectSession();
        }
    }

    private async void ConnectionTree_NodeMouseDoubleClick(object? sender, TreeNodeMouseClickEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Node.Tag is not TreeSelection { EntryId: not null })
        {
            return;
        }

        connectionTree.SelectedNode = e.Node;
        await ConnectSelectedAsync();
    }

    private bool IsActiveEntry(TreeSelection selection) => activeSelection is { } active &&
        selection.FileId == active.FileId && selection.EntryId == active.EntryId;

    private void FileProfiles_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file)
        {
            return;
        }

        using CredentialProfilesDialog dialog = new(workspace, secrets, file.Document.Id);
        dialog.ShowDialog(this);
        RefreshTree(new(file.Document.Id, null, null));
    }

    private void AddGroup_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file)
        {
            return;
        }

        using GroupEditDialog dialog = new(workspace.Workspace, file.Document.Id, secrets);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        ConnectionGroup group = new(Guid.NewGuid(), dialog.ItemName, [], dialog.ResultOverrides, dialog.Color);
        if (RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.AddGroup(file.Document, group), dialog.NewSecret)))
        {
            RefreshTree(new(file.Document.Id, group.Id, null));
        }
    }

    private void AddServer_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId })
        {
            return;
        }

        using ConnectionEditDialog dialog = new(workspace.Workspace, file.Document.Id, groupId, secrets);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        ConnectionEntry entry = new(Guid.NewGuid(), dialog.ItemName, dialog.ConnectionType, dialog.Host, dialog.ResultOverrides);
        if (RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.AddEntry(file.Document, groupId, entry), dialog.NewSecret)))
        {
            RefreshTree(new(file.Document.Id, groupId, entry.Id));
        }
    }

    private void EditTreeItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection selection)
        {
            return;
        }

        if (selection.GroupId is not { } groupId)
        {
            using FileEditDialog dialog = new(workspace.Workspace, file.Document, secrets);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file.Document, dialog.ResultOverrides), dialog.NewSecret));
            return;
        }
        ConnectionGroup group = file.Document.Groups.First(item => item.Id == groupId);
        if (selection.EntryId is not { } entryId)
        {
            using GroupEditDialog dialog = new(workspace.Workspace, file.Document.Id, secrets, group);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditGroup(file.Document, groupId, dialog.ItemName, dialog.ResultOverrides, dialog.Color), dialog.NewSecret));
            return;
        }
        ConnectionEntry entry = group.Entries.First(item => item.Id == entryId);
        using ConnectionEditDialog editor = new(workspace.Workspace, file.Document.Id, groupId, secrets, entry);
        if (editor.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditEntry(file.Document, groupId, entryId,
            editor.ItemName, editor.Host, editor.ResultOverrides), editor.NewSecret));
    }

    private void DeleteTreeItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId } selection)
        {
            return;
        }

        ConnectionGroup group = file.Document.Groups.First(item => item.Id == groupId);
        if (activeSelection is { } active && active.FileId == selection.FileId &&
            (selection.EntryId is null ? active.GroupId == groupId : IsActiveEntry(selection)))
        {
            MessageBox.Show(this, "Disconnect the active server before deleting it or its group.", "Active connection", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string name = selection.EntryId is { } entryId ? group.Entries.First(item => item.Id == entryId).Name : group.Name;
        string message = selection.EntryId is null
            ? $"Delete group '{name}' and its {group.Entries.Count} server(s)?"
            : $"Delete server '{name}'?";
        if (MessageBox.Show(this, message, "Confirm deletion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        if (RunFileAction(() => workspace.UpdateDocument(selection.EntryId is { } id
            ? ConnectionDocumentEditor.DeleteEntry(file.Document, groupId, id)
            : ConnectionDocumentEditor.DeleteGroup(file.Document, groupId))))
        {
            RefreshTree(selection.EntryId is null ? new(file.Document.Id, null, null) : new(file.Document.Id, groupId, null));
        }
    }
}
