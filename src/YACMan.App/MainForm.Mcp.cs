using YACMan.App.Connections;
using YACMan.App.Mcp;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.Storage;
using YACMan.Ssh;

namespace YACMan.App;

public partial class MainForm
{
    private readonly SemaphoreSlim mcpClientPrompt = new(1, 1);

    private async Task<bool> ApproveMcpClientAsync(McpAuthorizationRequest request, CancellationToken cancellationToken)
    {
        await mcpClientPrompt.WaitAsync(cancellationToken);
        try
        {
            return await InvokeAsync(() =>
            {
                if (workspace is null || shutdownInProgress)
                {
                    throw new InvalidOperationException("The workspace is unavailable.");
                }
                using McpClientApprovalDialog dialog = new(request, cancellationToken);
                Form owner = Application.OpenForms.Cast<Form>().LastOrDefault(form => form.Visible) ?? this;
                if (WindowState == FormWindowState.Minimized)
                {
                    // A dialog owned by a minimized window would stay hidden.
                    dialog.StartPosition = FormStartPosition.CenterScreen;
                    return dialog.ShowDialog() == DialogResult.OK;
                }
                return dialog.ShowDialog(owner) == DialogResult.OK;
            }, cancellationToken);
        }
        finally
        {
            mcpClientPrompt.Release();
        }
    }

    private Task<McpApprovalMode> CaptureMcpApprovalModeAsync(CancellationToken cancellationToken) =>
        InvokeAsync(() => workspace is null || shutdownInProgress
            ? throw new InvalidOperationException("The workspace is unavailable.")
            : workspace.McpApprovalMode, cancellationToken);

    private Task<McpWorkspaceState> CaptureMcpWorkspaceAsync(CancellationToken cancellationToken) =>
        InvokeAsync(() => workspace is null || secrets is null || shutdownInProgress
            ? throw new InvalidOperationException("The workspace is unavailable.")
            : new McpWorkspaceState(workspace.Workspace, secrets, workspace.McpAllowedTools), cancellationToken);

    private SshHostKeyDecision EvaluateMcpSshHostKey(Guid fileId, SshHostKey key) =>
        Invoke(() => workspace is null || shutdownInProgress
            ? throw new InvalidOperationException("The workspace is unavailable.")
            : workspace.EvaluateHostKey(fileId, key));

    private Task<bool> ApproveMcpSshHostKeyAsync(Guid fileId, SshHostKeyRejectedException rejected, CancellationToken token) =>
        InvokeAsync(() =>
        {
            if (workspace is null || shutdownInProgress)
            {
                throw new InvalidOperationException("The workspace is unavailable.");
            }
            token.ThrowIfCancellationRequested();
            SshHostKeyDecision decision = workspace.EvaluateHostKey(fileId, rejected.Presented);
            token.ThrowIfCancellationRequested();
            if (decision.Status == SshHostKeyStatus.Match)
            {
                return true;
            }
            using SshHostKeyDialog dialog = new(rejected.Presented, decision, token);
            DialogResult result = dialog.ShowDialog(this);
            token.ThrowIfCancellationRequested();
            if (result != DialogResult.OK || dialog.SelectedScope is not { } scope)
            {
                return false;
            }
            token.ThrowIfCancellationRequested();
            workspace.SaveHostKey(fileId, rejected.Presented, scope);
            return true;
        }, token);

    private Task<McpConnectionTree> CaptureMcpTreeAsync(CancellationToken cancellationToken) =>
        InvokeAsync(() =>
        {
            if (workspace is null || shutdownInProgress)
            {
                throw new InvalidOperationException("The workspace is unavailable.");
            }
            return McpConnectionTreeBuilder.Build(workspace.Workspace, (fileId, groupId, entryId) =>
            {
                TreeSelection selection = new(fileId, groupId, entryId);
                List<string> types = [];
                if (sessionManager.IsConnected(selection))
                {
                    types.Add(sessionManager.HasRdpSession(selection) ? "Rdp" : "Ssh");
                }
                if (sshChildSessions.GetValueOrDefault(selection)?.Any(state => state.Manager.IsConnected(selection) && !state.Removing) == true && !types.Contains("Ssh"))
                {
                    types.Add("Ssh");
                }
                if (powerShellSessions.GetValueOrDefault(selection)?.Any(state => state.Connected && !state.CleanupPending) == true)
                {
                    types.Add("PowerShell");
                }
                return new(types.Count > 0, types);
            });
        }, cancellationToken);
}
