using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Security;
using System.Text.Json;
using System.Xml;
using YACMan.Abstractions.Secrets;
using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.App.Updates;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Import;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.PowerShell;
using YACMan.Ssh;

namespace YACMan.App;

public partial class MainForm : Form
{
    private const string ConnectionFileFilter = "YACMan connection files (*.yacman)|*.yacman";
    private static readonly Icon ApplicationIcon = new(typeof(MainForm), "YACMan.ico");
    private readonly string[] startupFiles;
    private readonly SecretStore? secrets;
    private WorkspaceSession? workspace;
    private ProfileEditingService? profileEditing;
    private readonly SessionManager sessionManager;
    private readonly UpdateService updateService;
    private readonly McpServerService? mcpServer;
    private readonly PowerShellCommandService powerShellCommands = new();
    private readonly SshCommandService sshCommands = new();
    private TreeIcons? treeIcons;
    private bool lastWindowStateMaximized;
    private bool shutdownComplete;
    private bool shutdownInProgress;
    private bool reorderingTree;
    private int? rememberedTreeWidth;

    public MainForm() : this(new([], false), null, null)
    {
    }

    internal MainForm(StartupOptions startup, WorkspaceSession? workspace, SecretStore? secrets)
    {
        startupFiles = startup.Files;
        this.workspace = workspace;
        this.secrets = secrets;
        InitializeComponent();
        Icon = ApplicationIcon;
        sessionManager = new(sessionPanel);
        if (workspace is not null)
        {
            McpApproval approval = new(CaptureMcpApprovalModeAsync);
            McpPowerShellTargets mcpTargets = new(CaptureMcpWorkspaceAsync, PromptForSecretAsync, powerShellCommands);
            McpPowerShellRunner powerShellRunner = new(mcpTargets, approval);
            McpSshTargets sshTargets = new(CaptureMcpWorkspaceAsync, PromptForSecretAsync, EvaluateMcpSshHostKey,
                ApproveMcpSshHostKeyAsync, sshCommands);
            McpFileRunner fileRunner = new(CaptureMcpWorkspaceAsync, powerShellRunner, sshTargets, approval);
            McpCommandTools commandTools = new(CaptureMcpWorkspaceAsync, mcpTargets, sshTargets, approval);
            mcpServer = new(new McpConnectionTreeTool(CaptureMcpTreeAsync, approval), new McpEventLogTools(powerShellRunner), new McpFileTools(fileRunner),
                commandTools, ApproveMcpClientAsync, startup.McpAvailable);
        }
        sessionManager.ConnectionChanged += SessionManager_ConnectionChanged;
        sessionManager.Message += SessionManager_Message;
        InitializeSessionTabs();
        InitializeTreeIcons();
        InitializeTreeCommands();
        ToolStripMenuItem importItem = new("&Import RDCMan file...");
        importItem.Click += ImportRdg_Click;
        fileMenu.DropDownItems.Insert(fileMenu.DropDownItems.IndexOf(openFileMenuItem) + 1, importItem);
        ToolStripMenuItem settingsMenu = new("&Settings");
        ToolStripMenuItem optionsItem = new("&Options...");
        optionsItem.Click += Options_Click;
        ToolStripMenuItem defaultsItem = new("&Default connection settings...");
        defaultsItem.Click += DefaultConnectionSettings_Click;
        ToolStripMenuItem profilesItem = new("Global credential &profiles...");
        profilesItem.Click += GlobalProfiles_Click;
        ToolStripMenuItem repairProfilesItem = new("&Repair missing profiles...");
        repairProfilesItem.Click += RepairMissingProfiles_Click;
        settingsMenu.DropDownItems.AddRange([optionsItem, defaultsItem, profilesItem, repairProfilesItem]);
        menuStrip.Items.Add(settingsMenu);
        ToolStripMenuItem helpMenu = new("&Help");
        ToolStripMenuItem documentationItem = new("Online &documentation");
        documentationItem.Click += Documentation_Click;
        ToolStripMenuItem checkForUpdatesItem = new("Check for &updates...");
        checkForUpdatesItem.Click += CheckForUpdates_Click;
        updateService = new(this, () => shutdownInProgress);
        updateService.CheckingChanged += checking => checkForUpdatesItem.Enabled = !checking;
        ToolStripMenuItem whatsNewItem = new("What's &New...");
        whatsNewItem.Click += WhatsNew_Click;
        ToolStripMenuItem aboutItem = new("&About YACMan...");
        aboutItem.Click += About_Click;
        helpMenu.DropDownItems.AddRange([documentationItem, checkForUpdatesItem, whatsNewItem, aboutItem]);
        menuStrip.Items.Add(helpMenu);
        Shown += MainForm_Shown;
    }

