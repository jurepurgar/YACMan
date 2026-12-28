using TerminalView;
using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;
using YACMan.PowerShell;

namespace YACMan.App;

public partial class MainForm
{
    private readonly Dictionary<TreeSelection, List<PowerShellSessionState>> powerShellSessions = [];
    private readonly HashSet<TreeSelection> pendingPowerShellOperations = [];
    private int nextPowerShellNumber;

    private sealed class PowerShellSessionState(TreeSelection server, Guid id, int number, TerminalControl terminal)
    {
        public TreeSelection Server { get; set; } = server;
        public Guid Id { get; } = id;
        public int Number { get; } = number;
        public TerminalControl Terminal { get; } = terminal;
        public PowerShellInteractiveSession? Session { get; set; }
        public Task? CleanupTask { get; set; }
        public string? Error { get; set; }
        public bool Connected { get; set; }
        public bool CleanupPending { get; set; }
    }

    private async Task StartPowerShellAsync(TreeSelection server, ResolvedCredentials? alternateCredentials = null)
    {
        if (workspace is null || secrets is null || server.EntryId is not { } entryId)
        {
            return;
        }
        if (alternateCredentials is null && OfferRepairForMissingCredentials(server, includeGateway: false))
        {
            return;
        }
        TerminalControl terminal = new() { Dock = DockStyle.Fill, Visible = false };
        PowerShellSessionState state = new(server, Guid.NewGuid(), ++nextPowerShellNumber, terminal);
        if (!powerShellSessions.TryGetValue(server, out List<PowerShellSessionState>? sessions))
        {
            sessions = [];
            powerShellSessions.Add(server, sessions);
        }
        sessions.Add(state);
        sessionPanel.Controls.Add(terminal);
        SyncSessionNodes(server, FindEntryNode(server));
        SelectSessionNode(server, state.Id);
        terminal.Focus();

        try
        {
            PowerShellRemotingPlan plan = PowerShellRemotingPlan.Create(workspace.Workspace, server.FileId, entryId);
            ConnectionCredentialsResolver resolver = new(secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials? credentials = alternateCredentials ?? await resolver.ResolveAsync(workspace.Workspace, server.FileId, entryId,
                PromptForSecretAsync);
            if (credentials is null)
            {
                await RemovePowerShellStateAsync(state, null);
                return;
            }
            terminal.Write("Connecting to PowerShell...\r\n");
            PowerShellConnection connection = await PowerShellConnection.ConnectAsync(plan, credentials);
            PowerShellInteractiveSession session = new(connection);
            state.Session = session;
            terminal.DataToSend += (_, data) => session.Send(data);
            terminal.TerminalSizeChanged += (_, _) => session.Resize(terminal.Columns);
            await session.StartAsync(
                output => sessionPanel.InvokeAsync(() =>
                {
                    if (!terminal.IsDisposed)
                    {
                        terminal.Write(output);
                    }
                }),
                error => sessionPanel.BeginInvoke(() => _ = PowerShellSessionExitedAsync(state, error)), terminal.Columns);
            state.Connected = true;
            SyncSessionNodes(server, FindEntryNode(server));
            ShowSelectedSession();
            terminal.Focus();
        }
        catch (Exception ex)
        {
            state.Error = ex.Message;
            terminal.Write($"\u001b[31mPowerShell connection failed: {ex.Message}\u001b[0m\r\n");
            SyncSessionNodes(server, FindEntryNode(server));
            ShowSelectedSession();
        }
    }

    private async Task PowerShellSessionExitedAsync(PowerShellSessionState state, Exception? error)
    {
        if (state.CleanupPending)
        {
            return;
        }
        if (error is not null)
        {
            MessageBox.Show(this, $"PowerShell {state.Number}: {error.Message}", "PowerShell disconnected",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        try
        {
            await DisconnectPowerShellAsync(state);
        }
        catch (Exception cleanupError)
        {
            MessageBox.Show(this, $"PowerShell {state.Number}: {cleanupError.Message}", "PowerShell cleanup failed",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task DisconnectPowerShellAsync(PowerShellSessionState state)
    {
        if (state.CleanupTask is not null)
        {
            await state.CleanupTask;
            return;
        }
        state.CleanupPending = true;
        SyncSessionNodes(state.Server, FindEntryNode(state.Server));
        state.CleanupTask = RemovePowerShellStateAsync(state, state.Session);
        await state.CleanupTask;
    }

    private async Task RemovePowerShellStateAsync(PowerShellSessionState state, PowerShellInteractiveSession? session)
    {
        try
        {
            if (session is not null)
            {
                await session.DisposeAsync();
            }
        }
        finally
        {
            state.Terminal.Dispose();
            if (powerShellSessions.TryGetValue(state.Server, out List<PowerShellSessionState>? sessions))
            {
                sessions.Remove(state);
                if (sessions.Count == 0)
                {
                    powerShellSessions.Remove(state.Server);
                }
            }
            TreeNode? serverNode = FindEntryNode(state.Server);
            if (connectionTree.SelectedNode?.Tag is SessionNodeSelection selected && selected.Id == state.Id && serverNode is not null)
            {
                connectionTree.SelectedNode = serverNode;
            }
            SyncSessionNodes(state.Server, serverNode);
            ShowSelectedSession();
            TryRemoveQuickConnectEntry(state.Server);
        }
    }

    private bool HasPendingPowerShellOperation(TreeSelection selection) => pendingPowerShellOperations.Contains(selection);

    private bool HasPendingPowerShellCleanup() => powerShellSessions.Values.SelectMany(items => items)
        .Any(state => state.CleanupPending || (!state.Connected && state.Error is null));

    private bool HasPowerShellOperationsInFile(Guid fileId) => pendingPowerShellOperations.Any(item => item.FileId == fileId);

    private async Task ShutdownPowerShellAsync()
    {
        foreach (PowerShellSessionState state in powerShellSessions.Values.SelectMany(items => items).ToArray())
        {
            await DisconnectPowerShellAsync(state);
        }
    }

    private Task ListPowerShellSessionsAsync(TreeSelection selection) =>
        RunPowerShellScriptAsync(selection, PowerShellServerOperations.ListSessions);

    private async Task LogOffPowerShellSessionAsync(TreeSelection selection, bool confirm = true, bool requireConnected = false,
        Action<string>? reportError = null)
    {
        if (confirm && MessageBox.Show(this, $"Log off the active RDP session on '{GetServerName(selection)}' for the configured user?",
            "Confirm session logoff", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }
        await RunPowerShellOperationAsync(selection, PowerShellServerOperations.LogOffSession.Name, async (connection, credentials) =>
        {
            if (requireConnected && !HasConnectedRdpSession(selection))
            {
                throw new InvalidOperationException("The RDP session disconnected before logoff could be started.");
            }
            string username = credentials.Username
                ?? throw new InvalidOperationException("Configure RDP credentials so YACMan can safely identify the active session.");
            PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection,
                PowerShellServerOperations.LogOffSession,
                new Dictionary<string, object?> { ["UserName"] = username });
            if (PowerShellServerOperations.LogOffSession.ShowsOutput)
            {
                string output = PowerShellServerOperations.FormatOutput(result);
                using PowerShellOutputDialog dialog = new(PowerShellServerOperations.LogOffSession.Name, output);
                dialog.ShowDialog(this);
            }
        }, reportError);
    }

    private async Task RunPowerShellOperationAsync(TreeSelection selection, string operation,
        Func<PowerShellConnection, ResolvedCredentials, Task> action, Action<string>? reportError = null)
    {
        if (workspace is null || secrets is null || selection.EntryId is not { } entryId ||
            !pendingPowerShellOperations.Add(selection))
        {
            return;
        }
        try
        {
            if (OfferRepairForMissingCredentials(selection, includeGateway: false))
            {
                return;
            }
            PowerShellRemotingPlan plan = PowerShellRemotingPlan.Create(workspace.Workspace, selection.FileId, entryId);
            ConnectionCredentialsResolver resolver = new(secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace.Workspace, selection.FileId, entryId,
                PromptForSecretAsync);
            if (credentials is null)
            {
                return;
            }
            await using PowerShellConnection connection = await PowerShellConnection.ConnectAsync(plan, credentials);
            await action(connection, credentials);
        }
        catch (Exception ex)
        {
            string message = $"{GetServerName(selection)}: {ex.Message}";
            if (reportError is not null)
            {
                reportError(message);
            }
            else
            {
                MessageBox.Show(this, message, $"PowerShell: {operation} failed",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            pendingPowerShellOperations.Remove(selection);
        }
    }

    private async Task RunPowerShellScriptAsync(TreeSelection selection, PowerShellScriptDefinition script,
        IReadOnlyDictionary<string, object?>? parameters = null)
    {
        await RunPowerShellOperationAsync(selection, script.Name, async (connection, _) =>
        {
            PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, script, parameters);
            if (script.ShowsOutput)
            {
                string output = PowerShellServerOperations.FormatOutput(result);
                using PowerShellOutputDialog dialog = new(script.Name, string.IsNullOrWhiteSpace(output) ? "The command produced no output." : output);
                dialog.ShowDialog(this);
            }
        });
    }

    private PowerShellSessionState? FindPowerShellState(SessionNodeSelection selection) =>
        powerShellSessions.GetValueOrDefault(selection.Server)?.FirstOrDefault(item => item.Id == selection.Id);
}
