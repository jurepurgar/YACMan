using System.Runtime.InteropServices;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.Rdp;

namespace YACMan.App.Connections;

internal sealed class SessionManager(Panel panel, JsonFileStorage storage)
{
    private readonly Dictionary<TreeSelection, SessionState> sessions = [];
    private readonly List<RememberedConnection> unavailableConnections = [];
    private SessionData remembered = new([]);
    private string? sessionStatePath;

    public event Action<TreeSelection>? ConnectionChanged;
    public event Action<bool>? BusyChanged;
    public event Action<string, string, MessageBoxIcon>? Message;

    public bool IsBusy { get; private set; }
    public bool HasSessions => sessions.Count > 0;
    public bool HasPendingCleanup => sessions.Values.Any(state => state.CleanupPending);
    public IEnumerable<TreeSelection> Selections => sessions.Keys;
    public IReadOnlyList<RememberedConnection> UnavailableConnections => unavailableConnections;

    public bool HasSession(TreeSelection selection) => sessions.ContainsKey(selection);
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

    public SessionData LoadRemembered(string path)
    {
        try
        {
            remembered = storage.LoadSession(path);
        }
        catch (FileNotFoundException)
        {
            remembered = new([]);
        }
        catch (DirectoryNotFoundException)
        {
            remembered = new([]);
        }
        sessionStatePath = path;
        return remembered;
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
        return resolved;
    }

    public void SaveRemembered(WindowPlacement mainWindow, int treeWidth)
    {
        if (sessionStatePath is null)
        {
            return;
        }

        RememberedConnection[] connected = sessions.Values.Where(state => state.Connected && state.Selection.EntryId is not null)
            .Select(state => new RememberedConnection(state.Selection.FileId, state.Selection.EntryId!.Value))
            .Concat(unavailableConnections).Distinct().ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(sessionStatePath)!);
        storage.SaveSession(sessionStatePath, new(connected, mainWindow, treeWidth));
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
            if (existing.CleanupFailed)
            {
                Message?.Invoke("Restart YACMan before reconnecting this server.", "RDP cleanup failed", MessageBoxIcon.Error);
            }
            return;
        }

        SessionState? state = null;
        IsBusy = true;
        BusyChanged?.Invoke(true);
        try
        {
            RdpConnectionPlan plan = RdpConnectionPlan.Create(workspace, selection.FileId, entryId);
            ConnectionCredentialsResolver resolver = new(secrets);
            using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace, selection.FileId, entryId, prompt);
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
            panel.Controls.Add(view);
            ShowSelection(selection);
            panel.PerformLayout();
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
            Message?.Invoke(message, "RDP connection failed", MessageBoxIcon.Error);
        }
        finally
        {
            IsBusy = false;
            BusyChanged?.Invoke(false);
        }
    }

    public void ShowSelection(TreeSelection? selected)
    {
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
                Session_Disconnected(state.View, 0);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            Message?.Invoke($"{state.DisplayName}: {ex.Message}", "RDP disconnect failed", MessageBoxIcon.Error);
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
            ConnectionChanged?.Invoke(state.Selection);
        }
    }

    private async void Session_Disconnected(object? sender, int reason)
    {
        if (FindSession(sender) is not { CleanupPending: false, CleanupFailed: false } state)
        {
            return;
        }
        state.Connected = false;
        ConnectionChanged?.Invoke(state.Selection);
        state.CleanupPending = true;
        await Task.Yield();
        if (panel.IsDisposed)
        {
            return;
        }

        string name = state.DisplayName;
        try
        {
            DisposeSession(state);
            if (reason is not (0 or 1 or 2))
            {
                Message?.Invoke($"{name}: the RDP session ended (reason {reason}).", "RDP disconnected", MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            state.CleanupFailed = true;
            Message?.Invoke($"{name}: restart YACMan before reconnecting.\n\n{ex.Message}", "RDP cleanup failed", MessageBoxIcon.Error);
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
            Message?.Invoke($"{state.DisplayName}: {warning}", "RDP setting unavailable", MessageBoxIcon.Warning);
        }
    }

    private void Session_DisplayResizeStatusChanged(object? sender, string? error)
    {
        if (error is not null && FindSession(sender) is { } state)
        {
            Message?.Invoke($"{state.DisplayName}: display resize failed: {error}", "RDP display resize", MessageBoxIcon.Warning);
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
