using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Xml;
using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Import;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.Rdp;
using YACMan.Secrets.Dpapi;

namespace YACMan.App;

public partial class MainForm : Form
{
    private const string ConnectionFileFilter = "YACMan connection files (*.json)|*.json|All files (*.*)|*.*";
    private readonly JsonFileStorage storage = new();
    private SecretStore? secrets;
    private WorkspaceSession? workspace;
    private readonly Dictionary<TreeSelection, SessionState> sessions = [];
    private readonly List<RememberedConnection> unavailableConnections = [];
    private string? sessionStatePath;
    private bool connectionBusy;
    private TreeIcons? treeIcons;

    public MainForm()
    {
        InitializeComponent();
        InitializeTreeIcons();
        InitializeTreeCommands();
        ToolStripMenuItem importItem = new("&Import RDCMan file...");
        importItem.Click += ImportRdg_Click;
        fileMenu.DropDownItems.Insert(fileMenu.DropDownItems.IndexOf(openFileMenuItem) + 1, importItem);
        ToolStripMenuItem settingsMenu = new("&Settings");
        ToolStripMenuItem defaultsItem = new("&Default connection settings...");
        defaultsItem.Click += DefaultConnectionSettings_Click;
        ToolStripMenuItem profilesItem = new("Global credential &profiles...");
        profilesItem.Click += GlobalProfiles_Click;
        settingsMenu.DropDownItems.AddRange([defaultsItem, profilesItem]);
        menuStrip.Items.Add(settingsMenu);
        Shown += MainForm_Shown;
    }

