using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Ssh;

namespace YACMan.App.Mcp;

internal interface IMcpSshCommandTargets
{
    Task<McpSshTarget> GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken cancellationToken);
    Task<SshCommandResult> ExecuteCommandAsync(Guid fileId, Guid serverId, McpSshTarget approvedTarget,
        string command, CancellationToken cancellationToken);
}

internal sealed class McpSshTargets(Func<CancellationToken, Task<McpWorkspaceState>> captureState,
    Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt,
    Func<Guid, SshHostKey, SshHostKeyDecision> verifyHostKey,
    Func<Guid, SshHostKeyRejectedException, CancellationToken, Task<bool>> approveHostKey,
    SshCommandService commands) : IMcpSshFileTargets, IMcpSshCommandTargets
{
    private readonly SemaphoreSlim hostKeyPrompt = new(1, 1);

    public async Task<McpSshTarget> GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken cancellationToken) =>
        Authorize(await captureState(cancellationToken), fileId, serverId, toolId).Target;

    public Task<SftpFileResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpSshTarget approvedTarget,
        SftpFileRequest request, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(fileId, serverId, toolId, approvedTarget,
            (plan, credentials, verify, before, token) => commands.ExecuteFileAsync(plan, credentials, request, verify, before, token), cancellationToken);

    public Task<SshCommandResult> ExecuteCommandAsync(Guid fileId, Guid serverId, McpSshTarget approvedTarget,
        string command, CancellationToken cancellationToken) =>
        ExecuteCoreAsync(fileId, serverId, McpToolIds.RunCommand, approvedTarget,
            (plan, credentials, verify, before, token) => commands.ExecuteAsync(plan, credentials, command, verify, before, token), cancellationToken);

    private async Task<T> ExecuteCoreAsync<T>(Guid fileId, Guid serverId, string toolId, McpSshTarget approvedTarget,
        Func<SshConnectionPlan, ResolvedCredentials, Func<SshHostKey, SshHostKeyDecision>, Func<CancellationToken, Task>, CancellationToken, Task<T>> execute,
        CancellationToken cancellationToken)
    {
        TimeSpan operationTimeout = McpFileCopy.GetOperationTimeout(toolId);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(operationTimeout);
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

            async Task<T> RunAsync() => await execute(plan, credentials,
                key => verifyHostKey(fileId, key), async token => AuthorizeApproved(await captureState(token)), timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"The operation did not complete within {operationTimeout.TotalMinutes} minutes.");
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
