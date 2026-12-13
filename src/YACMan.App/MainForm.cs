using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using YACMan.Core.ConnectionTree;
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
    private RdpSessionView? session;

    public MainForm()
    {
        InitializeComponent();
        InitializeTreeCommands();
        ToolStripMenuItem settingsMenu = new("&Settings");
        ToolStripMenuItem globalSettingsItem = new("&Global credentials...");
        globalSettingsItem.Click += GlobalSettings_Click;
        settingsMenu.DropDownItems.Add(globalSettingsItem);
        menuStrip.Items.Add(settingsMenu);
        Shown += MainForm_Shown;
    }

    private void GlobalSettings_Click(object? sender, EventArgs e)
    {
        if (workspace is null || secrets is null) return;
        using GlobalCredentialsDialog dialog = new(workspace.Workspace, secrets);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            RunFileAction(() => workspace.UpdateGlobalSettings(dialog.ResultOverrides, dialog.NewSecret));
    }

    private void MainForm_Shown(object? sender, EventArgs e)
    {
        try
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(roaming)) throw new InvalidOperationException("The roaming application data folder is unavailable.");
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

        try
        {
            session = new RdpSessionView { Dock = DockStyle.Fill };
            session.Connected += Session_Connected;
            session.Disconnected += Session_Disconnected;
            session.DisplayResizeStatusChanged += Session_DisplayResizeStatusChanged;
            sessionPanel.Controls.Add(session);
            statusLabel.Text = $"RDP client {session.ClientVersion}. Enter a server name or address.";
            connectButton.Enabled = true;
            if (session.ClientWarning is not null)
            {
                MessageBox.Show(this, session.ClientWarning, "RDP client selection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TypeLoadException)
        {
            statusLabel.Text = "RDP control could not be initialized.";
            MessageBox.Show(this, ex.Message, "RDP initialization failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (workspace is null) return;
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
            if (result != DialogResult.Yes) e.Cancel = true;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        secrets?.Dispose();
        base.OnFormClosed(e);
    }

    private void NewFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null) return;
        using SaveFileDialog dialog = NewSaveDialog();
        dialog.OverwritePrompt = false;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        RunFileAction(() => workspace.Create(dialog.FileName), dialog.FileName);
    }

    private void OpenFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null) return;
        using OpenFileDialog dialog = new() { Filter = ConnectionFileFilter, DefaultExt = "json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (RunFileAction(() => workspace.Open(dialog.FileName), dialog.FileName)) ReportMissingProfiles();
    }

    private void SaveFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is not null && SelectedFile() is { } file) RunFileAction(() => workspace.Save(file.Document.Id));
    }

    private void SaveAsMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null || SelectedFile() is not { } file) return;
        using SaveFileDialog dialog = NewSaveDialog();
        dialog.FileName = file.Path;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        RunFileAction(() => workspace.SaveAs(file.Document.Id, dialog.FileName));
    }

    private void CloseFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null) return;
        if (SelectedFile() is { } file)
        {
            if (ConfirmSaveChanges(file)) RunFileAction(() => workspace.Close(file.Document.Id, discardChanges: true));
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
    }

    private RestoredConnectionFile? SelectedFile() => connectionTree.SelectedNode?.Tag is TreeSelection selected
        ? workspace?.Files.FirstOrDefault(file => file.Document.Id == selected.FileId) : null;

    private bool ConfirmSaveChanges(RestoredConnectionFile file)
    {
        if (workspace is null || !workspace.IsDirty(file.Document.Id)) return true;
        DialogResult answer = MessageBox.Show(this, $"Save changes to '{file.Document.Name}'?\n\n{file.Path}",
            "Unsaved changes", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (answer == DialogResult.Cancel) return false;
        if (answer == DialogResult.No) return true;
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
        if (workspace is null) return;
        connectionTree.BeginUpdate();
        try
        {
            connectionTree.Nodes.Clear();
            foreach (RestoredConnectionFile file in workspace.Files)
            {
                Guid fileId = file.Document.Id;
                TreeSelection fileSelection = new(fileId, null, null);
                TreeNode root = new(file.Document.Name + (workspace.IsDirty(fileId) ? " *" : "")) { Tag = fileSelection, ToolTipText = file.Path };
                TreeNode? selectedNode = null;
                foreach (ConnectionGroup group in file.Document.Groups)
                {
                    TreeSelection groupSelection = new(fileId, group.Id, null);
                    TreeNode groupNode = new(group.Name) { Tag = groupSelection };
                    foreach (ConnectionEntry entry in group.Entries)
                    {
                        TreeSelection entrySelection = new(fileId, group.Id, entry.Id);
                        TreeNode entryNode = new(entry.Name) { Tag = entrySelection };
                        groupNode.Nodes.Add(entryNode);
                        if (selected == entrySelection && selectPath is null) selectedNode = entryNode;
                    }
                    root.Nodes.Add(groupNode);
                    if (selected == groupSelection && selectPath is null) selectedNode = groupNode;
                }
                connectionTree.Nodes.Add(root);
                root.Expand();
                if (selectedNode is not null) connectionTree.SelectedNode = selectedNode;
                if (selectPath is not null
                    ? string.Equals(file.Path, Path.GetFullPath(selectPath), StringComparison.OrdinalIgnoreCase)
                    : selected == fileSelection) connectionTree.SelectedNode = root;
                if (selected?.FileId == fileId && selected.GroupId is not null)
                    root.Nodes.Cast<TreeNode>().FirstOrDefault(node => node.Tag is TreeSelection item && item.GroupId == selected.GroupId)?.Expand();
            }
            foreach (FileRestoreFailure failure in workspace.Failures)
            {
                connectionTree.Nodes.Add(new TreeNode($"Unavailable: {failure.Path}") { Tag = failure, ToolTipText = failure.Error.Message });
            }
            bool hasFile = SelectedFile() is not null;
            saveFileMenuItem.Enabled = hasFile;
            saveAsMenuItem.Enabled = hasFile;
            closeFileMenuItem.Enabled = hasFile;
        }
        finally
        {
            connectionTree.EndUpdate();
        }
    }

    private void ReportWorkspaceIssues()
    {
        if (workspace is null) return;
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
        if (workspace is null) return;
        IReadOnlyList<ProfileReferenceIssue> issues = workspace.Workspace.FindMissingProfiles();
        if (issues.Count == 0) return;
        string details = string.Join(Environment.NewLine, issues.Select(issue =>
            $"Profile {issue.Reference.ProfileId} (file: {issue.Source.FileId?.ToString() ?? "global"}, item: {issue.Source.NodeId?.ToString() ?? "defaults"})"));
        MessageBox.Show(this, $"Some credential profiles are missing or unavailable. Their references were retained.\n\n{details}",
            "Missing credential profiles", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private static bool IsFileOperationError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or SecurityException;

    private void ConnectButton_Click(object? sender, EventArgs e)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            connectButton.Enabled = false;
            serverTextBox.Enabled = false;
            disconnectButton.Enabled = true;
            statusLabel.Text = "Connecting...";
            session.Connect(serverTextBox.Text);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            SetDisconnected();
            statusLabel.Text = $"Connection failed: {ex.Message}";
            MessageBox.Show(this, ex.Message, "RDP connection failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void DisconnectButton_Click(object? sender, EventArgs e)
    {
        try
        {
            session?.Disconnect();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "RDP disconnect failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void Session_Connected(object? sender, EventArgs e)
    {
        statusLabel.Text = "Connected.";
    }

    private void Session_Disconnected(object? sender, int reason)
    {
        SetDisconnected();
        statusLabel.Text = $"Disconnected (reason {reason}).";
    }

    private void Session_DisplayResizeStatusChanged(object? sender, string? error)
    {
        statusLabel.Text = error is null ? "Connected." : $"Connected; display resize failed: {error}";
    }

    private void SetDisconnected()
    {
        connectButton.Enabled = session is not null;
        disconnectButton.Enabled = false;
        serverTextBox.Enabled = true;
    }
}