    private void Documentation_Click(object? sender, EventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/jurepurgar/YACMan/blob/main/docs/user-guide.md")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"The documentation could not be opened.\n\n{ex.Message}",
                "YACMan", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void CheckForUpdates_Click(object? sender, EventArgs e)
    {
        await updateService.CheckForUpdatesAsync(manual: true);
    }

    private void WhatsNew_Click(object? sender, EventArgs e)
    {
        ShowWhatsNew();
    }

    private void ShowWhatsNew()
    {
        if (workspace is null)
        {
            return;
        }
        using WhatsNewDialog dialog = new(ReleaseNotes.Read(), workspace.SuppressWhatsNew);
        dialog.ShowDialog(this);
        string version = ReleaseNotes.CurrentVersion.ToString();
        if (workspace.LastWhatsNewVersion is { } saved && Version.Parse(saved) > ReleaseNotes.CurrentVersion)
        {
            version = saved;
        }
        RunFileAction(() => workspace.UpdateWhatsNew(dialog.SuppressWhatsNew, version));
    }

    private void About_Click(object? sender, EventArgs e)
    {
        Assembly assembly = typeof(MainForm).Assembly;
        string? informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string version = informationalVersion?.Split('+')[0] ?? assembly.GetName().Version?.ToString() ?? "Unknown";
        string copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
        MessageBox.Show(this, $"Yet Another Connection Manager\nVersion {version}\n\n{copyright}\nMIT License",
            "About YACMan", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void Options_Click(object? sender, EventArgs e)
    {
        if (workspace is null)
        {
            return;
        }

        using OptionsDialog dialog = new(workspace.ServerSortOrder, workspace.ConnectedIconColorArgb,
            workspace.DisconnectedIconColorArgb, workspace.UseModernVisualStyles, workspace.ShowSessionTabs,
            workspace, mcpServer!);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        bool optionsChanged = dialog.ServerSortOrder != workspace.ServerSortOrder ||
            dialog.ConnectedIconColorArgb != workspace.ConnectedIconColorArgb ||
            dialog.DisconnectedIconColorArgb != workspace.DisconnectedIconColorArgb ||
            dialog.UseModernVisualStyles != workspace.UseModernVisualStyles ||
            dialog.ShowSessionTabs != workspace.ShowSessionTabs || dialog.SuppressWhatsNew != workspace.SuppressWhatsNew;
        if (optionsChanged)
        {
            if (!RunFileAction(() => workspace.UpdateOptions(dialog.ServerSortOrder,
                dialog.ConnectedIconColorArgb, dialog.DisconnectedIconColorArgb, dialog.UseModernVisualStyles, dialog.ShowSessionTabs,
                dialog.SuppressWhatsNew)))
            {
                return;
            }
            RebuildTreeIcons(connectionTree.DeviceDpi);
            UpdateSessionTabs();
        }
    }

    private void GlobalProfiles_Click(object? sender, EventArgs e)
    {
        if (workspace is null || profileEditing is null)
        {
            return;
        }

        using CredentialProfilesDialog dialog = new(workspace, profileEditing, null);
        dialog.ShowDialog(this);
    }

    private void RepairMissingProfiles_Click(object? sender, EventArgs e)
    {
        if (workspace is null || profileEditing is null || secrets is null)
        {
            return;
        }
        using MissingProfileRepairDialog dialog = new(workspace, profileEditing, secrets);
        RunFileAction(() => dialog.ShowDialog(this));
    }

    private bool OfferRepairForMissingCredentials(TreeSelection selection, bool includeGateway, bool includeConnection = true)
    {
        if (workspace is null || selection.EntryId is not { } entryId)
        {
            return false;
        }
        ConnectionWorkspace current = workspace.Workspace;
        ResolvedSetting<ProfileSelection>? credentials = current.ResolveCredentials(selection.FileId, entryId);
        ResolvedSetting<RdpGatewaySettings>? gateway = includeGateway
            ? current.ResolveSection<RdpGatewaySettings>(selection.FileId, entryId) : null;
        bool missing = current.FindMissingProfiles().Any(issue =>
            (includeConnection && issue.SectionType is null && issue.Source == credentials?.Source && issue.Reference == credentials.Value.Reference) ||
            (issue.SectionType == typeof(RdpGatewaySettings) && gateway?.Value.Usage is RdpGatewayUsage.Always or RdpGatewayUsage.Detect &&
                issue.Source == gateway.Source && issue.Reference == gateway.Value.Profile));
        if (!missing)
        {
            return false;
        }
        if (MessageBox.Show(this, "This operation requires an unavailable credential profile. No substitute credentials were used.\n\nReview and repair the missing reference now?",
            "Missing credential profile", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
        {
            RepairMissingProfiles_Click(this, EventArgs.Empty);
        }
        return true;
    }

    private void DefaultConnectionSettings_Click(object? sender, EventArgs e)
    {
        if (workspace is null || profileEditing is null)
        {
            return;
        }

        using DefaultConnectionSettingsDialog dialog = new(profileEditing);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            RunFileAction(() => workspace.UpdateGlobalSettings(dialog.ResultOverrides, dialog.NewSecrets));
        }
    }

    private void NavigateToSettingsSource(SettingsSource source)
    {
        if (workspace is null || profileEditing is null)
        {
            return;
        }

        if (source.Kind == SettingsSourceKind.Global)
        {
            using DefaultConnectionSettingsDialog dialog = new(profileEditing);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                RunFileAction(() => workspace.UpdateGlobalSettings(dialog.ResultOverrides, dialog.NewSecrets));
            }
            return;
        }

        RestoredConnectionFile? file = source.FileId is { } fileId
            ? workspace.Files.FirstOrDefault(item => item.Document.Id == fileId)
            : null;
        if (file is null)
        {
            return;
        }

        if (source.Kind == SettingsSourceKind.File)
        {
            using FileEditDialog dialog = new(profileEditing, file.Document, mcpServer?.IsAvailable == true);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditFile(profileEditing.CurrentDocument(file.Document.Id), dialog.ItemName, dialog.ResultOverrides), dialog.NewSecrets));
            }
            return;
        }

        if (source.NodeId is not { } nodeId)
        {
            return;
        }

        if (FindGroup(file.Document.Groups, nodeId) is { } group)
        {
            Guid? parentGroupId = FindParentGroupId(file.Document, nodeId);
            using GroupEditDialog dialog = new(profileEditing, file.Document.Id, mcpServer?.IsAvailable == true, group, parentGroupId);
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditGroup(profileEditing.CurrentDocument(file.Document.Id), nodeId, dialog.ItemName, dialog.ResultOverrides, dialog.Color), dialog.NewSecrets));
            }
            return;
        }

        foreach (ConnectionGroup parent in file.Document.Groups)
        {
            ConnectionEntry? entry = FindEntry(parent, nodeId);
            if (entry is not null)
            {
                Guid? parentGroupId = FindEntryParentGroupId(file.Document, parent, nodeId);
                if (parentGroupId is not { } groupId)
                {
                    return;
                }
                using ConnectionEditDialog dialog = new(profileEditing, file.Document.Id, groupId, mcpServer?.IsAvailable == true, entry);
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    RunFileAction(() => workspace.UpdateDocument(ConnectionDocumentEditor.EditEntry(profileEditing.CurrentDocument(file.Document.Id), groupId, nodeId,
                        dialog.ItemName, dialog.Host, dialog.ResultOverrides), dialog.NewSecrets));
                }
                return;
            }
        }
    }

    private static ConnectionGroup? FindGroup(IEnumerable<ConnectionGroup> groups, Guid nodeId)
    {
        foreach (ConnectionGroup group in groups)
        {
            if (group.Id == nodeId)
            {
                return group;
            }
            ConnectionGroup? found = FindGroup(group.Groups, nodeId);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    private static Guid? FindParentGroupId(ConnectionDocument document, Guid nodeId)
    {
        return FindParentGroupId(document.Groups, nodeId, null);
    }

    private static Guid? FindParentGroupId(IEnumerable<ConnectionGroup> groups, Guid nodeId, Guid? parentId)
    {
        foreach (ConnectionGroup group in groups)
        {
            if (group.Id == nodeId)
            {
                return parentId;
            }
            Guid? found = FindParentGroupId(group.Groups, nodeId, group.Id);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    private static ConnectionEntry? FindEntry(ConnectionGroup group, Guid entryId)
    {
        ConnectionEntry? entry = group.Entries.FirstOrDefault(item => item.Id == entryId);
        if (entry is not null)
        {
            return entry;
        }
        foreach (ConnectionGroup child in group.Groups)
        {
            entry = FindEntry(child, entryId);
            if (entry is not null)
            {
                return entry;
            }
        }
        return null;
    }

    private static Guid? FindEntryParentGroupId(ConnectionDocument document, ConnectionGroup topLevel, Guid entryId)
    {
        return FindEntryParentGroupId(topLevel, entryId, topLevel.Id);
    }

    private static Guid? FindEntryParentGroupId(ConnectionGroup group, Guid entryId, Guid groupId)
    {
        if (group.Entries.Any(item => item.Id == entryId))
        {
            return groupId;
        }
        foreach (ConnectionGroup child in group.Groups)
        {
            Guid? found = FindEntryParentGroupId(child, entryId, child.Id);
            if (found is not null)
            {
                return found;
            }
        }
        return null;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (LicenseManager.UsageMode == LicenseUsageMode.Designtime)
        {
            return;
        }
        try
        {
            WorkspaceSession loaded = workspace ?? throw new InvalidOperationException("The workspace is unavailable.");
            SecretStore secretStore = secrets ?? throw new InvalidOperationException("The secret store is unavailable.");
            SessionData session = loaded.Session;
            sessionManager.LoadRemembered(session);
            loaded.CaptureSession = () => sessionManager.Capture(CaptureWindowPlacement(), workspaceSplit.SplitterDistance, quickConnectEntries.Keys);
            rememberedTreeWidth = session.TreeWidth;
            if (session.MainWindow is { } placement)
            {
                RestoreWindowPlacement(placement);
            }
            RebuildTreeIcons(connectionTree.DeviceDpi);
            UpdateSessionTabs();
            profileEditing = new(loaded, secretStore, NavigateToSettingsSource);
            profileEditing.ProfileChanged += _ => RunFileAction(() => { });
        }
        catch (Exception ex) when (IsFileOperationError(ex))
        {
            workspace = null;
            MessageBox.Show(this, $"Application state could not be loaded. No state was overwritten.\n\n{ex.Message}",
                "YACMan startup failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState != FormWindowState.Minimized)
        {
            lastWindowStateMaximized = WindowState == FormWindowState.Maximized;
        }
    }

    private void RestoreWindowPlacement(WindowPlacement placement)
    {
        Rectangle bounds = new(placement.X, placement.Y, placement.Width, placement.Height);
        bool visible = Screen.AllScreens.Any(screen =>
        {
            Rectangle area = screen.WorkingArea;
            long horizontal = Math.Min((long)area.Right, (long)placement.X + placement.Width) - Math.Max((long)area.Left, placement.X);
            return horizontal >= Math.Min(100, placement.Width) && placement.Y >= area.Top &&
                (long)placement.Y + Math.Min(30, placement.Height) <= area.Bottom;
        });
        StartPosition = FormStartPosition.Manual;
        if (visible)
        {
            Bounds = bounds;
        }
        else
        {
            Rectangle area = Screen.PrimaryScreen!.WorkingArea;
            Size = new(Math.Min(placement.Width, area.Width), Math.Min(placement.Height, area.Height));
            Location = new(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Math.Max(0, (area.Height - Height) / 2));
        }
        if (placement.Maximized)
        {
            WindowState = FormWindowState.Maximized;
        }
    }

    private WindowPlacement CaptureWindowPlacement()
    {
        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height, lastWindowStateMaximized);
    }

    private void RestoreTreeWidth()
    {
        if (rememberedTreeWidth is not { } width)
        {
            return;
        }
        int minimum = workspaceSplit.Panel1MinSize;
        int maximum = workspaceSplit.ClientSize.Width - workspaceSplit.SplitterWidth - workspaceSplit.Panel2MinSize;
        if (maximum >= minimum)
        {
            workspaceSplit.SplitterDistance = Math.Clamp(width, minimum, maximum);
        }
    }

    private async void MainForm_Shown(object? sender, EventArgs e)
    {
        RestoreTreeWidth();
        if (workspace is null)
        {
            Close();
            return;
        }
        RefreshTree();
        if (mcpServer is { IsAvailable: true } && workspace.McpEnabled)
        {
            try
            {
                await mcpServer.StartAsync(workspace.McpPort);
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(this, $"The configured MCP server could not start. No MCP endpoint is available.\n\n{ex.Message}\n\nOpen Settings > Options > MCP to choose another port.",
                    "MCP server unavailable", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        foreach (string path in startupFiles)
        {
            RunFileAction(() =>
            {
                EnsureConnectionFileExtension(path);
                string fullPath = Path.GetFullPath(path);
                if (!workspace.Files.Any(file => string.Equals(file.Path, fullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    workspace.Open(fullPath);
                }
            }, path);
        }
        ReportWorkspaceIssues();
        await OfferReconnectAsync();
        if (!IsDisposed && !Disposing && !shutdownInProgress)
        {
            if (ReleaseNotes.ShouldShow(workspace.LastWhatsNewVersion, ReleaseNotes.CurrentVersion,
                workspace.HadApplicationStateAtStartup, workspace.SuppressWhatsNew))
            {
                ShowWhatsNew();
            }
            else if (ReleaseNotes.IsNewVersion(workspace.LastWhatsNewVersion, ReleaseNotes.CurrentVersion))
            {
                RunFileAction(() => workspace.UpdateWhatsNew(workspace.SuppressWhatsNew, ReleaseNotes.CurrentVersion.ToString()));
            }
            await updateService.CheckForUpdatesAsync(manual: false);
        }
    }

    private async Task OfferReconnectAsync()
    {
        IReadOnlyList<TreeSelection> selections = sessionManager.ResolveRemembered(DescendantNodes(connectionTree.Nodes)
            .Select(node => node.Tag).OfType<TreeSelection>());
        List<TreeNode> available = [.. selections.Select(FindEntryNode).OfType<TreeNode>()];
        if (sessionManager.UnavailableConnections.Count > 0)
        {
            string details = string.Join(Environment.NewLine, sessionManager.UnavailableConnections.Select(item => $"File {item.FileId}, server {item.EntryId}"));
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
        TreeSelection[] selected = [.. dialog.SelectedServers.Select(node => node.Tag).OfType<TreeSelection>()];
        foreach (TreeSelection selection in selected)
        {
            if (IsDisposed || Disposing)
            {
                return;
            }
            if (FindEntryNode(selection) is not { } node)
            {
                continue;
            }
            connectionTree.SelectedNode = node;
            node.EnsureVisible();
            await ConnectSelectedAsync();
        }
    }

    private async void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (shutdownComplete)
        {
            return;
        }
        if (shutdownInProgress)
        {
            e.Cancel = true;
            return;
        }
        if (groupOperationInProgress || sessionManager.HasPendingOperations || sessionManager.HasPendingCleanup ||

            HasPendingPowerShellCleanup() || HasPendingSshChildren())
        {
            e.Cancel = true;
            MessageBox.Show(this, "A connection or disconnection is in progress. Please wait before closing YACMan.",
                "Connection in progress", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if ((sessionManager.HasSessions || powerShellSessions.Count > 0 || sshChildSessions.Count > 0) && MessageBox.Show(this, "Close YACMan and disconnect all active sessions?",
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
            workspace.SaveApplication();
        }
        catch (Exception ex) when (IsFileOperationError(ex))
        {
            if (MessageBox.Show(this, $"Application state could not be saved: {ex.Message}\n\nExit anyway?",
                "YACMan shutdown failed", MessageBoxButtons.YesNo, MessageBoxIcon.Error) != DialogResult.Yes)
            {
                e.Cancel = true;
            }
        }
        if (!e.Cancel)
        {
            e.Cancel = true;
            shutdownInProgress = true;
            Enabled = false;
            try
            {
                await Task.Yield();
                // Stop accepting MCP requests first; cancelling commands lets the running requests finish.
                Task stoppingMcp = mcpServer?.StopAsync() ?? Task.CompletedTask;
                await Task.WhenAll(powerShellCommands.ResetAsync(), sshCommands.ResetAsync());
                await stoppingMcp;
                await ShutdownPowerShellAsync();
                if (await ShutdownSshChildrenAsync() && await sessionManager.ShutdownSshAsync())
                {
                    await powerShellCommands.DisposeAsync();
                    await sshCommands.DisposeAsync();
                    shutdownComplete = true;
                    Close();
                }
                else
                {
                    MessageBox.Show(this, "An SSH session could not be cleaned up. See the connection error for details.",
                        "YACMan shutdown failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Session shutdown failed: {ex.Message}", "YACMan shutdown failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                shutdownInProgress = false;
                if (!IsDisposed)
                {
                    Enabled = true;
                }
            }
        }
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

        RunFileAction(() =>
        {
            EnsureConnectionFileExtension(dialog.FileName);
            workspace.Create(dialog.FileName);
        }, dialog.FileName);
    }

    private void OpenFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null)
        {
            return;
        }

        using OpenFileDialog dialog = new() { Filter = ConnectionFileFilter, DefaultExt = "yacman", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (RunFileAction(() =>
        {
            EnsureConnectionFileExtension(dialog.FileName);
            workspace.Open(dialog.FileName);
        }, dialog.FileName))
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
        destination.FileName = Path.GetFileNameWithoutExtension(source.FileName) + ".yacman";
        if (destination.ShowDialog(this) == DialogResult.OK)
        {
            RunFileAction(() =>
            {
                EnsureConnectionFileExtension(destination.FileName);
                workspace.ImportNew(destination.FileName, result.Data);
            }, destination.FileName);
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

        RunFileAction(() =>
        {
            EnsureConnectionFileExtension(dialog.FileName);
            workspace.SaveAs(file.Document.Id, dialog.FileName);
        });
    }

    private void CloseFileMenuItem_Click(object? sender, EventArgs e)
    {
        if (workspace is null)
        {
            return;
        }

        if (SelectedFile() is { } file)
        {
            if (sessionManager.Selections.Any(item => item.FileId == file.Document.Id) || sessionManager.HasOperationsInFile(file.Document.Id)
                || powerShellSessions.Keys.Any(item => item.FileId == file.Document.Id) || sshChildSessions.Keys.Any(item => item.FileId == file.Document.Id)
                || groupReconnectEntries.Any(item => item.FileId == file.Document.Id))
            {
                MessageBox.Show(this, "Disconnect active servers and wait for pending connections in this file before closing it.", "Active connections", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (ConfirmSaveChanges(file))
            {
                RemoveQuickConnectEntries(file.Document.Id);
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
        if (reorderingTree)
        {
            return;
        }
        bool hasFile = SelectedFile() is not null;
        saveFileMenuItem.Enabled = hasFile;
        saveAsMenuItem.Enabled = hasFile;
        closeFileMenuItem.Enabled = hasFile || e.Node?.Tag is FileRestoreFailure;
        ShowSelectedSession();
    }

    private RestoredConnectionFile? SelectedFile()
    {
        TreeSelection? selected = connectionTree.SelectedNode?.Tag as TreeSelection ?? (connectionTree.SelectedNode?.Tag as SessionNodeSelection)?.Server;
        return selected is null ? null : workspace?.Files.FirstOrDefault(file => file.Document.Id == selected.FileId);
    }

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
        DefaultExt = "yacman",
        AddExtension = true
    };

    private static void EnsureConnectionFileExtension(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".yacman", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Select a YACMan connection file with the .yacman extension.");
        }
    }

    private bool RunFileAction(Action action, string? selectPath = null)
    {
        try
        {
            SessionNodeSelection? selectedSession = connectionTree.SelectedNode?.Tag as SessionNodeSelection;
            TreeSelection? selected = connectionTree.SelectedNode?.Tag as TreeSelection ?? selectedSession?.Server;
            action();
            RefreshTree(selected, selectPath);
            if (selectedSession is not null && selectPath is null && FindEntryNode(selectedSession.Server) is { } serverNode)
            {
                connectionTree.SelectedNode = serverNode.Nodes.Cast<TreeNode>().FirstOrDefault(node => Equals(node.Tag, selectedSession)) ?? serverNode;
            }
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

        HashSet<TreeSelection> expanded = [.. DescendantNodes(connectionTree.Nodes)
            .Where(node => node.IsExpanded && node.Tag is TreeSelection)
            .Select(node => (TreeSelection)node.Tag!)];
        using (connectionTree.SuspendPainting())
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
            sessionManager.RetainErrors(DescendantNodes(connectionTree.Nodes).Select(node => node.Tag).OfType<TreeSelection>());
            ShowSelectedSession();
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
        IEnumerable<ConnectionEntry> entries = group.Entries.Concat(workspace!.TemporaryEntries(fileId, group.Id));
        foreach (ConnectionEntry entry in ServerOrdering.Order(entries, workspace.ServerSortOrder,
            item => IsEntryActiveForTree(new(fileId, group.Id, item.Id))))
        {
            TreeSelection entrySelection = new(fileId, group.Id, entry.Id);
            bool active = IsEntryActiveForTree(entrySelection);
            bool hasError = sessionManager.HasError(entrySelection);
            bool temporary = quickConnectEntries.ContainsKey(entrySelection);
            sessionManager.UpdateDisplayName(entrySelection, $"{entry.Name} ({groupPath})");
            string entryIcon = TreeIcons.EntryKey(entry.ConnectionType, active);
            TreeNode entryNode = new(temporary ? $"{entry.Name} (quick)" : entry.Name)
            {
                Tag = entrySelection,
                ImageKey = entryIcon,
                SelectedImageKey = entryIcon,
                ToolTipText = temporary ? "Temporary Quick Connect entry. It is not saved and is removed when disconnected." :
                    hasError ? "Connection error. Select this server for details." : ""
            };
            SyncSessionNodes(entrySelection, entryNode);
            node.Nodes.Add(entryNode);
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

        if (MessageBox.Show(this, $"{issues.Count} credential profile reference(s) are missing or unavailable. The original references were retained.\n\nReview and repair them now? You can also use Settings > Repair missing profiles later.",
            "Missing credential profiles", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
        {
            RepairMissingProfiles_Click(this, EventArgs.Empty);
        }
    }

    private static bool IsFileOperationError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or SecurityException or SecretProtectionException;

    private async Task ConnectSelectedAsync(ResolvedCredentials? alternateCredentials = null, TreeSelection? selectedServer = null)
    {
        if (workspace is null || secrets is null)
        {
            return;
        }

        TreeSelection? selection = selectedServer ?? connectionTree.SelectedNode?.Tag as TreeSelection;
        TreeNode? node = selection is null ? null : FindEntryNode(selection);
        if (selection?.EntryId is null || node is null)
        {
            MessageBox.Show(this, "Select a server in the connection tree.", "Connection", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (quickConnectEntries.TryGetValue(selection, out QuickConnectProtocol protocol) && protocol == QuickConnectProtocol.PowerShell)
        {
            await StartPowerShellAsync(selection, alternateCredentials);
            return;
        }

        if (!sessionManager.HasSession(selection) && !sessionManager.IsOperationInProgress(selection) &&
            OfferRepairForMissingCredentials(selection, GetConnectionEntry(selection)?.ConnectionType == ConnectionType.Rdp, alternateCredentials is null))
        {
            return;
        }
        string name = $"{node.Text} ({node.Parent?.FullPath})";
        Task connection = sessionManager.ConnectAsync(selection, name, workspace, secrets, PromptForSecretAsync, alternateCredentials);
        ShowSelectedSession();
        await connection;
    }

    private async ValueTask<SecretValue?> PromptForSecretAsync(SecretPrompt prompt, CancellationToken token)
    {
        return await InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            using SecretPromptDialog dialog = new(prompt, token);
            DialogResult result = dialog.ShowDialog(this);
            token.ThrowIfCancellationRequested();
            return result == DialogResult.OK ? dialog.TakePassword() : null;
        }, token);
    }

    private void ShowSelectedSession()
    {
        DisplaySelectedSession();
        UpdateSessionTabs();
    }

    private void SessionManager_Message(string message, string title, MessageBoxIcon icon)
    {
        MessageBox.Show(this, message, title, MessageBoxButtons.OK, icon);
    }
}
