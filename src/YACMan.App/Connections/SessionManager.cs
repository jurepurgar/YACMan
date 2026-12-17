using System.Runtime.InteropServices;
using TerminalView;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.Rdp;
using YACMan.Ssh;

namespace YACMan.App.Connections;

internal sealed class SessionManager
{
    private readonly Panel panel;
    private readonly Dictionary<TreeSelection, SessionState> sessions = [];
    private readonly Dictionary<TreeSelection, string> errors = [];
    private readonly HashSet<TreeSelection> reconnecting = [];
    private readonly List<RememberedConnection> unavailableConnections = [];
    private readonly Label progressLabel = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false, BackColor = SystemColors.Control };
    private readonly Panel errorPanel = new() { Dock = DockStyle.Fill, Visible = false, BackColor = SystemColors.Control, Padding = new Padding(20) };
    private readonly TextBox errorText = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Control, ForeColor = SystemColors.ControlText, AccessibleName = "Connection error" };
    private SessionData remembered = new([]);
    private bool rememberedResolved;
    private TreeSelection? selectedSelection;
    private TreeSelection? pendingSelection;
    private string? pendingProgress;

    public SessionManager(Panel panel)
    {
        this.panel = panel;
        Button dismissButton = new() { Text = "Dismiss", AutoSize = true };
        dismissButton.Click += (_, _) =>
        {
            if (selectedSelection is not null)
            {
                ClearError(selectedSelection);
                ShowSelection(selectedSelection);
            }
        };
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(dismissButton);
        errorPanel.Controls.Add(errorText);
        errorPanel.Controls.Add(buttons);
        panel.Controls.Add(errorPanel);
    }

    public event Action<TreeSelection>? ConnectionChanged;
    public event Action<bool>? BusyChanged;
    public event Action<string, string, MessageBoxIcon>? Message;

    public bool IsBusy { get; private set; }
    public bool HasSessions => sessions.Count > 0;
    public bool HasPendingCleanup => sessions.Values.Any(state => state.CleanupPending);
    public IEnumerable<TreeSelection> Selections => sessions.Keys;
    public IReadOnlyList<RememberedConnection> UnavailableConnections => unavailableConnections;

    public bool HasSession(TreeSelection selection) => sessions.ContainsKey(selection);
    public bool HasError(TreeSelection selection) => errors.ContainsKey(selection);
    public bool IsConnected(TreeSelection selection) => sessions.TryGetValue(selection, out SessionState? state) && state.Connected;
    public bool IsReconnecting(TreeSelection selection) => reconnecting.Contains(selection);
    public bool IsConnectedForTree(TreeSelection selection) => IsConnected(selection) || IsReconnecting(selection);
    public bool CanDisconnect(TreeSelection selection) => !IsBusy && sessions.TryGetValue(selection, out SessionState? state)
        && !state.CleanupPending && !state.CleanupFailed;
    public bool HasRdpSession(TreeSelection selection) => sessions.TryGetValue(selection, out SessionState? state) && state.View is RdpSessionView;
    public bool CanReconnect(TreeSelection selection) => !IsBusy && sessions.TryGetValue(selection, out SessionState? state)
        && state.View is RdpSessionView && state.Connected && !state.CleanupPending && !state.CleanupFailed;

    public void UpdateDisplayName(TreeSelection selection, string name)
    {
        if (sessions.TryGetValue(selection, out SessionState? state))
        {
            state.DisplayName = name;
        }
    }

    public void LoadRemembered(SessionData session)
    {
        remembered = session;
        rememberedResolved = false;
    }

    public void RetainErrors(IEnumerable<TreeSelection> availableSelections)
    {
        HashSet<TreeSelection> available = [.. availableSelections];
        foreach (TreeSelection selection in errors.Keys.Where(selection => !available.Contains(selection)).ToArray())
        {
            errors.Remove(selection);
        }
    }

    public IReadOnlyList<TreeSelection> ResolveRemembered(IEnumerable<TreeSelection> availableSelections)
    {
        Dictionary<RememberedConnection, TreeSelection> available = availableSelections
            .Where(selection => selection.EntryId is not null)
            .ToDictionary(selection => new RememberedConnection(selection.FileId, selection.EntryId!.Value));
        List<TreeSelection> resolved = [];
        unavailableConnections.Clear();
        foreach (RememberedConnection item in remembered.Connections)
        {
            if (available.TryGetValue(item, out TreeSelection? selection))
            {
                resolved.Add(selection);
            }
            else
            {
                unavailableConnections.Add(item);
            }
        }
        rememberedResolved = true;
        return resolved;
    }

    public SessionData Capture(WindowPlacement mainWindow, int treeWidth)
    {
        IEnumerable<RememberedConnection> retained = rememberedResolved ? unavailableConnections : remembered.Connections;
        RememberedConnection[] connected = [.. sessions.Values.Where(state => state.Connected && state.Selection.EntryId is not null)
            .Select(state => new RememberedConnection(state.Selection.FileId, state.Selection.EntryId!.Value))
            .Concat(retained).Distinct()];
        return new(connected, mainWindow, treeWidth);
    }

    public async Task ConnectAsync(TreeSelection selection, string name, WorkspaceSession workspaceSession, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt)
    {
        ConnectionWorkspace workspace = workspaceSession.Workspace;
        if (IsBusy || selection.EntryId is not { } entryId)
        {
            return;
        }
        if (sessions.TryGetValue(selection, out SessionState? existing))
        {
            ShowSelection(selection);
            if (existing.CleanupFailed && !HasError(selection))
            {
                ShowError(selection, "Session cleanup failed", "Restart YACMan before reconnecting this server.");
            }
            return;
        }

        ClearError(selection);
        SessionState? state = null;
        ConnectionType? type = null;
        IsBusy = true;
        BusyChanged?.Invoke(true);
        try
        {
            pendingSelection = selection;
            pendingProgress = "Getting credentials...";
            ShowSelection(selection);
            progressLabel.Refresh();
            type = workspace.Files.First(file => file.Id == selection.FileId).FindEntry(entryId).ConnectionType;
            SshConnectionPlan? sshPlan = type == ConnectionType.Ssh ? SshConnectionPlan.Create(workspace, selection.FileId, entryId) : null;
            RdpConnectionPlan? rdpPlan = type != ConnectionType.Ssh ? RdpConnectionPlan.Create(workspace, selection.FileId, entryId) : null;
            ConnectionCredentialsResolver resolver = new(secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace, selection.FileId, entryId, prompt,
                externalSourceStarting: sourceId =>
                {
                    if (sourceId == ConnectionCredentialsResolver.LapsSourceId)
                    {
                        pendingProgress = "Getting LAPS credentials...";
                        ShowSelection(selectedSelection);
                        progressLabel.Refresh();
                    }
                });
            if (credentials is null)
            {
                return;
            }

            if (sshPlan is not null)
            {
                if (string.IsNullOrWhiteSpace(credentials.Username) || credentials.Password is null)
                {
                    throw new InvalidOperationException("Configure a username and password for this SSH connection.");
                }
                string sshUsername = SshConnectionPlan.FormatUsername(credentials.Username, credentials.Domain);
                pendingProgress = "Connecting to server over SSH...";
                TerminalControl terminal = new() { Dock = DockStyle.Fill, Visible = false };
                state = new(selection, terminal, name);
                sessions.Add(selection, state);
                panel.Controls.Add(terminal);
                ShowSelection(selection);
                panel.PerformLayout();
                int columns = terminal.Columns, rows = terminal.Rows;
                SshSession ssh = await Task.Run(() => SshSession.ConnectAsync(sshPlan.Host, sshPlan.Connection.Port,
                    sshUsername, credentials.Password.Bytes, columns, rows,
                    key => (SshHostKeyDecision)panel.Invoke(() => workspaceSession.EvaluateHostKey(selection.FileId, key))));
                state.Ssh = ssh;
                SessionState sshState = state;
                terminal.DataToSend += (_, data) =>
                {
                    if (!sshState.CleanupPending && !sshState.CleanupFailed)
                    {
                        try { ssh.Send(data); }
                        catch (InvalidOperationException ex) { _ = DisconnectSshAsync(sshState, ex); }
                    }
                };
                terminal.TerminalSizeChanged += (_, _) =>
                {
                    if (!sshState.CleanupPending && !sshState.CleanupFailed)
                    {
                        try { ssh.Resize(terminal.Columns, terminal.Rows); }
                        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException) { _ = DisconnectSshAsync(sshState, ex); }
                    }
                };
                ssh.Start(data => panel.InvokeAsync(() =>
                {
                    if (!terminal.IsDisposed && !sshState.CleanupPending)
                    {
                        terminal.Write(data);
                    }
                }), error => panel.BeginInvoke(() => _ = DisconnectSshAsync(sshState, error)));
                ssh.Resize(terminal.Columns, terminal.Rows);
                state.Connected = true;
                ConnectionChanged?.Invoke(selection);
                terminal.Focus();
                return;
            }
            RdpConnectionPlan plan = rdpPlan ?? throw new InvalidOperationException("The RDP connection plan is unavailable.");
            pendingProgress = "Connecting to server over RDP...";
            ShowSelection(selectedSelection);
            progressLabel.Refresh();
            RdpSessionView view = new() { Dock = DockStyle.Fill, Visible = false };
            state = new(selection, view, name);
            sessions.Add(selection, state);
            view.Connected += Session_Connected;
            view.Disconnected += Session_Disconnected;
            view.DisplayResizeStatusChanged += Session_DisplayResizeStatusChanged;
            view.SettingUnavailable += Session_SettingUnavailable;
            panel.Controls.Add(view);
            pendingSelection = null;
            pendingProgress = null;
            ShowSelection(selection);
            panel.PerformLayout();
            progressLabel.Refresh();
            if (view.ClientWarning is not null)
            {
                Message?.Invoke($"{name}: {view.ClientWarning}", "RDP client selection", MessageBoxIcon.Warning);
            }
            view.Connect(plan, credentials);
        }
        catch (SshHostKeyRejectedException ex)
        {
            if (state is not null)
            {
                DisposeSession(state);
            }
            using SshHostKeyDialog dialog = new(ex.Presented, ex.Decision);
            if (dialog.ShowDialog(panel.FindForm()) == DialogResult.OK && dialog.SelectedScope is { } scope)
            {
                try
                {
                    workspaceSession.SaveHostKey(selection.FileId, ex.Presented, scope);
                    ShowError(selection, "SSH host key saved", "The key was saved. Connect again to start the SSH session.");
                }
                catch (Exception saveError) when (saveError is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
                {
                    ShowError(selection, "SSH host key save failed", $"{name}: {saveError.Message}");
                }
            }
            else if (ex.Decision.Status == SshHostKeyStatus.Changed)
            {
                ShowError(selection, "SSH host key changed", $"{name}: the server's host key was not accepted.");
            }
        }
        catch (Exception ex)
        {
            string message = $"{name}: {ex.Message}";
            if (state is not null && !state.CleanupPending)
            {
                try
                {
                    if (state.Ssh is not null)
                    {
                        await DisconnectSshAsync(state, null);
                        if (state.CleanupFailed && errors.TryGetValue(selection, out string? cleanupMessage))
                        {
                            message += $"\n\n{cleanupMessage}";
                        }
                    }
                    else
                    {
                        DisposeSession(state);
                    }
                }
                catch (Exception cleanupError)
                {
                    state.CleanupFailed = true;
                    message += $"\n\n{type} cleanup failed. Restart YACMan before reconnecting: {cleanupError.Message}";
                }
            }
            ShowError(selection, type is null ? "Connection failed" : $"{type} connection failed", message);
        }
        finally
        {
            pendingSelection = null;
            pendingProgress = null;
            ShowSelection(selectedSelection);
            IsBusy = false;
            BusyChanged?.Invoke(false);
        }
    }

    public void ShowSelection(TreeSelection? selected)
    {
        selectedSelection = selected;
        if (progressLabel.Parent is null)
        {
            panel.Controls.Add(progressLabel);
        }
        foreach (SessionState state in sessions.Values)
        {
            if (state.Selection != selected && !state.View.IsDisposed)
            {
                state.View.Visible = false;
            }
        }
        string? progress = selected is not null && selected == pendingSelection ? pendingProgress : null;
        if (selected is not null && sessions.TryGetValue(selected, out SessionState? active) && !active.View.IsDisposed)
        {
            active.View.Visible = true;
            active.View.BringToFront();
            if (!active.Connected && !active.CleanupPending && !active.CleanupFailed)
            {
                progress = active.View is TerminalControl ? "Connecting to server over SSH..." : "Connecting to server over RDP...";
            }
        }
        progressLabel.Visible = progress is not null;
        if (progress is not null)
        {
            progressLabel.Text = progress;
            progressLabel.BringToFront();
        }
        if (selected is not null && errors.TryGetValue(selected, out string? error))
        {
            errorText.Text = error;
            errorPanel.Visible = true;
            errorPanel.BringToFront();
        }
        else
        {
            errorPanel.Visible = false;
        }
    }

    private void ShowError(TreeSelection selection, string title, string message)
    {
        errors[selection] = $"{title}{Environment.NewLine}{Environment.NewLine}{message}";
        ConnectionChanged?.Invoke(selection);
        ShowSelection(selectedSelection);
    }

    private void ClearError(TreeSelection selection)
    {
        if (errors.Remove(selection))
        {
            ConnectionChanged?.Invoke(selection);
        }
    }

    public async Task ReconnectAsync(TreeSelection selection, WorkspaceSession workspaceSession, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt)
    {
        if (!CanReconnect(selection) || !sessions.TryGetValue(selection, out SessionState? state) || state.View is not RdpSessionView view)
        {
            return;
        }

        string name = state.DisplayName;
        TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        state.DisconnectCompletion = completion;
        bool disconnected = false;
        bool awaitingConnection = false;
        reconnecting.Add(selection);
        try
        {
            IsBusy = true;
            BusyChanged?.Invoke(true);
            try
            {
                ClearError(selection);
                pendingSelection = selection;
                pendingProgress = "Reconnecting to server over RDP...";
                ShowSelection(selectedSelection);
                if (!view.Disconnect())
                {
                    Session_Disconnected(view, new RdpDisconnectInfo(0));
                }
                disconnected = await completion.Task;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                ShowError(selection, "RDP disconnect failed", $"{name}: {ex.Message}");
            }
            finally
            {
                state.DisconnectCompletion = null;
                pendingSelection = null;
                pendingProgress = null;
                ShowSelection(selectedSelection);
                IsBusy = false;
                BusyChanged?.Invoke(false);
            }

            if (disconnected && !panel.IsDisposed)
            {
                await ConnectAsync(selection, name, workspaceSession, secrets, prompt);
                awaitingConnection = sessions.TryGetValue(selection, out SessionState? replacement) &&
                    !ReferenceEquals(replacement, state) && !replacement.Connected && !replacement.CleanupPending && !replacement.CleanupFailed;
            }
        }
        finally
        {
            if (!awaitingConnection)
            {
                FinishReconnect(selection);
            }
        }
    }

    private void FinishReconnect(TreeSelection selection)
    {
        if (reconnecting.Remove(selection))
        {
            ConnectionChanged?.Invoke(selection);
        }
    }

    public void Disconnect(TreeSelection selection)
    {
        if (!CanDisconnect(selection) || !sessions.TryGetValue(selection, out SessionState? state))
        {
            return;
        }
        if (state.Ssh is not null)
        {
            _ = DisconnectSshAsync(state, null);
            return;
        }
        try
        {
            RdpSessionView view = (RdpSessionView)state.View;
            if (!view.Disconnect())
            {
                Session_Disconnected(view, new RdpDisconnectInfo(0));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            ShowError(state.Selection, "RDP disconnect failed", $"{state.DisplayName}: {ex.Message}");
        }
    }

    private Task DisconnectSshAsync(SessionState state, Exception? error) =>
        state.SshCleanupTask ??= DisconnectSshCoreAsync(state, error);

    private async Task DisconnectSshCoreAsync(SessionState state, Exception? error)
    {
        if (state.CleanupPending || state.CleanupFailed || !sessions.TryGetValue(state.Selection, out SessionState? current) || !ReferenceEquals(state, current))
        {
            return;
        }
        state.CleanupPending = true;
        state.Connected = false;
        ConnectionChanged?.Invoke(state.Selection);
        ShowSelection(selectedSelection);
        try
        {
            if (state.Ssh is not null)
            {
                await state.Ssh.DisposeAsync();
            }
            DisposeSession(state);
            if (error is not null)
            {
                ShowError(state.Selection, "SSH disconnected", $"{state.DisplayName}: {error.Message}");
            }
        }
        catch (Exception ex)
        {
            state.CleanupFailed = true;
            ShowError(state.Selection, "SSH cleanup failed", $"{state.DisplayName}: {ex.Message}");
        }
        finally
        {
            state.CleanupPending = false;
            ShowSelection(selectedSelection);
        }
    }

    public async Task<bool> ShutdownSshAsync()
    {
        foreach (SessionState state in sessions.Values.Where(item => item.Ssh is not null).ToArray())
        {
            await DisconnectSshAsync(state, null);
            if (state.CleanupFailed)
            {
                return false;
            }
        }
        return true;
    }

    private SessionState? FindSession(object? sender) => sessions.Values.FirstOrDefault(state => ReferenceEquals(state.View, sender));

    private void DisposeSession(SessionState state)
    {
        if (state.View is RdpSessionView view)
        {
            view.Connected -= Session_Connected;
            view.Disconnected -= Session_Disconnected;
            view.DisplayResizeStatusChanged -= Session_DisplayResizeStatusChanged;
            view.SettingUnavailable -= Session_SettingUnavailable;
        }
        state.View.Dispose();
        sessions.Remove(state.Selection);
    }

    private void Session_Connected(object? sender, EventArgs e)
    {
        if (FindSession(sender) is { CleanupPending: false, CleanupFailed: false } state)
        {
            state.Connected = true;
            reconnecting.Remove(state.Selection);
            ShowSelection(selectedSelection);
            ConnectionChanged?.Invoke(state.Selection);
        }
    }

    private async void Session_Disconnected(object? sender, RdpDisconnectInfo disconnect)
    {
        if (FindSession(sender) is not { CleanupPending: false, CleanupFailed: false } state)
        {
            return;
        }
        state.Connected = false;
        if (state.DisconnectCompletion is null)
        {
            reconnecting.Remove(state.Selection);
        }
        ConnectionChanged?.Invoke(state.Selection);
        state.CleanupPending = true;
        ShowSelection(selectedSelection);
        await Task.Yield();
        if (panel.IsDisposed)
        {
            state.DisconnectCompletion?.TrySetResult(false);
            return;
        }

        string name = state.DisplayName;
        string? disconnectError = null;
        if (disconnect.Reason is not (0 or 1 or 2))
        {
            string description = string.IsNullOrWhiteSpace(disconnect.Description)
                ? "No additional description is available."
                : disconnect.Description.Trim();
            string extended = disconnect.ExtendedReason is { } code ? $"; extended reason {code}" : "";
            disconnectError = $"{name}: {description}\n\nDisconnect reason: {disconnect.Reason}{extended}.";
            if (disconnect.DescriptionError is not null)
            {
                disconnectError += $"\n\nCould not retrieve the RDP error description: {disconnect.DescriptionError}";
            }
        }
        try
        {
            DisposeSession(state);
            if (disconnectError is not null)
            {
                ShowError(state.Selection, "RDP disconnected", disconnectError);
            }
        }
        catch (Exception ex)
        {
            state.CleanupFailed = true;
            string message = $"{name}: restart YACMan before reconnecting.\n\n{ex.Message}";
            if (disconnectError is not null)
            {
                message = $"{disconnectError}\n\n{message}";
            }
            ShowError(state.Selection, "RDP cleanup failed", message);
        }
        finally
        {
            state.CleanupPending = false;
            ShowSelection(selectedSelection);
            state.DisconnectCompletion?.TrySetResult(!state.CleanupFailed && disconnectError is null);
        }
    }

    private void Session_SettingUnavailable(object? sender, string warning)
    {
        if (FindSession(sender) is { } state)
        {
            Message?.Invoke($"{state.DisplayName}: {warning}", "RDP setting unavailable", MessageBoxIcon.Warning);
        }
    }

    private void Session_DisplayResizeStatusChanged(object? sender, string? error)
    {
        if (error is not null && FindSession(sender) is { } state)
        {
            ShowError(state.Selection, "RDP display resize failed", $"{state.DisplayName}: {error}");
        }
    }

    private sealed class SessionState(TreeSelection selection, Control view, string displayName)
    {
        public TreeSelection Selection { get; } = selection;
        public Control View { get; } = view;
        public SshSession? Ssh { get; set; }
        public Task? SshCleanupTask { get; set; }
        public TaskCompletionSource<bool>? DisconnectCompletion { get; set; }
        public string DisplayName { get; set; } = displayName;
        public bool Connected { get; set; }
        public bool CleanupPending { get; set; }
        public bool CleanupFailed { get; set; }
    }
}
