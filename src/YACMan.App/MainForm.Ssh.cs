using YACMan.App.Connections;
using YACMan.Core.ConnectionTree;

namespace YACMan.App;

public partial class MainForm
{
    private readonly Dictionary<TreeSelection, List<SshChildSessionState>> sshChildSessions = [];
    private int nextSshNumber;

    private sealed class SshChildSessionState(TreeSelection server, Guid id, int number, Panel panel, SessionManager manager)
    {
        public TreeSelection Server { get; set; } = server;
        public Guid Id { get; } = id;
        public int Number { get; } = number;
        public Panel Panel { get; } = panel;
        public SessionManager Manager { get; } = manager;
        public bool Connecting { get; set; } = true;
        public bool Removing { get; set; }
    }

    private async Task StartSshChildAsync(TreeSelection server, ResolvedCredentials? alternateCredentials = null)
    {
        if (workspace is null || secrets is null || server.EntryId is null)
        {
            return;
        }
        if (alternateCredentials is null && OfferRepairForMissingCredentials(server, includeGateway: false))
        {
            return;
        }

        Panel panel = new() { Dock = DockStyle.Fill, Visible = false };
        SessionManager manager = new(panel);
        SshChildSessionState state = new(server, Guid.NewGuid(), ++nextSshNumber, panel, manager);
        if (!sshChildSessions.TryGetValue(server, out List<SshChildSessionState>? sessions))
        {
            sessions = [];
            sshChildSessions.Add(server, sessions);
        }
        sessions.Add(state);
        manager.ConnectionChanged += _ => SyncSessionNodes(state.Server, FindEntryNode(state.Server));
        manager.SshCleanupCompleted += _ =>
        {
            if (!state.Connecting && !state.Removing && !manager.HasSession(state.Server) && !manager.HasError(state.Server))
            {
                RemoveSshChild(state);
            }
            else
            {
                SyncSessionNodes(state.Server, FindEntryNode(state.Server));
            }
        };
        manager.Message += SessionManager_Message;
        sessionPanel.Controls.Add(panel);
        SyncSessionNodes(server, FindEntryNode(server));
        SelectSessionNode(server, state.Id);
        manager.ShowSelection(server);
        try
        {
            await manager.ConnectAsync(server, $"{GetServerName(server)} - SSH {state.Number}", workspace, secrets, PromptForSecretAsync, alternateCredentials);
        }
        finally
        {
            state.Connecting = false;
            if (!manager.HasSession(state.Server) && !manager.HasError(state.Server))
            {
                RemoveSshChild(state);
            }
            else
            {
                SyncSessionNodes(state.Server, FindEntryNode(state.Server));
                ShowSelectedSession();
            }
        }
    }

    private async Task<bool> DisconnectSshChildAsync(SshChildSessionState state)
    {
        if (state.Connecting || state.Removing)
        {
            return false;
        }
        state.Removing = true;
        SyncSessionNodes(state.Server, FindEntryNode(state.Server));
        try
        {
            if (!await state.Manager.ShutdownSshAsync())
            {
                return false;
            }
            RemoveSshChild(state);
            return true;
        }
        finally
        {
            state.Removing = false;
            if (!state.Panel.IsDisposed)
            {
                SyncSessionNodes(state.Server, FindEntryNode(state.Server));
            }
        }
    }

    private void RemoveSshChild(SshChildSessionState state)
    {
        state.Panel.Dispose();
        if (sshChildSessions.TryGetValue(state.Server, out List<SshChildSessionState>? sessions))
        {
            sessions.Remove(state);
            if (sessions.Count == 0)
            {
                sshChildSessions.Remove(state.Server);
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

    private SshChildSessionState? FindSshChild(SessionNodeSelection selection) =>
        sshChildSessions.GetValueOrDefault(selection.Server)?.FirstOrDefault(item => item.Id == selection.Id);

    private bool HasPendingSshChildren() => sshChildSessions.Values.SelectMany(items => items)
        .Any(state => state.Connecting || state.Removing || state.Manager.HasPendingOperations || state.Manager.HasPendingCleanup);

    private async Task<bool> ShutdownSshChildrenAsync()
    {
        foreach (SshChildSessionState state in sshChildSessions.Values.SelectMany(items => items).ToArray())
        {
            if (!await DisconnectSshChildAsync(state))
            {
                return false;
            }
        }
        return true;
    }
}
