using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Ssh;

namespace YACMan.App.Mcp;

internal sealed class McpSshTargets(Func<CancellationToken, Task<McpWorkspaceState>> captureState,
    Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt,
    Func<Guid, SshHostKey, SshHostKeyDecision> verifyHostKey,
    Func<Guid, SshHostKeyRejectedException, CancellationToken, Task<bool>> approveHostKey,
    SshCommandService commands) : IMcpSshFileTargets
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(2);
    private readonly SemaphoreSlim hostKeyPrompt = new(1, 1);

    public async Task<McpSshTarget> GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken cancellationToken) =>
        Authorize(await captureState(cancellationToken), fileId, serverId, toolId).Target;

    public async Task<SftpFileResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpSshTarget approvedTarget,
        SftpFileRequest request, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(OperationTimeout);
        try
        {
            McpWorkspaceState state = await captureState(timeout.Token);
            SshConnectionPlan plan = AuthorizeApproved(state);
            ConnectionCredentialsResolver resolver = new(state.Secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials credentials = await resolver.ResolveAsync(state.Workspace, fileId, serverId, prompt, timeout.Token, allowSshPrivateKey: true)
                ?? throw new InvalidOperationException("The credential prompt was cancelled.");
            try
            {
                return await RunAsync();
            }
            catch (SshHostKeyRejectedException rejected)
            {
                await hostKeyPrompt.WaitAsync(timeout.Token);
                try
                {
                    AuthorizeApproved(await captureState(timeout.Token));
                    if (!await approveHostKey(fileId, rejected, timeout.Token))
                    {
                        throw new InvalidOperationException("The SSH host key was not accepted.");
                    }
                }
                finally
                {
                    hostKeyPrompt.Release();
                }
                // The rejected connection did not execute a command. Recheck policy before reconnecting.
                AuthorizeApproved(await captureState(timeout.Token));
                return await RunAsync();
            }

            async Task<SftpFileResult> RunAsync() => await commands.ExecuteFileAsync(plan, credentials, request,
                key => verifyHostKey(fileId, key), async token => AuthorizeApproved(await captureState(token)), timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"The operation did not complete within {OperationTimeout.TotalMinutes} minutes.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("The operation was cancelled because YACMan is closing.");
        }

        SshConnectionPlan AuthorizeApproved(McpWorkspaceState current)
        {
            (McpSshTarget target, SshConnectionPlan plan) = Authorize(current, fileId, serverId, toolId);
            return target == approvedTarget ? plan
                : throw new InvalidOperationException("The server changed after approval. Call the tool again.");
        }
    }

    private static (McpSshTarget Target, SshConnectionPlan Plan) Authorize(McpWorkspaceState state,
        Guid fileId, Guid serverId, string toolId)
    {
        McpToolTarget allowed = McpToolAccess.GetAllowedServer(state.Workspace, fileId, serverId, toolId);
        SshConnectionPlan plan = SshConnectionPlan.Create(state.Workspace, fileId, serverId);
        return (new(allowed.Server.Name, plan.Host, plan.Connection.Port), plan);
    }
}
