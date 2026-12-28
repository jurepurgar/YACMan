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
    private readonly Dictionary<TreeSelection, ConnectionState> connections = [];
    private readonly List<RememberedConnection> unavailableConnections = [];
    private readonly Label progressLabel = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false, BackColor = SystemColors.Control };
    private readonly Panel errorPanel = new() { Dock = DockStyle.Fill, Visible = false, BackColor = SystemColors.Control, Padding = new Padding(20) };
    private readonly TextBox errorText = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Control, ForeColor = SystemColors.ControlText, AccessibleName = "Connection error" };
    private SessionData remembered = new([]);
    private bool rememberedResolved;
    private TreeSelection? selectedSelection;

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
    public event Action<TreeSelection>? SshCleanupCompleted;
    public event Action<string, string, MessageBoxIcon>? Message;

    public bool HasSessions => Sessions.Any();
    public bool HasPendingOperations => connections.Values.Any(state => state.Operation is not null);
    public bool HasPendingCleanup => Sessions.Any(state => state.CleanupPending);
    public IEnumerable<TreeSelection> Selections => connections.Where(pair => pair.Value.Session is not null).Select(pair => pair.Key);
    public IEnumerable<TreeSelection> PendingOperations => connections.Where(pair => pair.Value.Operation is not null).Select(pair => pair.Key);
    public IReadOnlyList<RememberedConnection> UnavailableConnections => unavailableConnections;

    public bool HasSession(TreeSelection selection) => GetSession(selection) is not null;
    public bool HasError(TreeSelection selection) => GetConnectionState(selection)?.Error is not null;
    public bool IsOperationInProgress(TreeSelection selection) => GetConnectionState(selection)?.Operation is not null;
    public bool HasOperationsInFile(Guid fileId) => PendingOperations.Any(selection => selection.FileId == fileId);
    public bool IsConnected(TreeSelection selection) => GetSession(selection)?.Connected == true;
    public bool IsReconnecting(TreeSelection selection) => GetConnectionState(selection)?.Operation?.IsReconnect == true;
    public bool IsConnectedForTree(TreeSelection selection) => IsConnected(selection) || IsReconnecting(selection);
    public bool IsActiveForTree(TreeSelection selection) => IsConnectedForTree(selection) ||
        GetConnectionState(selection)?.Operation?.IsConnecting == true;
    public bool CanDisconnect(TreeSelection selection) => GetSession(selection) is { CleanupPending: false, CleanupFailed: false }
        && !IsOperationInProgress(selection);
    public bool HasRdpSession(TreeSelection selection) => GetSession(selection)?.View is RdpSessionView;
    public bool CanReconnect(TreeSelection selection) => GetSession(selection) is { View: RdpSessionView, Connected: true, CleanupPending: false, CleanupFailed: false }
        && !IsOperationInProgress(selection);
    public RdpSessionView? ConnectedRdpView(TreeSelection selection) =>
        GetSession(selection) is { View: RdpSessionView view, Connected: true } ? view : null;

    public bool CanMove(TreeSelection source, TreeSelection destination) =>
        !connections.ContainsKey(destination) && !IsOperationInProgress(source) &&
        GetSession(source) is not { CleanupPending: true };

    public void Move(TreeSelection source, TreeSelection destination)
    {
        if (connections.Remove(source, out ConnectionState? state))
        {
            if (state.Session is { } session)
            {
                session.Selection = destination;
            }
            connections.Add(destination, state);
        }
        if (selectedSelection == source)
        {
            selectedSelection = destination;
        }
    }

    public void UpdateDisplayName(TreeSelection selection, string name)
    {
        if (GetSession(selection) is { } state)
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
        foreach (KeyValuePair<TreeSelection, ConnectionState> pair in connections
            .Where(pair => pair.Value.Error is not null && !available.Contains(pair.Key)).ToArray())
        {
            pair.Value.Error = null;
            RemoveEmptyState(pair.Key, pair.Value);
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

    public SessionData Capture(WindowPlacement mainWindow, int treeWidth, IEnumerable<TreeSelection>? temporarySelections = null)
    {
        HashSet<TreeSelection> temporary = temporarySelections is null ? [] : [.. temporarySelections];
        IEnumerable<RememberedConnection> retained = rememberedResolved ? unavailableConnections : remembered.Connections;
        RememberedConnection[] connected = [.. Sessions.Where(state => state.Connected && state.Selection.EntryId is not null &&
                !temporary.Contains(state.Selection))
            .Select(state => new RememberedConnection(state.Selection.FileId, state.Selection.EntryId!.Value))
            .Concat(retained).Distinct()];
        return new(connected, mainWindow, treeWidth);
    }

    public async Task ConnectAsync(TreeSelection selection, string name, WorkspaceSession workspaceSession, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, ResolvedCredentials? alternateCredentials = null)
    {
        if (selection.EntryId is not { } entryId || IsOperationInProgress(selection))
        {
            return;
        }
        if (GetSession(selection) is { } existing)
        {
            ShowSelection(selection);
            if (existing.CleanupFailed && !HasError(selection))
            {
                ShowError(selection, "Session cleanup failed", "Restart YACMan before reconnecting this server.");
            }
            return;
        }

        ClearError(selection);
        ConnectionOperation operation = StartOperation(selection, "Getting credentials...", isReconnect: false, isConnecting: true);
        await ConnectCoreAsync(selection, entryId, name, workspaceSession, secrets, prompt, operation, alternateCredentials);
    }

    private async Task ConnectCoreAsync(TreeSelection selection, Guid entryId, string name, WorkspaceSession workspaceSession, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, ConnectionOperation operation, ResolvedCredentials? alternateCredentials = null)
    {
        SessionState? state = null;
        ConnectionType? type = null;
        bool awaitingRdpConnection = false;
        try
        {
            ConnectionWorkspace workspace = workspaceSession.Workspace;
            if (operation.IsReconnect)
            {
                UpdateOperationProgress(selection, operation, "Getting credentials...");
            }
            type = workspace.Files.First(file => file.Id == selection.FileId).FindEntry(entryId).ConnectionType;
            SshConnectionPlan? sshPlan = type == ConnectionType.Ssh ? SshConnectionPlan.Create(workspace, selection.FileId, entryId) : null;
            RdpConnectionPlan? rdpPlan = type != ConnectionType.Ssh ? RdpConnectionPlan.Create(workspace, selection.FileId, entryId) : null;
            ConnectionCredentialsResolver resolver = new(secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials? credentials = alternateCredentials ?? await resolver.ResolveAsync(workspace, selection.FileId, entryId, prompt,
                externalSourceStarting: sourceId =>
                {
                    if (sourceId == ConnectionCredentialsResolver.LapsSourceId)
                    {
                        UpdateOperationProgress(selection, operation, "Getting LAPS credentials...");
                    }
                }, allowSshPrivateKey: sshPlan is not null);
            if (credentials is null)
            {
                return;
            }

            if (sshPlan is not null)
            {
                if (string.IsNullOrWhiteSpace(credentials.Username) || (credentials.PrivateKeyPath is null && credentials.Password is null))
                {
                    throw new InvalidOperationException("Configure a username and password or SSH private key file for this connection.");
                }
                string sshUsername = SshConnectionPlan.FormatUsername(credentials.Username, credentials.Domain);
                UpdateOperationProgress(selection, operation, "Connecting to server over SSH...");
                TerminalControl terminal = new() { Dock = DockStyle.Fill, Visible = false };
                state = new(selection, terminal, name);
                GetOrCreateState(selection).Session = state;
                panel.Controls.Add(terminal);
                ShowSelection(selectedSelection);
                panel.PerformLayout();
                int columns = terminal.Columns, rows = terminal.Rows;
                Func<SshHostKey, SshHostKeyDecision> verifyHostKey = key =>
                    (SshHostKeyDecision)panel.Invoke(() => workspaceSession.EvaluateHostKey(selection.FileId, key));
                SshSession ssh = credentials.PrivateKeyPath is { } keyPath
                    ? await Task.Run(() => SshSession.ConnectWithPrivateKeyAsync(sshPlan.Host, sshPlan.Connection.Port,
                        sshUsername, keyPath, credentials.Password?.Bytes, columns, rows, verifyHostKey))
                    : await Task.Run(() => SshSession.ConnectAsync(sshPlan.Host, sshPlan.Connection.Port,
                        sshUsername, credentials.Password!.Bytes, columns, rows, verifyHostKey));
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
                if (selectedSelection == selection)
                {
                    terminal.Focus();
                }
                return;
            }
            RdpConnectionPlan plan = rdpPlan ?? throw new InvalidOperationException("The RDP connection plan is unavailable.");
            RdpGatewaySettings gateway = RdpGatewayCredentialsResolver.ResolveProfile(workspace, selection.FileId, plan.Gateway, secrets);
            using SecretValue? gatewayToken = gateway is { Usage: not RdpGatewayUsage.Never, Credentials: RdpGatewayCredentials.AccessToken or RdpGatewayCredentials.DirectToken }
                ? await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, selection.FileId, gateway, secrets, prompt) : null;
            if (gateway is { Usage: not RdpGatewayUsage.Never, Credentials: RdpGatewayCredentials.AccessToken or RdpGatewayCredentials.DirectToken } && gatewayToken is null)
            {
                return;
            }
            using ResolvedCredentials? gatewayCredentials = gateway is { Usage: not RdpGatewayUsage.Never, Credentials: RdpGatewayCredentials.Profile or RdpGatewayCredentials.DirectPassword }
                ? await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, selection.FileId, gateway, secrets, prompt) : null;
            if (gateway is { Usage: not RdpGatewayUsage.Never, Credentials: RdpGatewayCredentials.Profile or RdpGatewayCredentials.DirectPassword } && gatewayCredentials is null)
            {
                return;
            }
            UpdateOperationProgress(selection, operation, "Connecting to server over RDP...");
            RdpSessionView view = new() { Dock = DockStyle.Fill, Visible = false };
            state = new(selection, view, name);
            GetOrCreateState(selection).Session = state;
            view.Connected += Session_Connected;
            view.Disconnected += Session_Disconnected;
            view.DisplayResizeStatusChanged += Session_DisplayResizeStatusChanged;
            view.SettingUnavailable += Session_SettingUnavailable;
            panel.Controls.Add(view);
            ShowSelection(selectedSelection);
            panel.PerformLayout();
            progressLabel.Refresh();
            if (view.ClientWarning is not null)
            {
                Message?.Invoke($"{name}: {view.ClientWarning}", "RDP client selection", MessageBoxIcon.Warning);
            }
            view.Connect(plan, credentials, gatewayToken, gatewayCredentials, panel.ClientSize);
            awaitingRdpConnection = true;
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
                        if (state.CleanupFailed && GetConnectionState(selection)?.Error is { } cleanupMessage)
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
            if (!awaitingRdpConnection)
            {
                FinishOperation(selection, operation);
            }
        }
    }

    public void ShowSelection(TreeSelection? selected)
    {
        selectedSelection = selected;
        if (progressLabel.Parent is null)
        {
            panel.Controls.Add(progressLabel);
        }
        foreach (SessionState state in Sessions)
        {
            if (state.Selection != selected && !state.View.IsDisposed)
            {
                state.View.Visible = false;
            }
        }
        ConnectionState? selectedState = selected is not null ? GetConnectionState(selected) : null;
        string? progress = selectedState?.Operation?.Progress;
        if (selectedState?.Session is { } active && !active.View.IsDisposed)
        {
            active.View.Visible = true;
            active.View.BringToFront();
            if (progress is null && !active.Connected && !active.CleanupPending && !active.CleanupFailed)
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
        if (selectedState?.Error is { } error)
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
        GetOrCreateState(selection).Error = $"{title}{Environment.NewLine}{Environment.NewLine}{message}";
        ConnectionChanged?.Invoke(selection);
        ShowSelection(selectedSelection);
    }

    private void ClearError(TreeSelection selection)
    {
        if (GetConnectionState(selection) is { Error: not null } state)
        {
            state.Error = null;
            RemoveEmptyState(selection, state);
            ConnectionChanged?.Invoke(selection);
        }
    }

    private ConnectionOperation StartOperation(TreeSelection selection, string progress, bool isReconnect, bool isConnecting)
    {
        ConnectionOperation operation = new(progress, isReconnect, isConnecting);
        GetOrCreateState(selection).Operation = operation;
        ConnectionChanged?.Invoke(selection);
        ShowSelection(selectedSelection);
        return operation;
    }

    private void UpdateOperationProgress(TreeSelection selection, ConnectionOperation operation, string progress)
    {
        operation.Progress = progress;
        if (selectedSelection == selection && ReferenceEquals(GetConnectionState(selection)?.Operation, operation))
        {
            ShowSelection(selectedSelection);
            progressLabel.Refresh();
        }
    }

    private void FinishOperation(TreeSelection selection, ConnectionOperation? operation)
    {
        if (operation is not null && GetConnectionState(selection) is { } state && ReferenceEquals(state.Operation, operation))
        {
            state.Operation = null;
            RemoveEmptyState(selection, state);
            ConnectionChanged?.Invoke(selection);
            ShowSelection(selectedSelection);
        }
    }

    public async Task ReconnectAsync(TreeSelection selection, WorkspaceSession workspaceSession, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt)
    {
        if (selection.EntryId is not { } entryId || !CanReconnect(selection) || GetSession(selection) is not { View: RdpSessionView view } state)
        {
            return;
        }

        ConnectionOperation operation = StartOperation(selection, "Reconnecting to server over RDP...", isReconnect: true, isConnecting: true);
        string name = state.DisplayName;
        TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        state.DisconnectCompletion = completion;
        bool disconnected = false;
        bool handedOff = false;
        try
        {
            try
            {
                ClearError(selection);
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
                ShowSelection(selectedSelection);
            }

            if (disconnected && !panel.IsDisposed)
            {
                handedOff = true;
                await ConnectCoreAsync(selection, entryId, name, workspaceSession, secrets, prompt, operation);
            }
        }
        finally
        {
            if (!handedOff)
            {
                FinishOperation(selection, operation);
            }
        }
    }

    public void Disconnect(TreeSelection selection)
    {
        if (!CanDisconnect(selection) || GetSession(selection) is not { } state)
        {
            return;
        }
        if (state.Ssh is not null)
        {
            _ = DisconnectSshAsync(state, null);
            return;
        }
        ConnectionOperation operation = StartOperation(selection, "Disconnecting from server...", isReconnect: false, isConnecting: false);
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
            FinishOperation(selection, operation);
        }
    }

    private Task DisconnectSshAsync(SessionState state, Exception? error) =>
        state.SshCleanupTask ??= DisconnectSshCoreAsync(state, error);

    private async Task DisconnectSshCoreAsync(SessionState state, Exception? error)
    {
        if (state.CleanupPending || state.CleanupFailed || !ReferenceEquals(GetSession(state.Selection), state))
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
        SshCleanupCompleted?.Invoke(state.Selection);
    }

    public async Task<bool> ShutdownSshAsync()
    {
        foreach (SessionState state in Sessions.Where(item => item.Ssh is not null).ToArray())
        {
            await DisconnectSshAsync(state, null);
            if (state.CleanupFailed)
            {
                return false;
            }
        }
        return true;
    }

    private SessionState? FindSession(object? sender) => Sessions.FirstOrDefault(state => ReferenceEquals(state.View, sender));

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
        if (GetConnectionState(state.Selection) is { } connection && ReferenceEquals(connection.Session, state))
        {
            connection.Session = null;
            RemoveEmptyState(state.Selection, connection);
            ConnectionChanged?.Invoke(state.Selection);
        }
    }

    private void Session_Connected(object? sender, EventArgs e)
    {
        if (FindSession(sender) is { CleanupPending: false, CleanupFailed: false } state)
        {
            state.Connected = true;
            ConnectionOperation? operation = GetConnectionState(state.Selection)?.Operation;
            if (operation is not null)
            {
                FinishOperation(state.Selection, operation);
            }
            else
            {
                ShowSelection(selectedSelection);
                ConnectionChanged?.Invoke(state.Selection);
            }
        }
    }

    private async void Session_Disconnected(object? sender, RdpDisconnectInfo disconnect)
    {
        if (FindSession(sender) is not { CleanupPending: false, CleanupFailed: false } state)
        {
            return;
        }
        state.Connected = false;
        state.CleanupPending = true;
        ConnectionOperation? operation = state.DisconnectCompletion is null ? GetConnectionState(state.Selection)?.Operation : null;
        if (operation is not null)
        {
            FinishOperation(state.Selection, operation);
        }
        else
        {
            ConnectionChanged?.Invoke(state.Selection);
            ShowSelection(selectedSelection);
        }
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

    private ConnectionState? GetConnectionState(TreeSelection selection) => connections.GetValueOrDefault(selection);

    private ConnectionState GetOrCreateState(TreeSelection selection)
    {
        if (!connections.TryGetValue(selection, out ConnectionState? state))
        {
            state = new();
            connections.Add(selection, state);
        }
        return state;
    }

    private SessionState? GetSession(TreeSelection selection) => GetConnectionState(selection)?.Session;

    private IEnumerable<SessionState> Sessions => connections.Values.Select(state => state.Session).OfType<SessionState>();

    private void RemoveEmptyState(TreeSelection selection, ConnectionState state)
    {
        if (state.Session is null && state.Error is null && state.Operation is null)
        {
            connections.Remove(selection);
        }
    }

    private sealed class ConnectionState
    {
        public SessionState? Session { get; set; }
        public string? Error { get; set; }
        public ConnectionOperation? Operation { get; set; }
    }

    private sealed class ConnectionOperation(string progress, bool isReconnect, bool isConnecting)
    {
        public string Progress { get; set; } = progress;
        public bool IsReconnect { get; } = isReconnect;
        public bool IsConnecting { get; } = isConnecting;
    }

    private sealed class SessionState(TreeSelection selection, Control view, string displayName)
    {
        public TreeSelection Selection { get; set; } = selection;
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
