using System.ComponentModel;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Storage;

namespace YACMan.App;

public partial class MainForm
{
    private sealed record TreeSelection(Guid FileId, Guid? GroupId, Guid? EntryId);
    private readonly ContextMenuStrip treeMenu = new();
    private readonly ToolStripMenuItem addGroupItem = new("Add &group...");
    private readonly ToolStripMenuItem addServerItem = new("Add &server...");
    private readonly ToolStripMenuItem editItem = new("&Edit...");
    private readonly ToolStripMenuItem deleteItem = new("&Delete...");

    private void InitializeTreeCommands()
    {
        treeMenu.Items.AddRange([addGroupItem, addServerItem, editItem, deleteItem]);
        treeMenu.Opening += TreeMenu_Opening;
        addGroupItem.Click += AddGroup_Click;
        addServerItem.Click += AddServer_Click;
        editItem.Click += EditTreeItem_Click;
        deleteItem.Click += DeleteTreeItem_Click;
        connectionTree.ContextMenuStrip = treeMenu;
        connectionTree.MouseDown += ConnectionTree_MouseDown;
        connectionTree.Disposed += ConnectionTree_Disposed;
    }

    private void ConnectionTree_Disposed(object? sender, EventArgs e) => treeMenu.Dispose();

    private void ConnectionTree_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) connectionTree.SelectedNode = connectionTree.GetNodeAt(e.Location);
    }

    private void TreeMenu_Opening(object? sender, CancelEventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is not TreeSelection selection)
        {
            e.Cancel = true;
            return;
        }
        addGroupItem.Visible = selection.GroupId is null;
        addServerItem.Visible = selection.GroupId is not null && selection.EntryId is null;
        editItem.Visible = true;
        editItem.Text = "&Edit...";
        deleteItem.Visible = selection.GroupId is not null;
    }

    private void AddGroup_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file) return;
        using GroupEditDialog dialog = new(workspace.Workspace, file.Document.Id, secrets);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ConnectionGroup group = new(Guid.NewGuid(), dialog.ItemName, [], dialog.ResultOverrides);
        if (RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.AddGroup(file.Document, group), dialog.NewSecret)))
            RefreshTree(new(file.Document.Id, group.Id, null));
    }

    private void AddServer_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId }) return;
        using ConnectionEditDialog dialog = new(workspace.Workspace, file.Document.Id, groupId, secrets);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        ConnectionEntry entry = new(Guid.NewGuid(), dialog.ItemName, dialog.ConnectionType, dialog.Host, dialog.ResultOverrides);
        if (RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.AddEntry(file.Document, groupId, entry), dialog.NewSecret)))
            RefreshTree(new(file.Document.Id, groupId, entry.Id));
    }

    private void EditTreeItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection selection) return;
        if (selection.GroupId is not { } groupId)
        {
            using FileEditDialog dialog = new(workspace.Workspace, file.Document, secrets);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file.Document, dialog.ResultOverrides), dialog.NewSecret));
            return;
        }
        ConnectionGroup group = file.Document.Groups.First(item => item.Id == groupId);
        if (selection.EntryId is not { } entryId)
        {
            using GroupEditDialog dialog = new(workspace.Workspace, file.Document.Id, secrets, group);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditGroup(file.Document, groupId, dialog.ItemName, dialog.ResultOverrides), dialog.NewSecret));
            return;
        }
        ConnectionEntry entry = group.Entries.First(item => item.Id == entryId);
        using ConnectionEditDialog editor = new(workspace.Workspace, file.Document.Id, groupId, secrets, entry);
        if (editor.ShowDialog(this) != DialogResult.OK) return;
        RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditEntry(file.Document, groupId, entryId,
            editor.ItemName, editor.Host, editor.ResultOverrides), editor.NewSecret));
    }

    private void DeleteTreeItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId } selection) return;
        ConnectionGroup group = file.Document.Groups.First(item => item.Id == groupId);
        string name = selection.EntryId is { } entryId ? group.Entries.First(item => item.Id == entryId).Name : group.Name;
        string message = selection.EntryId is null
            ? $"Delete group '{name}' and its {group.Entries.Count} server(s)?"
            : $"Delete server '{name}'?";
        if (MessageBox.Show(this, message, "Confirm deletion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        if (RunFileAction(() => workspace.UpdateDocument(selection.EntryId is { } id
            ? ConnectionDocumentEditor.DeleteEntry(file.Document, groupId, id)
            : ConnectionDocumentEditor.DeleteGroup(file.Document, groupId))))
            RefreshTree(selection.EntryId is null ? new(file.Document.Id, null, null) : new(file.Document.Id, groupId, null));
    }
}
