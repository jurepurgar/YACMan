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
internal sealed record McpTextEditResult(string Path, int BytesWritten);

internal interface IMcpSshFileTargets
{
    Task<McpSshTarget> GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken cancellationToken);
    Task<SftpFileResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpSshTarget approvedTarget,
        SftpFileRequest request, CancellationToken cancellationToken);
}

internal sealed class McpFileRunner(Func<CancellationToken, Task<McpWorkspaceState>> captureState,
    McpPowerShellRunner powerShell, IMcpSshFileTargets ssh, McpApproval approval)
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
                await approval.RequireAsync(context, $"Allow '{toolId}' on '{target.Name}' ({target.Host}:{target.Port})?\nFile ID: {fileId}\nServer ID: {serverId}\nInputs: {inputs}\nMaximum results: {maxItems}", cancellationToken);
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

    public async Task<McpTextEditResult> EditTextAsync(RequestContext<CallToolRequestParams> context, Guid fileId, Guid serverId,
        string path, string oldText, string newText, CancellationToken cancellationToken)
    {
        try
        {
            McpWorkspaceState state = await captureState(cancellationToken);
            McpToolTarget allowed = McpToolAccess.GetAllowedServer(state.Workspace, fileId, serverId, McpToolIds.EditFile);
            if (allowed.Server.ConnectionType == ConnectionType.Rdp)
            {
                return await powerShell.EditTextAsync(context, fileId, serverId, path, oldText, newText, cancellationToken);
            }
            if (allowed.Server.ConnectionType == ConnectionType.Ssh)
            {
                McpSshTarget target = await ssh.GetTargetAsync(fileId, serverId, McpToolIds.EditFile, cancellationToken);
                string message = FormatEditApproval(target.Name, target.Host, target.Port, path, oldText, newText) +
                    "\nSSH writes in place; interruption may leave partial changes.";
                await approval.RequireAsync(context, message, cancellationToken, JsonSerializer.Serialize(new { fileId, serverId, target, path, oldText, newText }));
                SftpFileResult result = await ssh.ExecuteAsync(fileId, serverId, McpToolIds.EditFile, target,
                    new SftpEditRequest(path, oldText, newText), cancellationToken);
                return new(path, (int)result.Items.Single()["BytesWritten"]!);
            }
            throw new NotSupportedException("This connection type does not support remote file access.");
        }
        catch (Exception ex) when (ex is not (McpException or InputRequiredException or OperationCanceledException))
        {
            throw new McpException(ex.Message, ex);
        }
    }

    internal static string FormatEditApproval(string name, string host, int port, string path, string oldText, string newText) =>
        $"Edit {JsonSerializer.Serialize(path)} on '{name}' ({host}:{port})?\n\nReplace:\n{Tools.McpCommandTools.FormatCommandForApproval(oldText)}\n\nWith:\n{Tools.McpCommandTools.FormatCommandForApproval(newText)}";

    public async Task<McpFileCopyResult> CopyFromServerAsync(RequestContext<CallToolRequestParams> context, Guid fileId, Guid serverId,
        string path, string destinationPath, CancellationToken cancellationToken)
    {
        try
        {
            string destination = McpFileCopy.ValidateDestination(destinationPath);
            McpWorkspaceState state = await captureState(cancellationToken);
            McpToolTarget allowed = McpToolAccess.GetAllowedServer(state.Workspace, fileId, serverId, McpToolIds.CopyFileFromServer);
            if (allowed.Server.ConnectionType == ConnectionType.Rdp)
            {
                return await powerShell.CopyFromServerAsync(context, fileId, serverId, path, destination, cancellationToken);
            }
            if (allowed.Server.ConnectionType == ConnectionType.Ssh)
            {
                McpSshTarget target = await ssh.GetTargetAsync(fileId, serverId, McpToolIds.CopyFileFromServer, cancellationToken);
                await approval.RequireAsync(context, $"Allow '{McpToolIds.CopyFileFromServer}' on '{target.Name}' ({target.Host}:{target.Port})?\nFile ID: {fileId}\nServer ID: {serverId}\nRemote file: {JsonSerializer.Serialize(path)}\nLocal destination (replace if it exists): {JsonSerializer.Serialize(destination)}", cancellationToken);
                long size = await McpFileCopy.WriteAsync(destination, async (stream, token) =>
                {
                    await ssh.ExecuteAsync(fileId, serverId, McpToolIds.CopyFileFromServer, target, new SftpCopyRequest(path, stream), token);
                    if (await ssh.GetTargetAsync(fileId, serverId, McpToolIds.CopyFileFromServer, token) != target)
                    {
                        throw new InvalidOperationException("The server changed after approval. Call the tool again.");
                    }
                }, cancellationToken);
                return new(destination, size);
            }
            throw new NotSupportedException("This connection type does not support remote file access.");
        }
        catch (Exception ex) when (ex is not (McpException or InputRequiredException or OperationCanceledException))
        {
            throw new McpException(ex.Message, ex);
        }
    }

    public async Task<McpFileCopyResult> CopyToServerAsync(RequestContext<CallToolRequestParams> context, Guid fileId, Guid serverId,
        string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        try
        {
            string source = McpFileCopy.ValidateSource(sourcePath);
            McpWorkspaceState state = await captureState(cancellationToken);
            McpToolTarget allowed = McpToolAccess.GetAllowedServer(state.Workspace, fileId, serverId, McpToolIds.CopyFileToServer);
            if (allowed.Server.ConnectionType == ConnectionType.Rdp)
            {
                return await powerShell.CopyToServerAsync(context, fileId, serverId, source, destinationPath, cancellationToken);
            }
            if (allowed.Server.ConnectionType == ConnectionType.Ssh)
            {
                McpSshTarget target = await ssh.GetTargetAsync(fileId, serverId, McpToolIds.CopyFileToServer, cancellationToken);
                await approval.RequireAsync(context, $"Allow '{McpToolIds.CopyFileToServer}' on '{target.Name}' ({target.Host}:{target.Port})?\nFile ID: {fileId}\nServer ID: {serverId}\nLocal source: {JsonSerializer.Serialize(source)}\nRemote destination (replace if it exists): {JsonSerializer.Serialize(destinationPath)}", cancellationToken);
                await using FileStream stream = new(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
                await ssh.ExecuteAsync(fileId, serverId, McpToolIds.CopyFileToServer, target, new SftpUploadRequest(destinationPath, stream), cancellationToken);
                return new(destinationPath, stream.Position);
            }
            throw new NotSupportedException("This connection type does not support remote file access.");
        }
        catch (Exception ex) when (ex is not (McpException or InputRequiredException or OperationCanceledException))
        {
            throw new McpException(ex.Message, ex);
        }
    }
}
