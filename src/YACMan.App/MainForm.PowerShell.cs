using YACMan.App.Connections;
using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;
using YACMan.PowerShell;

namespace YACMan.App;

public partial class MainForm
{
    private readonly Dictionary<TreeSelection, List<SimulatedPowerShellSession>> powerShellSessions = [];
    private readonly HashSet<TreeSelection> pendingPowerShellOperations = [];
    private readonly Label simulatedSessionView = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        BackColor = SystemColors.Control,
        Visible = false,
        AccessibleName = "Simulated PowerShell session"
    };
    private int nextPowerShellNumber;

    private sealed record SessionNodeSelection(TreeSelection Server, Guid PowerShellId);
    private sealed record SimulatedPowerShellSession(Guid Id, int Number);

    private void StartSimulatedPowerShell(TreeSelection server)
    {
        if (!powerShellSessions.TryGetValue(server, out List<SimulatedPowerShellSession>? sessions))
        {
            sessions = [];
            powerShellSessions.Add(server, sessions);
        }
        SimulatedPowerShellSession session = new(Guid.NewGuid(), ++nextPowerShellNumber);
        sessions.Add(session);
        if (FindEntryNode(server) is { } node)
        {
            SyncSessionNodes(server, node);
            node.Expand();
            TreeNode? child = node.Nodes.Cast<TreeNode>().FirstOrDefault(item => item.Tag is SessionNodeSelection selected && selected.PowerShellId == session.Id);
            if (child is not null)
            {
                connectionTree.SelectedNode = child;
                child.EnsureVisible();
            }
        }
    }

    private void DisconnectSimulatedPowerShell(SessionNodeSelection selection)
    {
        if (!powerShellSessions.TryGetValue(selection.Server, out List<SimulatedPowerShellSession>? sessions))
        {
            return;
        }
        sessions.RemoveAll(item => item.Id == selection.PowerShellId);
        if (sessions.Count == 0)
        {
            powerShellSessions.Remove(selection.Server);
        }
        if (FindEntryNode(selection.Server) is { } node)
        {
            connectionTree.SelectedNode = node;
            SyncSessionNodes(selection.Server, node);
            ShowSelectedSession();
        }
    }

    private void SyncSessionNodes(TreeSelection server, TreeNode node)
    {
        object? previous = connectionTree.SelectedNode?.Tag;
        bool selectedChild = node.TreeView == connectionTree && previous is SessionNodeSelection child && child.Server == server;
        List<SimulatedPowerShellSession> sessions = powerShellSessions.GetValueOrDefault(server) ?? [];
        List<(SessionNodeSelection Selection, string Text, string Icon)> desired = [];
        desired.AddRange(sessions.Select(item => (new SessionNodeSelection(server, item.Id), $"PowerShell {item.Number} (simulated)", TreeIcons.EntryKey(ConnectionType.Ssh, false))));
        bool same = node.Nodes.Count == desired.Count && node.Nodes.Cast<TreeNode>().Zip(desired)
            .All(pair => Equals(pair.First.Tag, pair.Second.Selection) && pair.First.Text == pair.Second.Text && pair.First.ImageKey == pair.Second.Icon);
        if (same)
        {
            return;
        }
        node.Nodes.Clear();
        foreach ((SessionNodeSelection selection, string text, string icon) in desired)
        {
            node.Nodes.Add(new TreeNode(text) { Tag = selection, ImageKey = icon, SelectedImageKey = icon });
        }
        if (selectedChild)
        {
            connectionTree.SelectedNode = node.Nodes.Cast<TreeNode>().FirstOrDefault(item => Equals(item.Tag, previous)) ?? node;
        }
    }

    private bool HasPendingPowerShellOperation(TreeSelection selection) => pendingPowerShellOperations.Contains(selection);

    private bool HasPowerShellOperationsInFile(Guid fileId) => pendingPowerShellOperations.Any(item => item.FileId == fileId);

    private Task ListPowerShellSessionsAsync(TreeSelection selection) =>
        RunPowerShellScriptAsync(selection, PowerShellServerOperations.ListSessions);

    private async Task RunPowerShellOperationAsync(TreeSelection selection, string operation, Func<PowerShellConnection, Task> action)
    {
        if (workspace is null || secrets is null || selection.EntryId is not { } entryId ||
            !pendingPowerShellOperations.Add(selection))
        {
            return;
        }
        try
        {
            PowerShellRemotingPlan plan = PowerShellRemotingPlan.Create(workspace.Workspace, selection.FileId, entryId);
            ConnectionCredentialsResolver resolver = new(secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace.Workspace, selection.FileId, entryId,
                PromptForSecretAsync);
            if (credentials is null)
            {
                return;
            }
            await using PowerShellConnection connection = await PowerShellConnection.ConnectAsync(plan, credentials);
            await action(connection);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"{GetServerName(selection)}: {ex.Message}", $"PowerShell: {operation} failed",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            pendingPowerShellOperations.Remove(selection);
        }
    }

    private string GetServerName(TreeSelection selection)
    {
        if (selection.EntryId is { } entryId && workspace is not null)
        {
            ConnectionDocument file = workspace.Workspace.Files.FirstOrDefault(item => item.Id == selection.FileId)
                ?? throw new KeyNotFoundException("The selected connection file is not open.");
            return file.FindEntry(entryId).Name;
        }
        return "server";
    }

    private async Task RunPowerShellScriptAsync(TreeSelection selection, PowerShellScriptDefinition script,
        IReadOnlyDictionary<string, object?>? parameters = null)
    {
        await RunPowerShellOperationAsync(selection, script.Name, async connection =>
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

    private void DisplaySelectedSession()
    {
        object? tag = connectionTree.SelectedNode?.Tag;
        SessionNodeSelection? child = tag as SessionNodeSelection;
        TreeSelection? server = tag as TreeSelection ?? child?.Server;
        SimulatedPowerShellSession? simulated = null;
        if (child is not null && powerShellSessions.TryGetValue(child.Server, out List<SimulatedPowerShellSession>? sessions))
        {
            simulated = sessions.FirstOrDefault(item => item.Id == child.PowerShellId);
        }
        if (simulated is not null)
        {
            sessionManager.ShowSelection(null);
            if (simulatedSessionView.Parent is null)
            {
                sessionPanel.Controls.Add(simulatedSessionView);
            }
            simulatedSessionView.Text = $"PowerShell {simulated.Number} (simulated)\n\nNo connection has been made. PowerShell remoting is not implemented yet.";
            simulatedSessionView.Visible = true;
            simulatedSessionView.BringToFront();
        }
        else
        {
            simulatedSessionView.Visible = false;
            sessionManager.ShowSelection(server);
        }
    }
}
