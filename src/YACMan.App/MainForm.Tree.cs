using System.ComponentModel;
using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Storage;

namespace YACMan.App;

public partial class MainForm
{
    private readonly ContextMenuStrip treeMenu = new();
    private readonly ToolStripMenuItem connectItem = new("&Connect");
    private readonly ToolStripMenuItem connectAsItem = new("Connect as...");
    private readonly ToolStripMenuItem reconnectItem = new("&Reconnect");
    private readonly ToolStripMenuItem disconnectItem = new("&Disconnect");
    private readonly ToolStripMenuItem connectGroupItem = new("&Connect group");
    private readonly ToolStripMenuItem reconnectGroupItem = new("&Reconnect RDP sessions");
    private readonly ToolStripMenuItem disconnectGroupItem = new("&Disconnect group");
    private readonly ToolStripMenuItem logoffGroupItem = new("Log &off RDP sessions...");
    private bool groupOperationInProgress;
    private readonly HashSet<TreeSelection> groupReconnectEntries = [];
    private readonly ToolStripMenuItem powerShellItem = new("New PowerShell session...");
    private readonly ToolStripMenuItem powerShellAsItem = new("New PowerShell session as...");
    private readonly ToolStripMenuItem sshSessionItem = new("New SSH session...");
    private readonly ToolStripMenuItem sshSessionAsItem = new("New SSH session as...");
    private readonly ToolStripMenuItem listSessionsItem = new("List &sessions...");
    private readonly ToolStripMenuItem logoffSessionItem = new("Log &off RDP session...");
    private readonly ToolStripMenuItem addGroupItem = new("Add &group...");
    private readonly ToolStripMenuItem addServerItem = new("Add &server...");
    private readonly ToolStripMenuItem quickConnectItem = new("Quick &Connect...");
    private readonly ToolStripMenuItem removeQuickConnectItem = new("Remove temporary connection");
    private readonly Dictionary<TreeSelection, QuickConnectProtocol> quickConnectEntries = [];
    private readonly ToolStripMenuItem editItem = new("&Edit...");
    private readonly ToolStripMenuItem profilesItem = new("Credential &profiles...");
    private readonly ToolStripMenuItem closeTreeFileItem = new("&Close file");
    private readonly ToolStripMenuItem deleteItem = new("&Delete...");

    private void InitializeTreeCommands()
    {
        treeMenu.Items.AddRange([connectItem, connectAsItem, powerShellItem, powerShellAsItem, sshSessionItem, sshSessionAsItem, listSessionsItem, logoffSessionItem, reconnectItem, disconnectItem,
            connectGroupItem, reconnectGroupItem, disconnectGroupItem, logoffGroupItem, addGroupItem, addServerItem, quickConnectItem, removeQuickConnectItem, editItem, profilesItem, closeTreeFileItem, deleteItem]);
        treeMenu.Opening += TreeMenu_Opening;
        connectItem.Click += ConnectItem_Click;
        connectGroupItem.Click += ConnectGroupItem_Click;
        reconnectGroupItem.Click += ReconnectGroupItem_Click;
        disconnectGroupItem.Click += DisconnectGroupItem_Click;
        logoffGroupItem.Click += LogoffGroupItem_Click;
        connectAsItem.Click += async (_, _) => await ConnectAsAsync(AlternateConnection.Main);
        powerShellItem.Click += PowerShellItem_Click;
        powerShellAsItem.Click += async (_, _) => await ConnectAsAsync(AlternateConnection.PowerShell);
        sshSessionItem.Click += SshSessionItem_Click;
        sshSessionAsItem.Click += async (_, _) => await ConnectAsAsync(AlternateConnection.Ssh);
        listSessionsItem.Click += ListSessionsItem_Click;
        logoffSessionItem.Click += LogoffSessionItem_Click;
        reconnectItem.Click += ReconnectItem_Click;
        disconnectItem.Click += DisconnectItem_Click;
        addGroupItem.Click += AddGroup_Click;
        addServerItem.Click += AddServer_Click;
        quickConnectItem.Click += QuickConnectItem_Click;
        removeQuickConnectItem.Click += RemoveQuickConnectItem_Click;
        editItem.Click += EditTreeItem_Click;
        profilesItem.Click += FileProfiles_Click;
        closeTreeFileItem.Click += CloseFileMenuItem_Click;
        deleteItem.Click += DeleteTreeItem_Click;
        connectionTree.ContextMenuStrip = treeMenu;
        connectionTree.AllowDrop = true;
        connectionTree.ItemDrag += ConnectionTree_ItemDrag;
        connectionTree.DragEnter += ConnectionTree_DragOver;
        connectionTree.DragOver += ConnectionTree_DragOver;
        connectionTree.DragDrop += ConnectionTree_DragDrop;
        connectionTree.MouseDown += ConnectionTree_MouseDown;
        connectionTree.NodeMouseDoubleClick += ConnectionTree_NodeMouseDoubleClick;
        connectionTree.SystemColorsChanged += ConnectionTree_SystemColorsChanged;
        connectionTree.Disposed += ConnectionTree_Disposed;
    }

