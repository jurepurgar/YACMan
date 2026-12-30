using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Text.Json;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.PowerShell;
using YACMan.Ssh;

namespace YACMan.App.Mcp;

internal sealed record McpSshTarget(string Name, string Host, int Port);

internal interface IMcpSshFileTargets
{
    Task<McpSshTarget> GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken cancellationToken);
    Task<SftpFileResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpSshTarget approvedTarget,
        SftpFileRequest request, CancellationToken cancellationToken);
}

internal sealed class McpFileRunner(Func<CancellationToken, Task<McpWorkspaceState>> captureState,
    McpPowerShellRunner powerShell, IMcpSshFileTargets ssh)
{
    public async Task<McpPowerShellResult> RunAsync(RequestContext<CallToolRequestParams> context, string toolId,
        Guid fileId, Guid serverId, PowerShellScriptDefinition script, SftpFileRequest request,
        IReadOnlyDictionary<string, object?> parameters, int maxItems, CancellationToken cancellationToken)
    {
        try
        {
            McpWorkspaceState state = await captureState(cancellationToken);
            McpToolTarget allowed = McpToolAccess.GetAllowedServer(state.Workspace, fileId, serverId, toolId);
            if (allowed.Server.ConnectionType == ConnectionType.Rdp)
            {
                Dictionary<string, object?> scriptParameters = parameters
                    .Where(parameter => parameter.Key != "Operation")
                    .ToDictionary(parameter => parameter.Key, parameter => parameter.Value);
                return await powerShell.RunAsync(context, toolId, fileId, serverId, script, scriptParameters, maxItems, cancellationToken);
            }
            if (allowed.Server.ConnectionType == ConnectionType.Ssh)
            {
                McpSshTarget target = await ssh.GetTargetAsync(fileId, serverId, toolId, cancellationToken);
                string inputs = JsonSerializer.Serialize(parameters);
                McpApproval.Require(context, $"Allow '{toolId}' on '{target.Name}' ({target.Host}:{target.Port})?\nFile ID: {fileId}\nServer ID: {serverId}\nInputs: {inputs}\nMaximum results: {maxItems}");
                SftpFileResult result = await ssh.ExecuteAsync(fileId, serverId, toolId, target, request, cancellationToken);
                return new([.. result.Items.Take(maxItems)], result.Items.Count > maxItems, []);
            }
            throw new NotSupportedException("This connection type does not support remote file access.");
        }
        catch (Exception ex) when (ex is not (McpException or InputRequiredException or OperationCanceledException))
        {
            throw new McpException(ex.Message, ex);
        }
    }
}