    private void GlobalProfiles_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null)
        {
            return;
        }

        using CredentialProfilesDialog dialog = new(workspace, secrets, null);
        dialog.ShowDialog(this);
    }

    private void DefaultConnectionSettings_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null)
        {
            return;
        }

        using DefaultConnectionSettingsDialog dialog = new(workspace.Workspace, secrets);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            RunFileAction(() => workspace.UpdateGlobalSettings(dialog.ResultOverrides, dialog.NewSecret));
        }
    }

    private async void MainForm_Shown(object? sender, EventArgs e)
    {
        try
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(roaming))
            {
                throw new InvalidOperationException("The roaming application data folder is unavailable.");
            }

            string globalPath = Path.Combine(roaming, "YACMan", "global.json");
            DpapiSecretProtector protector = new();
            secrets = new SecretStore([protector], protector);
            workspace = WorkspaceSession.Load(globalPath, storage, secrets);
            RefreshTree();
            ReportWorkspaceIssues();
        }
        catch (Exception ex) when (IsFileOperationError(ex))
        {
            MessageBox.Show(this, $"Global settings could not be loaded. No settings were overwritten.\n\n{ex.Message}",
                "YACMan startup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        await OfferReconnectAsync();
    }

    private async Task OfferReconnectAsync()
    {
        IReadOnlyList<RememberedConnection> remembered;
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
            {
                throw new InvalidOperationException("The local application data folder is unavailable.");
            }
            string path = Path.Combine(local, "YACMan", "session.json");
            try
            {
                remembered = storage.LoadSession(path);
            }
            catch (FileNotFoundException)
            {
                remembered = [];
            }
            catch (DirectoryNotFoundException)
            {
                remembered = [];
            }
            sessionStatePath = path;
        }
        catch (Exception ex) when (IsFileOperationError(ex))
        {
            MessageBox.Show(this, $"Previously connected servers could not be loaded. The session file will not be overwritten.\n\n{ex.Message}",
                "Session restore failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        List<TreeNode> available = [];
        foreach (RememberedConnection item in remembered)
        {
            TreeNode? node = DescendantNodes(connectionTree.Nodes).FirstOrDefault(candidate =>
                candidate.Tag is TreeSelection selection && selection.FileId == item.FileId && selection.EntryId == item.EntryId);
            if (node is null)
            {
                unavailableConnections.Add(item);
            }
            else
            {
                available.Add(node);
            }
        }
        if (unavailableConnections.Count > 0)
        {
            string details = string.Join(Environment.NewLine, unavailableConnections.Select(item => $"File {item.FileId}, server {item.EntryId}"));
            MessageBox.Show(this, $"Some previously connected servers are unavailable. Their references will be retained.\n\n{details}",
                "Previously connected servers unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (available.Count == 0)
        {
            return;
        }

        using ReconnectServersDialog dialog = new(available);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        foreach (TreeNode node in dialog.SelectedServers)
        {
            if (IsDisposed || Disposing)
            {
                return;
            }
            connectionTree.SelectedNode = node;
            node.EnsureVisible();
            await ConnectSelectedAsync();
        }
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (connectionBusy || sessions.Values.Any(item => item.CleanupPending))
        {
            e.Cancel = true;
            MessageBox.Show(this, "A connection or disconnection is in progress. Please wait before closing YACMan.",
                "Connection in progress", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (sessions.Count > 0 && MessageBox.Show(this, "Close YACMan and disconnect all active sessions?",
            "Active connections", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        if (workspace is null)
        {
            return;
        }

        foreach (RestoredConnectionFile file in workspace.Files)
        {
            if (!ConfirmSaveChanges(file))
            {
                e.Cancel = true;
                return;
            }
        }
        try
        {
            workspace.SaveGlobal();
        }
        catch (Exception ex) when (IsFileOperationError(ex))
        {
            DialogResult result = MessageBox.Show(this,
                $"Global settings could not be saved: {ex.Message}\n\nExit without saving the open-file list?",
                "YACMan shutdown failed", MessageBoxButtons.YesNo, MessageBoxIcon.Error);
            if (result != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        if (sessionStatePath is not null)
        {
            try
            {
                SaveSessionState(sessionStatePath);
            }
            catch (Exception ex) when (IsFileOperationError(ex))
            {
                if (MessageBox.Show(this, $"Connected servers could not be remembered: {ex.Message}\n\nExit anyway?",
                    "YACMan shutdown failed", MessageBoxButtons.YesNo, MessageBoxIcon.Error) != DialogResult.Yes)
                {
                    e.Cancel = true;
                }
            }
        }
    }

    private void SaveSessionState(string path)
    {
        RememberedConnection[] connected = sessions.Values.Where(state => state.Connected && state.Selection.EntryId is not null)
            .Select(state => new RememberedConnection(state.Selection.FileId, state.Selection.EntryId!.Value))
            .Concat(unavailableConnections).Distinct().ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        storage.SaveSession(path, connected);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        secrets?.Dispose();
        base.OnFormClosed(e);
    }

    private void NewFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null)
        {
            return;
        }

        using SaveFileDialog dialog = NewSaveDialog();
        dialog.OverwritePrompt = false;
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        RunFileAction(() => workspace.Create(dialog.FileName), dialog.FileName);
    }

    private void OpenFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null)
        {
            return;
        }

        using OpenFileDialog dialog = new() { Filter = ConnectionFileFilter, DefaultExt = "json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (RunFileAction(() => workspace.Open(dialog.FileName), dialog.FileName))
        {
            ReportMissingProfiles();
        }
    }

    private void ImportRdg_Click(object? sender, EventArgs e)
    {
        if (workspace is null)
        {
            return;
        }

        using OpenFileDialog source = new() { Filter = "RDCMan files (*.rdg)|*.rdg|All files (*.*)|*.*", CheckFileExists = true };
        if (source.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        RdgImportResult result;
        try
        {
            result = RdgImporter.Read(source.FileName);
        }
        catch (Exception ex) when (IsFileOperationError(ex) || ex is XmlException or InvalidDataException or FormatException)
        {
            MessageBox.Show(this, ex.Message, "Import failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        using RdgImportPreviewDialog preview = new(result);
        if (preview.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        using SaveFileDialog destination = NewSaveDialog();
        destination.OverwritePrompt = false;
        destination.FileName = Path.GetFileNameWithoutExtension(source.FileName) + ".json";
        if (destination.ShowDialog(this) == DialogResult.OK)
        {
            RunFileAction(() => workspace.ImportNew(destination.FileName, result.Data), destination.FileName);
        }
    }

    private void SaveFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is not null && SelectedFile() is { } file)
        {
            RunFileAction(() => workspace.Save(file.Document.Id));
        }
    }

    private void SaveAsMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || SelectedFile() is not { } file)
        {
            return;
        }

        using SaveFileDialog dialog = NewSaveDialog();
        dialog.FileName = file.Path;
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        RunFileAction(() => workspace.SaveAs(file.Document.Id, dialog.FileName));
    }

    private void CloseFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null)
        {
            return;
        }

        if (SelectedFile() is { } file)
        {
            if (sessions.Keys.Any(item => item.FileId == file.Document.Id))
            {
                MessageBox.Show(this, "Disconnect all active servers in this file before closing it.", "Active connections", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (ConfirmSaveChanges(file))
            {
                RunFileAction(() => workspace.Close(file.Document.Id, discardChanges: true));
            }
        }
        else if (connectionTree.SelectedNode?.Tag is FileRestoreFailure failure &&
            MessageBox.Show(this, $"Remove this unavailable file from the remembered list?\n\n{failure.Path}",
                "Forget unavailable file", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            RunFileAction(() => workspace.ForgetUnavailable(failure.Path));
        }
    }

    private void ExitMenuItem_Click(object? sender, EventArgs e) => Close();

    private void ConnectionTree_AfterSelect(object? sender, TreeViewEventArgs e)
    {
        bool hasFile = SelectedFile() is not null;
        saveFileMenuItem.Enabled = hasFile;
        saveAsMenuItem.Enabled = hasFile;
        closeFileMenuItem.Enabled = hasFile || e.Node?.Tag is FileRestoreFailure;
        ShowSelectedSession();
    }

    private RestoredConnectionFile? SelectedFile() => connectionTree.SelectedNode?.Tag is TreeSelection selected
        ? workspace?.Files.FirstOrDefault(file => file.Document.Id == selected.FileId) : null;

    private bool ConfirmSaveChanges(RestoredConnectionFile file)
    {
        if (workspace is null || !workspace.IsDirty(file.Document.Id))
        {
            return true;
        }

        DialogResult answer = MessageBox.Show(this, $"Save changes to '{file.Document.Name}'?\n\n{file.Path}",
            "Unsaved changes", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (answer == DialogResult.Cancel)
        {
            return false;
        }

        if (answer == DialogResult.No)
        {
            return true;
        }

        return RunFileAction(() => workspace.Save(file.Document.Id));
    }

    private static SaveFileDialog NewSaveDialog() => new()
    {
        Filter = ConnectionFileFilter,
        DefaultExt = "json",
        AddExtension = true
    };

    private bool RunFileAction(Action action, string? selectPath = null)
    {
        try
        {
            TreeSelection? selected = connectionTree.SelectedNode?.Tag as TreeSelection;
            action();
            RefreshTree(selected, selectPath);
            return true;
        }
        catch (Exception ex) when (IsFileOperationError(ex))
        {
            MessageBox.Show(this, ex.Message, "File operation failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void RefreshTree(TreeSelection? selected = null, string? selectPath = null)
    {
        if (workspace is null)
        {
            return;
        }

        HashSet<TreeSelection> expanded = DescendantNodes(connectionTree.Nodes)
            .Where(node => node.IsExpanded && node.Tag is TreeSelection)
            .Select(node => (TreeSelection)node.Tag!).ToHashSet();
        connectionTree.BeginUpdate();
        try
        {
            connectionTree.Nodes.Clear();
            foreach (RestoredConnectionFile file in workspace.Files)
            {
                Guid fileId = file.Document.Id;
                TreeSelection fileSelection = new(fileId, null, null);
                TreeNode root = new(file.Document.Name + (workspace.IsDirty(fileId) ? " *" : "")) { Tag = fileSelection, ToolTipText = file.Path, ImageKey = "file", SelectedImageKey = "file" };
                foreach (ConnectionGroup group in file.Document.Groups)
                {
                    root.Nodes.Add(CreateGroupNode(file, group, file.Document.Name));
                }
                connectionTree.Nodes.Add(root);
                root.Expand();
                foreach (TreeNode node in DescendantNodes(root.Nodes))
                {
                    if (node.Tag is TreeSelection item && expanded.Contains(item))
                    {
                        node.Expand();
                    }
                }
                if (selectPath is not null
                    ? string.Equals(file.Path, Path.GetFullPath(selectPath), StringComparison.OrdinalIgnoreCase)
                    : selected == fileSelection)
                {
                    connectionTree.SelectedNode = root;
                }
                else if (selectPath is null && selected?.FileId == fileId && FindEntryNode(selected) is { } selectedNode)
                {
                    connectionTree.SelectedNode = selectedNode;
                    selectedNode.EnsureVisible();
                }
            }
            foreach (FileRestoreFailure failure in workspace.Failures)
            {
                connectionTree.Nodes.Add(new TreeNode($"Unavailable: {failure.Path}") { Tag = failure, ToolTipText = failure.Error.Message, ImageKey = "unavailable", SelectedImageKey = "unavailable" });
            }
            bool hasFile = SelectedFile() is not null;
            saveFileMenuItem.Enabled = hasFile;
            saveAsMenuItem.Enabled = hasFile;
            closeFileMenuItem.Enabled = hasFile;
            ShowSelectedSession();
        }
        finally
        {
            connectionTree.EndUpdate();
        }
    }

    private TreeNode CreateGroupNode(RestoredConnectionFile file, ConnectionGroup group, string parentPath)
    {
        Guid fileId = file.Document.Id;
        string groupPath = $"{parentPath} / {group.Name}";
        TreeSelection groupSelection = new(fileId, group.Id, null);
        string groupIcon = TreeIcons.GroupKey(group.Color);
        TreeNode node = new(group.Name) { Tag = groupSelection, ImageKey = groupIcon, SelectedImageKey = groupIcon };
        foreach (ConnectionGroup child in group.Groups)
        {
            node.Nodes.Add(CreateGroupNode(file, child, groupPath));
        }
        foreach (ConnectionEntry entry in group.Entries)
        {
            TreeSelection entrySelection = new(fileId, group.Id, entry.Id);
            bool connected = sessions.TryGetValue(entrySelection, out SessionState? state) && state.Connected;
            if (state is not null)
            {
                state.DisplayName = $"{entry.Name} ({groupPath})";
            }
            string entryIcon = TreeIcons.EntryKey(entry.ConnectionType, connected);
            node.Nodes.Add(new TreeNode(entry.Name) { Tag = entrySelection, ImageKey = entryIcon, SelectedImageKey = entryIcon });
        }
        return node;
    }

    private void ReportWorkspaceIssues()
    {
        if (workspace is null)
        {
            return;
        }

        if (workspace.Failures.Count > 0)
        {
            string details = string.Join(Environment.NewLine + Environment.NewLine,
                workspace.Failures.Select(failure => $"{failure.Path}\n{failure.Error.Message}"));
            MessageBox.Show(this, $"Some connection files could not be opened. Their paths have been retained.\n\n{details}",
                "Connection files unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        ReportMissingProfiles();
    }

    private void ReportMissingProfiles()
    {
        if (workspace is null)
        {
            return;
        }

        IReadOnlyList<ProfileReferenceIssue> issues = workspace.Workspace.FindMissingProfiles();
        if (issues.Count == 0)
        {
            return;
        }

        string details = string.Join(Environment.NewLine, issues.Select(issue =>
            $"Profile {issue.Reference.ProfileId} (file: {issue.Source.FileId?.ToString() ?? "global"}, item: {issue.Source.NodeId?.ToString() ?? "defaults"})"));
        MessageBox.Show(this, $"Some credential profiles are missing or unavailable. Their references were retained.\n\n{details}",
            "Missing credential profiles", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private static bool IsFileOperationError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or SecurityException;

    private async Task ConnectSelectedAsync()
    {
        if (connectionBusy || workspace is null || secrets is null)
        {
            return;
        }

        if (connectionTree.SelectedNode is not { Tag: TreeSelection { EntryId: { } entryId } selection } node)
        {
            MessageBox.Show(this, "Select an RDP server in the connection tree.", "RDP connection", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (sessions.TryGetValue(selection, out SessionState? existing))
        {
            ShowSelectedSession();
            if (existing.CleanupFailed)
            {
                MessageBox.Show(this, "Restart YACMan before reconnecting this server.", "RDP cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }

        string name = $"{node.Text} ({node.Parent?.FullPath})";
        SessionState? state = null;
        connectionBusy = true;
        connectionTree.Enabled = false;
        menuStrip.Enabled = false;
        try
        {
            ConnectionWorkspace current = workspace.Workspace;
            RdpConnectionPlan plan = RdpConnectionPlan.Create(current, selection.FileId, entryId);
            ConnectionCredentialsResolver resolver = new(secrets);
            using ResolvedCredentials? credentials = await resolver.ResolveAsync(current, selection.FileId, entryId, PromptForSecretAsync);
            if (credentials is null)
            {
                return;
            }

            RdpSessionView view = new() { Dock = DockStyle.Fill, Visible = false };
            state = new(selection, view, name);
            sessions.Add(selection, state);
            view.Connected += Session_Connected;
            view.Disconnected += Session_Disconnected;
            view.DisplayResizeStatusChanged += Session_DisplayResizeStatusChanged;
            view.SettingUnavailable += Session_SettingUnavailable;
            sessionPanel.Controls.Add(view);
            ShowSelectedSession();
            sessionPanel.PerformLayout();
            if (view.ClientWarning is not null)
            {
                MessageBox.Show(this, $"{name}: {view.ClientWarning}", "RDP client selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            view.Connect(plan, credentials);
        }
        catch (Exception ex)
        {
            string message = $"{name}: {ex.Message}";
            if (state is not null && !state.CleanupPending)
            {
                try { DisposeSession(state); }
                catch (Exception cleanupError)
                {
                    state.CleanupFailed = true;
                    message += $"\n\nRDP cleanup failed. Restart YACMan before reconnecting: {cleanupError.Message}";
                }
            }
            MessageBox.Show(this, message, "RDP connection failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            connectionBusy = false;
            connectionTree.Enabled = true;
            menuStrip.Enabled = true;
        }
    }

    private async ValueTask<SecretValue?> PromptForSecretAsync(SecretPrompt prompt, CancellationToken token)
    {
        return await InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            using SecretPromptDialog dialog = new(prompt);
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.TakePassword() : null;
        }, token);
    }

    private void ShowSelectedSession()
    {
        TreeSelection? selected = connectionTree.SelectedNode?.Tag as TreeSelection;
        foreach (SessionState state in sessions.Values)
        {
            if (state.Selection != selected && !state.View.IsDisposed)
            {
                state.View.Visible = false;
            }
        }
        if (selected is not null && sessions.TryGetValue(selected, out SessionState? active) && !active.View.IsDisposed)
        {
            active.View.Visible = true;
            active.View.BringToFront();
        }
    }

    private SessionState? FindSession(object? sender) => sessions.Values.FirstOrDefault(state => ReferenceEquals(state.View, sender));

    private void DisposeSession(SessionState state)
    {
        state.View.Connected -= Session_Connected;
        state.View.Disconnected -= Session_Disconnected;
        state.View.DisplayResizeStatusChanged -= Session_DisplayResizeStatusChanged;
        state.View.SettingUnavailable -= Session_SettingUnavailable;
        state.View.Dispose();
        sessions.Remove(state.Selection);
    }

    private void DisconnectSession(SessionState state)
    {
        try
        {
            if (!state.View.Disconnect())
            {
                Session_Disconnected(state.View, 0);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            MessageBox.Show(this, $"{state.DisplayName}: {ex.Message}", "RDP disconnect failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void Session_Connected(object? sender, EventArgs e)
    {
        if (FindSession(sender) is { CleanupPending: false, CleanupFailed: false } state)
        {
            state.Connected = true;
            UpdateEntryIcon(state);
        }
    }

    private async void Session_Disconnected(object? sender, int reason)
    {
        if (FindSession(sender) is not { CleanupPending: false, CleanupFailed: false } state)
        {
            return;
        }
        state.Connected = false;
        UpdateEntryIcon(state);
        state.CleanupPending = true;
        await Task.Yield();
        if (IsDisposed)
        {
            return;
        }

        string name = state.DisplayName;
        try
        {
            DisposeSession(state);
            if (reason is not (0 or 1 or 2))
            {
                MessageBox.Show(this, $"{name}: the RDP session ended (reason {reason}).", "RDP disconnected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            state.CleanupFailed = true;
            MessageBox.Show(this, $"{name}: restart YACMan before reconnecting.\n\n{ex.Message}", "RDP cleanup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            state.CleanupPending = false;
        }
    }

    private void Session_SettingUnavailable(object? sender, string warning)
    {
        if (FindSession(sender) is { } state)
        {
            MessageBox.Show(this, $"{state.DisplayName}: {warning}", "RDP setting unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void Session_DisplayResizeStatusChanged(object? sender, string? error)
    {
        if (error is not null && FindSession(sender) is { } state)
        {
            MessageBox.Show(this, $"{state.DisplayName}: display resize failed: {error}", "RDP display resize", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
