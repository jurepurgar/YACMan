using System.Runtime.InteropServices;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.Rdp;

namespace YACMan.App.Connections;

internal sealed class SessionManager
{
    private readonly Panel panel;
    private readonly Dictionary<TreeSelection, SessionState> sessions = [];
    private readonly Dictionary<TreeSelection, string> errors = [];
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
    public bool CanDisconnect(TreeSelection selection) => !IsBusy && sessions.TryGetValue(selection, out SessionState? state)
        && !state.CleanupPending && !state.CleanupFailed;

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

    public async Task ConnectAsync(TreeSelection selection, string name, ConnectionWorkspace workspace, SecretStore secrets,
        Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt)
    {
        if (IsBusy || selection.EntryId is not { } entryId)
        {
            return;
        }
        if (sessions.TryGetValue(selection, out SessionState? existing))
        {
            ShowSelection(selection);
            if (existing.CleanupFailed && !HasError(selection))
            {
                ShowError(selection, "RDP cleanup failed", "Restart YACMan before reconnecting this server.");
            }
            return;
        }

        ClearError(selection);
        SessionState? state = null;
        IsBusy = true;
        BusyChanged?.Invoke(true);
        try
        {
            pendingSelection = selection;
            pendingProgress = "Getting credentials...";
            ShowSelection(selection);
            progressLabel.Refresh();
            RdpConnectionPlan plan = RdpConnectionPlan.Create(workspace, selection.FileId, entryId);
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
        catch (Exception ex)
        {
            string message = $"{name}: {ex.Message}";
            if (state is not null && !state.CleanupPending)
            {
                try
                {
                    DisposeSession(state);
                }
                catch (Exception cleanupError)
                {
                    state.CleanupFailed = true;
                    message += $"\n\nRDP cleanup failed. Restart YACMan before reconnecting: {cleanupError.Message}";
                }
            }
            ShowError(selection, "RDP connection failed", message);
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
                progress = "Connecting to server over RDP...";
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

    public void Disconnect(TreeSelection selection)
    {
        if (!CanDisconnect(selection) || !sessions.TryGetValue(selection, out SessionState? state))
        {
            return;
        }
        try
        {
            if (!state.View.Disconnect())
            {
                Session_Disconnected(state.View, new RdpDisconnectInfo(0));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            ShowError(state.Selection, "RDP disconnect failed", $"{state.DisplayName}: {ex.Message}");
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

    private void Session_Connected(object? sender, EventArgs e)
    {
        if (FindSession(sender) is { CleanupPending: false, CleanupFailed: false } state)
        {
            state.Connected = true;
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
        ConnectionChanged?.Invoke(state.Selection);
        state.CleanupPending = true;
        ShowSelection(selectedSelection);
        await Task.Yield();
        if (panel.IsDisposed)
        {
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

    private sealed class SessionState(TreeSelection selection, RdpSessionView view, string displayName)
    {
        public TreeSelection Selection { get; } = selection;
        public RdpSessionView View { get; } = view;
        public string DisplayName { get; set; } = displayName;
        public bool Connected { get; set; }
        public bool CleanupPending { get; set; }
        public bool CleanupFailed { get; set; }
    }
}
