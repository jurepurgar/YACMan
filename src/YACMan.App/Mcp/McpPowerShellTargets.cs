using YACMan.App.Credentials;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.PowerShell;

namespace YACMan.App.Mcp;

internal sealed record McpWorkspaceState(ConnectionWorkspace Workspace, SecretStore Secrets, IReadOnlyList<string> AllowedTools)
{
    public McpToolTarget GetAllowedServer(Guid fileId, Guid serverId, string toolId)
    {
        if (!AllowedTools.Contains(toolId, StringComparer.Ordinal))
        {
            throw new UnauthorizedAccessException($"The MCP tool '{toolId}' is disabled globally.");
        }
        return McpToolAccess.GetAllowedServer(Workspace, fileId, serverId, toolId);
    }
}

internal sealed class McpPowerShellTargets(Func<CancellationToken, Task<McpWorkspaceState>> captureState,
    Func<SecretPrompt, CancellationToken, ValueTask<SecretValue?>> prompt, PowerShellCommandService commands) : IMcpPowerShellTargets
{
    public async Task<McpServerTarget> GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken cancellationToken) =>
        Authorize(await captureState(cancellationToken), fileId, serverId, toolId).Target;

    public async Task<PowerShellScriptResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpServerTarget approvedTarget,
        PowerShellScriptDefinition script, IReadOnlyDictionary<string, object?> parameters, CancellationToken cancellationToken)
    {
        TimeSpan operationTimeout = McpFileCopy.GetOperationTimeout(toolId);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(operationTimeout);
        try
        {
            McpWorkspaceState state = await captureState(timeout.Token);
            PowerShellRemotingPlan plan = AuthorizeApproved(state);
            ConnectionCredentialsResolver resolver = new(state.Secrets, ExternalCredentialSources.Bindings);
            using ResolvedCredentials credentials = await resolver.ResolveAsync(state.Workspace, fileId, serverId, prompt, timeout.Token)
                ?? throw new InvalidOperationException("The credential prompt was cancelled.");
            // Permissions are checked again because they can change while the command waits for a connection.
            return await commands.ExecuteAsync(plan, credentials, script, parameters,
                async token => AuthorizeApproved(await captureState(token)), timeout.Token,
                isolated: toolId == McpToolIds.RunCommand);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"The operation did not complete within {operationTimeout.TotalMinutes} minutes.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("The operation was cancelled because YACMan is closing.");
        }

        PowerShellRemotingPlan AuthorizeApproved(McpWorkspaceState state)
        {
            (McpServerTarget target, PowerShellRemotingPlan plan) = Authorize(state, fileId, serverId, toolId);
            return target == approvedTarget ? plan
                : throw new InvalidOperationException("The server changed after approval. Call the tool again.");
        }
    }

    // Also fails for unsupported servers before the user is asked for approval.
    private static (McpServerTarget Target, PowerShellRemotingPlan Plan) Authorize(McpWorkspaceState state,
        Guid fileId, Guid serverId, string toolId)
    {
        McpToolTarget allowed = state.GetAllowedServer(fileId, serverId, toolId);
        PowerShellRemotingPlan plan = PowerShellRemotingPlan.Create(state.Workspace, fileId, serverId);
        return (new(allowed.Server.Name, plan.Host, plan.Settings.Port, plan.Settings.UseHttps, plan.Settings.ConfigurationName), plan);
    }
}