    private void ConnectionTree_ItemDrag(object? sender, ItemDragEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Item is TreeNode { Tag: TreeSelection { GroupId: not null, EntryId: not null } selection } node &&
            !quickConnectEntries.ContainsKey(selection))
        {
            connectionTree.DoDragDrop(node, DragDropEffects.Move);
        }
    }

    private bool TryGetMove(DragEventArgs e, out TreeSelection source, out TreeSelection destination)
    {
        source = null!;
        destination = null!;
        if (workspace is null || (e.AllowedEffect & DragDropEffects.Move) == 0 ||
            e.Data?.GetData(typeof(TreeNode)) is not TreeNode { Tag: TreeSelection { GroupId: not null, EntryId: not null } from } node ||
            node.TreeView != connectionTree || quickConnectEntries.ContainsKey(from) ||
            connectionTree.GetNodeAt(connectionTree.PointToClient(new Point(e.X, e.Y)))?.Tag is not TreeSelection { GroupId: { } groupId, EntryId: null } to ||
            (from.FileId == to.FileId && from.GroupId == to.GroupId))
        {
            return false;
        }
        RestoredConnectionFile? file = workspace.Files.FirstOrDefault(item => item.Document.Id == to.FileId);
        if (file is null || file.Document.FindGroup(groupId).Groups.Count != 0)
        {
            return false;
        }
        source = from;
        destination = to;
        return true;
    }

    private void ConnectionTree_DragOver(object? sender, DragEventArgs e)
    {
        e.Effect = TryGetMove(e, out _, out _) ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void ConnectionTree_DragDrop(object? sender, DragEventArgs e)
    {
        if (workspace is null || !TryGetMove(e, out TreeSelection source, out TreeSelection destination))
        {
            return;
        }
        TreeSelection moved = new(destination.FileId, destination.GroupId, source.EntryId);
        if (groupReconnectEntries.Contains(source) || !sessionManager.CanMove(source, moved) || pendingPowerShellOperations.Contains(source) ||
            powerShellSessions.ContainsKey(moved) || sshChildSessions.ContainsKey(moved) ||
            (sshChildSessions.TryGetValue(source, out List<SshChildSessionState>? sshSessions) &&
                sshSessions.Any(state => state.Connecting || state.Removing || !state.Manager.CanMove(source, moved))) ||
            (powerShellSessions.TryGetValue(source, out List<PowerShellSessionState>? sessions) &&
                sessions.Any(state => state.CleanupPending || (!state.Connected && state.Error is null))))
        {
            MessageBox.Show(this, "Wait for the connection or operation to finish before moving this server.",
                "Operation in progress", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        SessionNodeSelection? selectedChild = connectionTree.SelectedNode?.Tag as SessionNodeSelection;
        if (RunFileAction(() =>
        {
            workspace.MoveEntry(source.FileId, source.GroupId!.Value, source.EntryId!.Value,
                destination.FileId, destination.GroupId!.Value);
            sessionManager.Move(source, moved);
            if (powerShellSessions.Remove(source, out List<PowerShellSessionState>? activeSessions))
            {
                foreach (PowerShellSessionState state in activeSessions)
                {
                    state.Server = moved;
                }
                powerShellSessions.Add(moved, activeSessions);
            }
            if (sshChildSessions.Remove(source, out List<SshChildSessionState>? activeSshSessions))
            {
                foreach (SshChildSessionState state in activeSshSessions)
                {
                    state.Manager.Move(source, moved);
                    state.Server = moved;
                }
                sshChildSessions.Add(moved, activeSshSessions);
            }
        }))
        {
            RefreshTree(moved);
            if (selectedChild?.Server == source && FindEntryNode(moved) is { } node)
            {
                connectionTree.SelectedNode = node.Nodes.Cast<TreeNode>().FirstOrDefault(child =>
                    child.Tag is SessionNodeSelection selection && selection.Id == selectedChild.Id) ?? node;
            }
        }
    }

    private void ConnectionTree_SystemColorsChanged(object? sender, EventArgs e)
    {
        RebuildTreeIcons(connectionTree.DeviceDpi);
    }

    private void InitializeTreeIcons()
    {
        RebuildTreeIcons(DeviceDpi);
        DpiChanged += MainForm_DpiChanged;
    }

    private void MainForm_DpiChanged(object? sender, DpiChangedEventArgs e) => RebuildTreeIcons(e.DeviceDpiNew);

    private void RebuildTreeIcons(int dpi)
    {
        TreeIcons icons = new(dpi, workspace?.ConnectedIconColorArgb, workspace?.DisconnectedIconColorArgb);
        TreeIcons? previous = treeIcons;
        treeIcons = icons;
        connectionTree.ImageList = icons.Images;
        sessionTabs.ImageList = icons.Images;
        previous?.Dispose();
    }

    private static IEnumerable<TreeNode> DescendantNodes(TreeNodeCollection nodes)
    {
        foreach (TreeNode node in nodes)
        {
            yield return node;
            foreach (TreeNode child in DescendantNodes(node.Nodes))
            {
                yield return child;
            }
        }
    }

    private TreeNode? FindEntryNode(TreeSelection selection) => DescendantNodes(connectionTree.Nodes)
        .FirstOrDefault(node => Equals(node.Tag, selection));

    private void SessionManager_ConnectionChanged(TreeSelection selection)
    {
        if (sessionManager.IsReconnecting(selection))
        {
            return;
        }

        ConnectionDocument? document = workspace?.Workspace.Files.FirstOrDefault(file => file.Id == selection.FileId);
        if (document is null || selection.GroupId is not { } groupId || selection.EntryId is null ||
            FindEntryNode(selection) is not { } node || GetConnectionEntry(selection) is not { } entry)
        {
            return;
        }

        UpdateEntryIcon(selection, entry, node);
        SyncSessionNodes(selection, node);
        if (workspace?.ServerSortOrder == ServerSortOrder.Status)
        {
            UpdateEntryPosition(selection, document.FindGroup(groupId), node);
        }
        if (!sessionManager.HasSession(selection) && !sessionManager.IsOperationInProgress(selection) && !sessionManager.HasError(selection))
        {
            TryRemoveQuickConnectEntry(selection);
        }
        ShowSelectedSession();
    }

    private void UpdateEntryIcon(TreeSelection selection, ConnectionEntry entry, TreeNode node)
    {
        bool hasError = sessionManager.HasError(selection);
        string key = TreeIcons.EntryKey(entry.ConnectionType, IsEntryActiveForTree(selection));
        node.ImageKey = node.SelectedImageKey = key;
        node.ToolTipText = quickConnectEntries.ContainsKey(selection)
            ? "Temporary Quick Connect entry. It is not saved and is removed when disconnected."
            : hasError ? "Connection error. Select this server for details." : "";
    }

    private void UpdateEntryPosition(TreeSelection selection, ConnectionGroup group, TreeNode node)
    {
        if (node.Parent is not { } parent)
        {
            return;
        }

        IEnumerable<ConnectionEntry> entries = group.Entries.Concat(workspace!.TemporaryEntries(selection.FileId, group.Id));
        int index = ServerOrdering.Order(entries, ServerSortOrder.Status,
            item => IsEntryActiveForTree(new(selection.FileId, group.Id, item.Id)))
            .Select((item, position) => (item.Id, position)).First(item => item.Id == selection.EntryId).position;
        if (node.Index == index)
        {
            return;
        }

        TreeNode? selected = connectionTree.SelectedNode;
        using IDisposable painting = connectionTree.SuspendPainting();
        reorderingTree = true;
        try
        {
            node.Remove();
            parent.Nodes.Insert(index, node);
            connectionTree.SelectedNode = selected;
        }
        finally
        {
            reorderingTree = false;
        }
    }

    private void ConnectionTree_Disposed(object? sender, EventArgs e)
    {
        treeMenu.Dispose();
        sessionTabs.ImageList = null;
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
        object? tag = connectionTree.SelectedNode?.Tag;
        SessionNodeSelection? child = tag as SessionNodeSelection;
        TreeSelection? selection = tag as TreeSelection ?? child?.Server;
        if (selection is null)
        {
            e.Cancel = true;
            return;
        }
        bool isEntry = selection.EntryId is not null;
        bool isServerNode = isEntry && child is null;
        bool isQuickConnect = quickConnectEntries.TryGetValue(selection, out QuickConnectProtocol protocol);
        bool isQuickPowerShell = isQuickConnect && protocol == QuickConnectProtocol.PowerShell;
        bool hasSession = sessionManager.HasSession(selection);
        ConnectionType? type = isEntry ? GetConnectionEntry(selection)?.ConnectionType : null;
        bool isRdp = type == ConnectionType.Rdp;
        connectItem.Visible = connectAsItem.Visible = isServerNode;
        connectItem.Text = isQuickPowerShell ? "Connect to &PowerShell" : isRdp ? "&Connect to RDP" : "&Connect";
        connectAsItem.Text = isQuickPowerShell ? "Connect to PowerShell as..." : isRdp ? "Connect to RDP as..." : "Connect to SSH as...";
        bool remotingAvailable = isServerNode && isRdp && workspace is not null && secrets is not null && !isQuickPowerShell;
        powerShellItem.Visible = powerShellAsItem.Visible = remotingAvailable;
        powerShellItem.Enabled = powerShellAsItem.Enabled = remotingAvailable;
        bool sshSessionAvailable = isServerNode && type == ConnectionType.Ssh;
        sshSessionItem.Visible = sshSessionAsItem.Visible = sshSessionAvailable;
        sshSessionItem.Enabled = sshSessionAsItem.Enabled = sshSessionAvailable && workspace is not null && secrets is not null;
        listSessionsItem.Visible = remotingAvailable;
        listSessionsItem.Enabled = remotingAvailable && !HasPendingPowerShellOperation(selection);
        logoffSessionItem.Visible = remotingAvailable;
        logoffSessionItem.Enabled = listSessionsItem.Enabled;
        disconnectItem.Visible = isEntry;
        disconnectItem.Text = isQuickPowerShell ? "Disconnect PowerShell" : isServerNode && isRdp ? "&Disconnect RDP" : "&Disconnect";
        reconnectItem.Visible = isServerNode && !isQuickConnect && sessionManager.HasRdpSession(selection);
        bool quickPowerShellActive = isQuickPowerShell && powerShellSessions.GetValueOrDefault(selection)?.Any(state =>
            !state.CleanupPending && (state.Connected || state.Error is null)) == true;
        connectItem.Enabled = connectAsItem.Enabled = isServerNode && workspace is not null && secrets is not null &&
            !sessionManager.IsOperationInProgress(selection) && !hasSession && !quickPowerShellActive;
        reconnectItem.Enabled = workspace is not null && secrets is not null && sessionManager.CanReconnect(selection);
        PowerShellSessionState? selectedPowerShell = child is null ? null : FindPowerShellState(child);
        SshChildSessionState? selectedSsh = child is null ? null : FindSshChild(child);
        bool canDisconnectPowerShell = selectedPowerShell is { CleanupPending: false } &&
            (selectedPowerShell.Connected || selectedPowerShell.Error is not null);
        bool canDisconnectSsh = selectedSsh is { Connecting: false, Removing: false } && !selectedSsh.Manager.HasPendingCleanup;
        bool canDisconnectQuickPowerShell = child is null && isQuickPowerShell && powerShellSessions.GetValueOrDefault(selection)?.Any(state =>
            !state.CleanupPending && (state.Connected || state.Error is not null)) == true;
        disconnectItem.Enabled = child is null
            ? canDisconnectQuickPowerShell || sessionManager.CanDisconnect(selection)
            : canDisconnectPowerShell || canDisconnectSsh;
        bool isGroup = selection.GroupId is not null && !isEntry;
        ConnectionGroup? group = isGroup ? SelectedFile()?.Document.FindGroup(selection.GroupId!.Value) : null;
        TreeSelection[] groupEntries = group is null ? [] : GetGroupEntries(selection.FileId, group);
        connectGroupItem.Visible = reconnectGroupItem.Visible = disconnectGroupItem.Visible = logoffGroupItem.Visible = isGroup;
        connectGroupItem.Enabled = !groupOperationInProgress && workspace is not null && secrets is not null && groupEntries.Any(CanConnectGroupEntry);
        reconnectGroupItem.Enabled = !groupOperationInProgress && workspace is not null && secrets is not null && groupEntries.Any(HasConnectedRdpSession);
        disconnectGroupItem.Enabled = !groupOperationInProgress && groupEntries.Any(HasConnectedGroupSession);
        logoffGroupItem.Enabled = !groupOperationInProgress && groupEntries.Any(HasConnectedRdpSession);
        addGroupItem.Visible = child is null && (selection.GroupId is null || isGroup);
        addGroupItem.Enabled = group is null || (group.Entries.Count == 0 && workspace!.TemporaryEntries(selection.FileId, group.Id).Count == 0);
        addServerItem.Visible = child is null && isGroup;
        addServerItem.Enabled = group is not null && group.Groups.Count == 0;
        quickConnectItem.Visible = child is null && isGroup;
        quickConnectItem.Enabled = group is not null && group.Groups.Count == 0 && workspace is not null && secrets is not null;
        removeQuickConnectItem.Visible = child is null && isQuickConnect;
        removeQuickConnectItem.Enabled = child is null && isQuickConnect && CanRemoveQuickConnect(selection);
        editItem.Visible = child is null && !isQuickConnect;
        editItem.Text = "&Edit...";
        profilesItem.Visible = child is null && selection.GroupId is null;
        closeTreeFileItem.Visible = child is null && selection.GroupId is null;
        deleteItem.Visible = child is null && selection.GroupId is not null && !isQuickConnect;
    }

    private async void ConnectItem_Click(object? sender, EventArgs e) => await ConnectSelectedAsync();

    private TreeSelection[] GetGroupEntries(Guid fileId, ConnectionGroup group) =>
        [.. DescendantGroups(group).SelectMany(item => item.Entries.Concat(workspace!.TemporaryEntries(fileId, item.Id))
            .Select(entry => new TreeSelection(fileId, item.Id, entry.Id)))];

    private bool CanConnectGroupEntry(TreeSelection selection) =>
        !sessionManager.HasSession(selection) && !sessionManager.IsOperationInProgress(selection) &&
        !(quickConnectEntries.GetValueOrDefault(selection) == QuickConnectProtocol.PowerShell &&
            powerShellSessions.GetValueOrDefault(selection)?.Any(state =>
                !state.CleanupPending && (state.Connected || state.Error is null)) == true);

    private bool HasConnectedGroupSession(TreeSelection selection) => sessionManager.IsConnected(selection) ||
        powerShellSessions.GetValueOrDefault(selection)?.Any(state => state.Connected && !state.CleanupPending) == true ||
        sshChildSessions.GetValueOrDefault(selection)?.Any(state => state.Manager.IsConnected(selection) && !state.Removing) == true;

    private bool HasConnectedRdpSession(TreeSelection selection) =>
        sessionManager.HasRdpSession(selection) && sessionManager.IsConnected(selection);

    private async void ConnectGroupItem_Click(object? sender, EventArgs e)
    {
        if (groupOperationInProgress || workspace is null || secrets is null ||
            connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId, EntryId: null } selection ||
            SelectedFile() is not { } file)
        {
            return;
        }
        ConnectionGroup group = file.Document.FindGroup(groupId);
        TreeSelection[] entries = GetGroupEntries(selection.FileId, group);
        if (entries.Length > 8 && MessageBox.Show(this,
            $"The group '{group.Name}' contains {entries.Length} servers. Connect to all of them?",
            "Connect group", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }
        groupOperationInProgress = true;
        try
        {
            foreach (TreeSelection entry in entries)
            {
                if (FindEntryNode(entry) is not null && CanConnectGroupEntry(entry))
                {
                    await ConnectSelectedAsync(selectedServer: entry);
                }
            }
        }
        finally
        {
            groupOperationInProgress = false;
        }
    }

    private async void ReconnectGroupItem_Click(object? sender, EventArgs e)
    {
        await ReconnectGroupAsync();
    }

    private async Task ReconnectGroupAsync()
    {
        if (groupOperationInProgress || workspace is null || secrets is null ||
            connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId, EntryId: null } selection ||
            SelectedFile() is not { } file)
        {
            return;
        }
        var entries = GetGroupEntries(selection.FileId, file.Document.FindGroup(groupId))
            .Select(entry => (Entry: entry, View: sessionManager.ConnectedRdpView(entry)))
            .Where(item => item.View is not null).ToArray();
        groupOperationInProgress = true;
        groupReconnectEntries.UnionWith(entries.Select(item => item.Entry));
        try
        {
            foreach (var item in entries)
            {
                TreeSelection entry = item.Entry;
                if (!ReferenceEquals(item.View, sessionManager.ConnectedRdpView(entry)))
                {
                    continue;
                }
                if (!sessionManager.CanReconnect(entry))
                {
                    MessageBox.Show(this, $"{GetServerName(entry)}: wait for the current session operation to finish before reconnecting.",
                        "Group reconnect", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else if (!OfferRepairForMissingCredentials(entry, includeGateway: true) &&
                    ReferenceEquals(item.View, sessionManager.ConnectedRdpView(entry)))
                {
                    await sessionManager.ReconnectAsync(entry, workspace, secrets, PromptForSecretAsync);
                }
            }
        }
        finally
        {
            groupReconnectEntries.Clear();
            groupOperationInProgress = false;
            foreach (var item in entries)
            {
                TryRemoveQuickConnectEntry(item.Entry);
            }
        }
    }

    private async void DisconnectGroupItem_Click(object? sender, EventArgs e)
    {
        if (groupOperationInProgress || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId, EntryId: null } selection ||
            SelectedFile() is not { } file)
        {
            return;
        }
        TreeSelection[] entries = GetGroupEntries(selection.FileId, file.Document.FindGroup(groupId));
        groupOperationInProgress = true;
        try
        {
            foreach (TreeSelection entry in entries)
            {
                if (sessionManager.IsConnected(entry))
                {
                    if (sessionManager.CanDisconnect(entry))
                    {
                        sessionManager.Disconnect(entry);
                    }
                    else
                    {
                        MessageBox.Show(this, $"{GetServerName(entry)}: wait for the current session operation to finish before disconnecting.",
                            "Group disconnect", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                foreach (PowerShellSessionState state in (powerShellSessions.GetValueOrDefault(entry) ?? []).Where(item => item.Connected && !item.CleanupPending).ToArray())
                {
                    try
                    {
                        await DisconnectPowerShellAsync(state);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, ex.Message, "PowerShell cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
                foreach (SshChildSessionState state in (sshChildSessions.GetValueOrDefault(entry) ?? []).Where(item => item.Manager.IsConnected(entry) && !item.Removing).ToArray())
                {
                    if (!await DisconnectSshChildAsync(state))
                    {
                        MessageBox.Show(this, "The SSH session could not be cleaned up. Select it for details.",
                            "SSH cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }
        finally
        {
            groupOperationInProgress = false;
        }
    }

    private async void LogoffGroupItem_Click(object? sender, EventArgs e)
    {
        if (groupOperationInProgress || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId, EntryId: null } selection ||
            SelectedFile() is not { } file)
        {
            return;
        }
        ConnectionGroup group = file.Document.FindGroup(groupId);
        TreeSelection[] entries = GetGroupEntries(selection.FileId, group).Where(HasConnectedRdpSession).ToArray();
        if (entries.Length == 0 || MessageBox.Show(this,
            $"Log off the active RDP sessions for the configured users on {entries.Length} connected server(s) in '{group.Name}'? Unsaved work may be lost.",
            "Confirm group logoff", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }
        groupOperationInProgress = true;
        try
        {
            List<string> errors = [];
            await GroupOperationRunner.RunAsync(entries, 10, async entry =>
            {
                if (FindEntryNode(entry) is not null && HasConnectedRdpSession(entry))
                {
                    if (HasPendingPowerShellOperation(entry))
                    {
                        errors.Add($"{GetServerName(entry)}: wait for the pending PowerShell operation before logging off.");
                    }
                    else
                    {
                        await LogOffPowerShellSessionAsync(entry, confirm: false, requireConnected: true, reportError: errors.Add);
                    }
                }
            });
            if (errors.Count > 0)
            {
                MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, errors),
                    "Group logoff", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Group logoff failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            groupOperationInProgress = false;
        }
    }

    private enum AlternateConnection { Main, PowerShell, Ssh }

    private async Task ConnectAsAsync(AlternateConnection target)
    {
        if (workspace is null || secrets is null ||
            connectionTree.SelectedNode?.Tag is not TreeSelection { EntryId: { } entryId } selection)
        {
            return;
        }
        bool isSsh = target == AlternateConnection.Ssh ||
            (target == AlternateConnection.Main && GetConnectionEntry(selection)?.ConnectionType == ConnectionType.Ssh);
        using ConnectAsDialog dialog = new(workspace.Workspace, selection.FileId, secrets, isSsh);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        try
        {
            ConnectionCredentialsResolver resolver = new(secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials? credentials = dialog.SelectedProfile is { } profile
                ? await resolver.ResolveAsync(workspace.Workspace, selection.FileId, entryId, PromptForSecretAsync,
                    allowSshPrivateKey: isSsh, profileOverride: profile)
                : dialog.TakeCredentials();
            if (credentials is null)
            {
                return;
            }
            if (FindEntryNode(selection) is null)
            {
                MessageBox.Show(this, "The server is no longer available.", "Connect as", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            switch (target)
            {
                case AlternateConnection.Main:
                    await ConnectSelectedAsync(credentials, selection);
                    break;
                case AlternateConnection.PowerShell:
                    await StartPowerShellAsync(selection, credentials);
                    break;
                case AlternateConnection.Ssh:
                    await StartSshChildAsync(selection, credentials);
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or
            KeyNotFoundException or IOException or UnauthorizedAccessException or System.Security.SecurityException or
            System.Security.Cryptography.CryptographicException or YACMan.Abstractions.Credentials.ExternalCredentialException)
        {
            MessageBox.Show(this, $"Could not connect with the selected credentials.\n\n{ex.Message}",
                "Connect as", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void QuickConnectItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null || SelectedFile() is not { } file ||
            connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId, EntryId: null })
        {
            return;
        }

        using QuickConnectDialog dialog = new();
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        ConnectionType type = dialog.Protocol == QuickConnectProtocol.Ssh ? ConnectionType.Ssh : ConnectionType.Rdp;
        ConnectionEntry entry = new(Guid.NewGuid(), dialog.Host, type, dialog.Host);
        TreeSelection selection = new(file.Document.Id, groupId, entry.Id);
        workspace.AddTemporaryEntry(file.Document.Id, groupId, entry);
        quickConnectEntries.Add(selection, dialog.Protocol);
        RefreshTree(selection);
        await ConnectSelectedAsync();
    }

    private void RemoveQuickConnectItem_Click(object? sender, EventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is TreeSelection selection && CanRemoveQuickConnect(selection))
        {
            RemoveQuickConnectEntry(selection);
        }
    }

    private async void PowerShellItem_Click(object? sender, EventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is TreeSelection { EntryId: not null } selection)
        {
            await StartPowerShellAsync(selection);
        }
    }

    private async void SshSessionItem_Click(object? sender, EventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is TreeSelection { EntryId: not null } selection)
        {
            await StartSshChildAsync(selection);
        }
    }

    private async void ListSessionsItem_Click(object? sender, EventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is TreeSelection { EntryId: not null } selection)
        {
            await ListPowerShellSessionsAsync(selection);
        }
    }

    private async void LogoffSessionItem_Click(object? sender, EventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is TreeSelection { EntryId: not null } selection)
        {
            await LogOffPowerShellSessionAsync(selection);
        }
    }

    private async void ReconnectItem_Click(object? sender, EventArgs e)
    {
        TreeSelection? selection = connectionTree.SelectedNode?.Tag as TreeSelection ?? (connectionTree.SelectedNode?.Tag as SessionNodeSelection)?.Server;
        if (selection is not null)
        {
            await ReconnectSelectedAsync(selection);
        }
    }

    private async Task ReconnectSelectedAsync(TreeSelection selection)
    {
        if (workspace is not null && secrets is not null && sessionManager.CanReconnect(selection) &&
            !OfferRepairForMissingCredentials(selection, includeGateway: true))
        {
            await sessionManager.ReconnectAsync(selection, workspace, secrets, PromptForSecretAsync);
        }
    }

    private async void DisconnectItem_Click(object? sender, EventArgs e)
    {
        if (connectionTree.SelectedNode?.Tag is SessionNodeSelection child && FindPowerShellState(child) is { } state)
        {
            try
            {
                await DisconnectPowerShellAsync(state);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "PowerShell cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        else if (connectionTree.SelectedNode?.Tag is SessionNodeSelection sshChild && FindSshChild(sshChild) is { } ssh)
        {
            if (!await DisconnectSshChildAsync(ssh))
            {
                MessageBox.Show(this, "The SSH session could not be cleaned up. Select it for details.",
                    "SSH cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        else if (connectionTree.SelectedNode?.Tag is TreeSelection selection &&
            quickConnectEntries.GetValueOrDefault(selection) == QuickConnectProtocol.PowerShell &&
            powerShellSessions.GetValueOrDefault(selection)?.FirstOrDefault(state => !state.CleanupPending &&
                (state.Connected || state.Error is not null)) is { } powerShell)
        {
            try
            {
                await DisconnectPowerShellAsync(powerShell);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "PowerShell cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        else if (connectionTree.SelectedNode?.Tag is TreeSelection rootSelection)
        {
            sessionManager.Disconnect(rootSelection);
        }
    }

    private async void ConnectionTree_NodeMouseDoubleClick(object? sender, TreeNodeMouseClickEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Node is not { Tag: TreeSelection { EntryId: not null } selection } node)
        {
            return;
        }

        connectionTree.SelectedNode = node;
        if (sessionManager.CanReconnect(selection))
        {
            await ReconnectSelectedAsync(selection);
        }
        else
        {
            await ConnectSelectedAsync();
        }
    }

    private ConnectionEntry? GetConnectionEntry(TreeSelection selection)
    {
        if (workspace is null || selection.EntryId is not { } entryId)
        {
            return null;
        }
        ConnectionDocument? document = workspace.Workspace.Files.FirstOrDefault(file => file.Id == selection.FileId);
        return document?.FindEntry(entryId);
    }

    private bool IsEntryActiveForTree(TreeSelection selection) => sessionManager.IsActiveForTree(selection) ||
        (quickConnectEntries.GetValueOrDefault(selection) == QuickConnectProtocol.PowerShell &&
            powerShellSessions.GetValueOrDefault(selection)?.Any(state => state.Connected || (!state.CleanupPending && state.Error is null)) == true);

    private bool CanRemoveQuickConnect(TreeSelection selection) => quickConnectEntries.ContainsKey(selection) &&
        !groupReconnectEntries.Contains(selection) && !sessionManager.HasSession(selection) && !sessionManager.IsOperationInProgress(selection) &&
        !powerShellSessions.ContainsKey(selection) && !sshChildSessions.ContainsKey(selection);

    private void TryRemoveQuickConnectEntry(TreeSelection selection)
    {
        if (quickConnectEntries.ContainsKey(selection) && CanRemoveQuickConnect(selection) && !sessionManager.HasError(selection))
        {
            RemoveQuickConnectEntry(selection);
        }
    }

    private void RemoveQuickConnectEntry(TreeSelection selection, bool refresh = true)
    {
        if (!quickConnectEntries.ContainsKey(selection) || workspace is null || selection.EntryId is not { } entryId)
        {
            return;
        }
        if (!workspace.RemoveTemporaryEntry(selection.FileId, entryId))
        {
            throw new InvalidOperationException("The temporary connection is no longer available in the workspace.");
        }
        quickConnectEntries.Remove(selection);
        if (refresh)
        {
            RefreshTree(new(selection.FileId, selection.GroupId, null));
        }
    }

    private void RemoveQuickConnectEntries(Guid fileId)
    {
        foreach (TreeSelection selection in quickConnectEntries.Keys.Where(item => item.FileId == fileId).ToArray())
        {
            RemoveQuickConnectEntry(selection, refresh: false);
        }
    }

    private void FileProfiles_Click(object? sender, EventArgs e)
    {
        if (workspace is null || profileEditing is null || SelectedFile() is not { } file)
        {
            return;
        }

        using CredentialProfilesDialog dialog = new(workspace, profileEditing, file.Document.Id);
        dialog.ShowDialog(this);
        RefreshTree(new(file.Document.Id, null, null));
    }

    private void AddGroup_Click(object? sender, EventArgs e)
    {
        if (workspace is null || profileEditing is null || SelectedFile() is not { } file ||
            connectionTree.SelectedNode?.Tag is not TreeSelection { EntryId: null } selection)
        {
            return;
        }

        using GroupEditDialog dialog = new(profileEditing, file.Document.Id, parentGroupId: selection.GroupId);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        ConnectionGroup group = new(Guid.NewGuid(), dialog.ItemName, [], dialog.ResultOverrides, dialog.Color);
        if (RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.AddGroup(profileEditing.CurrentDocument(file.Document.Id), group, selection.GroupId), dialog.NewSecrets)))
        {
            RefreshTree(new(file.Document.Id, group.Id, null));
        }
    }

    private void AddServer_Click(object? sender, EventArgs e)
    {
        if (workspace is null || profileEditing is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId })
        {
            return;
        }

        using ConnectionEditDialog dialog = new(profileEditing, file.Document.Id, groupId);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        ConnectionEntry entry = new(Guid.NewGuid(), dialog.ItemName, dialog.ConnectionType, dialog.Host, dialog.ResultOverrides);
        if (RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.AddEntry(profileEditing.CurrentDocument(file.Document.Id), groupId, entry), dialog.NewSecrets)))
        {
            RefreshTree(new(file.Document.Id, groupId, entry.Id));
        }
    }

    private void EditTreeItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || profileEditing is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection selection)
        {
            return;
        }

        if (selection.GroupId is not { } groupId)
        {
            using FileEditDialog dialog = new(profileEditing, file.Document);
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditFile(profileEditing.CurrentDocument(file.Document.Id), dialog.ItemName, dialog.ResultOverrides), dialog.NewSecrets));
            return;
        }
        ConnectionGroup group = file.Document.FindGroup(groupId);
        if (selection.EntryId is not { } entryId)
        {
            using GroupEditDialog dialog = new(profileEditing, file.Document.Id, group, file.Document.GetParentGroupId(groupId));
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }

            RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditGroup(profileEditing.CurrentDocument(file.Document.Id), groupId, dialog.ItemName, dialog.ResultOverrides, dialog.Color), dialog.NewSecrets));
            return;
        }
        ConnectionEntry entry = group.Entries.First(item => item.Id == entryId);
        using ConnectionEditDialog editor = new(profileEditing, file.Document.Id, groupId, entry);
        if (editor.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditEntry(profileEditing.CurrentDocument(file.Document.Id), groupId, entryId,
            editor.ItemName, editor.Host, editor.ResultOverrides), editor.NewSecrets));
    }

    private void DeleteTreeItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || SelectedFile() is not { } file || connectionTree.SelectedNode?.Tag is not TreeSelection { GroupId: { } groupId } selection)
        {
            return;
        }

        ConnectionGroup group = file.Document.FindGroup(groupId);
        if (HasActiveSessionOrOperationInSelection(selection, group))
        {
            MessageBox.Show(this, "Disconnect active servers and wait for pending connections before deleting them or their group.", "Active connections", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string name = selection.EntryId is { } entryId ? group.Entries.First(item => item.Id == entryId).Name : group.Name;
        int serverCount = DescendantGroups(group).Sum(item => item.Entries.Count);
        string message = selection.EntryId is null
            ? $"Delete group '{name}' and all its subgroups and {serverCount} server(s)?"
            : $"Delete server '{name}'?";
        if (MessageBox.Show(this, message, "Confirm deletion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        Guid? parentId = file.Document.GetParentGroupId(groupId);
        if (RunFileAction(() => workspace.UpdateDocument(selection.EntryId is { } id
            ? ConnectionDocumentEditor.DeleteEntry(file.Document, groupId, id)
            : ConnectionDocumentEditor.DeleteGroup(file.Document, groupId))))
        {
            RefreshTree(selection.EntryId is null ? new(file.Document.Id, parentId, null) : new(file.Document.Id, groupId, null));
        }
    }

    private bool HasActiveSessionOrOperationInSelection(TreeSelection selection, ConnectionGroup group)
    {
        HashSet<Guid> groupIds = [.. DescendantGroups(group).Select(item => item.Id)];
        return sessionManager.Selections.Concat(sessionManager.PendingOperations).Concat(powerShellSessions.Keys)
            .Concat(sshChildSessions.Keys).Concat(pendingPowerShellOperations).Concat(quickConnectEntries.Keys).Concat(groupReconnectEntries)
            .Any(active => active.FileId == selection.FileId && active.GroupId is { } activeGroup &&
                (selection.EntryId is null ? groupIds.Contains(activeGroup) : active.EntryId == selection.EntryId));
    }

    private static IEnumerable<ConnectionGroup> DescendantGroups(ConnectionGroup group)
    {
        yield return group;
        foreach (ConnectionGroup child in group.Groups)
        {
            foreach (ConnectionGroup descendant in DescendantGroups(child))
            {
                yield return descendant;
            }
        }
    }
}
