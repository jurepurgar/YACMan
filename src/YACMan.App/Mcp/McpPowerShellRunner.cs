using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Management.Automation;
using System.Text.Json;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.PowerShell;

namespace YACMan.App.Mcp;

internal sealed record McpServerTarget(string Name, string Host, int Port, bool UseHttps, string Configuration);

internal sealed record McpPowerShellResult(IReadOnlyList<IReadOnlyDictionary<string, object?>> Items, bool HasMore,
    IReadOnlyList<string> Warnings);

internal interface IMcpPowerShellTargets
{
    Task<McpServerTarget> GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken cancellationToken);

    Task<PowerShellScriptResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpServerTarget approvedTarget,
        PowerShellScriptDefinition script, IReadOnlyDictionary<string, object?> parameters, CancellationToken cancellationToken);
}

// Common flow for every PowerShell based tool: authorize, approve, execute and limit the results.
// Scripts receive a $Limit parameter and must not return more items than that.
internal sealed class McpPowerShellRunner(IMcpPowerShellTargets targets, McpApproval approval)
{
    public async Task<McpPowerShellResult> RunAsync(RequestContext<CallToolRequestParams> context, string toolId,
        Guid fileId, Guid serverId, PowerShellScriptDefinition script, IReadOnlyDictionary<string, object?> parameters,
        int maxItems, CancellationToken cancellationToken)
    {
        try
        {
            McpServerTarget target = await targets.GetTargetAsync(fileId, serverId, toolId, cancellationToken);
            string inputs = JsonSerializer.Serialize(parameters);
            await approval.RequireAsync(context, $"""
                Allow '{toolId}' on '{target.Name}' ({target.Host}:{target.Port}, HTTPS: {target.UseHttps}, configuration: {target.Configuration})?
                File ID: {fileId}
                Server ID: {serverId}
                Inputs: {inputs}
                Maximum results: {maxItems}
                """, cancellationToken);
            // One extra item is requested to detect that more are available.
            Dictionary<string, object?> arguments = new(parameters) { ["Limit"] = maxItems + 1 };
            PowerShellScriptResult result = await targets.ExecuteAsync(fileId, serverId, toolId, target, script, arguments, cancellationToken);
            return new(ToItems(result.Output.Take(maxItems)), result.Output.Count > maxItems,
                [.. result.Warnings.Select(warning => warning.Message)]);
        }
        catch (Exception ex) when (ex is not (McpException or InputRequiredException or OperationCanceledException))
        {
            // The SDK hides messages of other exception types from the client.
            throw new McpException(ex.Message, ex);
        }
    }

    public async Task<McpTextEditResult> EditTextAsync(RequestContext<CallToolRequestParams> context, Guid fileId, Guid serverId,
        string path, string oldText, string newText, CancellationToken cancellationToken)
    {
        const string toolId = McpToolIds.EditFile;
        McpServerTarget target = await targets.GetTargetAsync(fileId, serverId, toolId, cancellationToken);
        await approval.RequireAsync(context, McpFileRunner.FormatEditApproval(target.Name, target.Host, target.Port, path, oldText, newText),
            cancellationToken, JsonSerializer.Serialize(new { fileId, serverId, target, path, oldText, newText }));
        try
        {
            PowerShellScriptResult result = await targets.ExecuteAsync(fileId, serverId, toolId, target, Tools.McpFileScripts.Edit,
                new Dictionary<string, object?> { ["Path"] = path, ["OldText"] = oldText, ["NewText"] = newText }, cancellationToken);
            if (result.Output.Count != 1 || result.Output[0].BaseObject is not int count)
            {
                throw new InvalidOperationException("The remote server returned an invalid edit result.");
            }
            return new(path, count);
        }
        catch (Exception error)
        {
            throw new IOException($"{error.Message} If the operation was interrupted during replacement, the remote file's state may be uncertain.", error);
        }
    }

    public async Task<McpFileCopyResult> CopyFromServerAsync(RequestContext<CallToolRequestParams> context, Guid fileId, Guid serverId,
        string path, string destination, CancellationToken cancellationToken)
    {
        const int chunkSize = 256 * 1024;
        McpServerTarget target = await targets.GetTargetAsync(fileId, serverId, McpToolIds.CopyFileFromServer, cancellationToken);
        await approval.RequireAsync(context, $"Allow '{McpToolIds.CopyFileFromServer}' on '{target.Name}' ({target.Host}:{target.Port}, HTTPS: {target.UseHttps}, configuration: {target.Configuration})?\nFile ID: {fileId}\nServer ID: {serverId}\nRemote file: {JsonSerializer.Serialize(path)}\nLocal destination (replace if it exists): {JsonSerializer.Serialize(destination)}", cancellationToken);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(McpFileCopy.Timeout);
        try
        {
            long size = await McpFileCopy.WriteAsync(destination, async (stream, token) =>
            {
                await CopyChunksAsync(stream, chunkSize, (offset, ct) => targets.ExecuteAsync(fileId, serverId, McpToolIds.CopyFileFromServer, target,
                    Tools.McpFileScripts.ReadChunk, new Dictionary<string, object?> { ["Path"] = path, ["Offset"] = offset, ["ChunkSize"] = chunkSize }, ct), token);
                if (await targets.GetTargetAsync(fileId, serverId, McpToolIds.CopyFileFromServer, token) != target)
                {
                    throw new InvalidOperationException("The server changed after approval. Call the tool again.");
                }
            }, timeout.Token);
            return new(destination, size);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"The operation did not complete within {McpFileCopy.Timeout.TotalMinutes} minutes.");
        }
    }

    public async Task<McpFileCopyResult> CopyToServerAsync(RequestContext<CallToolRequestParams> context, Guid fileId, Guid serverId,
        string source, string destination, CancellationToken cancellationToken)
    {
        const string toolId = McpToolIds.CopyFileToServer;
        McpServerTarget target = await targets.GetTargetAsync(fileId, serverId, toolId, cancellationToken);
        await approval.RequireAsync(context, $"Allow '{toolId}' on '{target.Name}' ({target.Host}:{target.Port}, HTTPS: {target.UseHttps}, configuration: {target.Configuration})?\nFile ID: {fileId}\nServer ID: {serverId}\nLocal source: {JsonSerializer.Serialize(source)}\nRemote destination (replace if it exists): {JsonSerializer.Serialize(destination)}", cancellationToken);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(McpFileCopy.Timeout);
        string temporary = destination + $".yacman-{Guid.NewGuid():N}.tmp";
        Dictionary<string, object?> paths = new() { ["Path"] = destination, ["Temporary"] = temporary };
        bool created = false;
        bool stagingAttempted = false;
        bool committing = false;
        try
        {
            await using FileStream stream = new(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
            stagingAttempted = true;
            await targets.ExecuteAsync(fileId, serverId, toolId, target, Tools.McpFileScripts.CreateUpload, paths, timeout.Token);
            created = true;
            byte[] buffer = new byte[256 * 1024];
            long offset = 0;
            while (true)
            {
                int count = await stream.ReadAsync(buffer, timeout.Token);
                if (count == 0)
                {
                    break;
                }
                await targets.ExecuteAsync(fileId, serverId, toolId, target, Tools.McpFileScripts.WriteUploadChunk,
                    new Dictionary<string, object?> { ["Temporary"] = temporary, ["Offset"] = offset, ["Data"] = Convert.ToBase64String(buffer, 0, count) }, timeout.Token);
                offset += count;
            }
            timeout.Token.ThrowIfCancellationRequested();
            committing = true;
            await targets.ExecuteAsync(fileId, serverId, toolId, target, Tools.McpFileScripts.CommitUpload, paths, timeout.Token);
            created = false;
            return new(destination, offset);
        }
        catch (Exception error) when (created)
        {
            try
            {
                using CancellationTokenSource cleanupTimeout = new(TimeSpan.FromSeconds(10));
                await targets.ExecuteAsync(fileId, serverId, toolId, target, Tools.McpFileScripts.RemoveUpload,
                    new Dictionary<string, object?> { ["Temporary"] = temporary }, cleanupTimeout.Token);
            }
            catch (Exception cleanupError)
            {
                throw new IOException($"Upload failed and temporary remote file '{temporary}' could not be removed; the destination may have been replaced if the connection failed during commit.", new AggregateException(error, cleanupError));
            }
            if (committing)
            {
                throw new IOException("Upload failed during commit; the remote destination may have been replaced.", error);
            }
            if (error is OperationCanceledException && !cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw new TimeoutException($"The operation did not complete within {McpFileCopy.Timeout.TotalMinutes} minutes.", error);
            }
            throw;
        }
        catch (Exception error) when (stagingAttempted)
        {
            throw new IOException($"Upload staging failed; a temporary remote file may remain at '{temporary}'.", error);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException($"The operation did not complete within {McpFileCopy.Timeout.TotalMinutes} minutes.");
        }
    }

    internal static async Task CopyChunksAsync(Stream destination, int chunkSize,
        Func<long, CancellationToken, Task<PowerShellScriptResult>> readChunk, CancellationToken token)
    {
        long offset = 0;
        while (true)
        {
            PowerShellScriptResult result = await readChunk(offset, token);
            if (result.Output.Count != 1 || result.Output[0].BaseObject is not string encoded)
            {
                throw new InvalidOperationException("The remote server returned an invalid file chunk.");
            }
            byte[] bytes = Convert.FromBase64String(encoded);
            if (bytes.Length > chunkSize)
            {
                throw new InvalidOperationException("The remote server returned an oversized file chunk.");
            }
            await destination.WriteAsync(bytes, token);
            offset += bytes.Length;
            if (bytes.Length < chunkSize)
            {
                return;
            }
        }
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> ToItems(IEnumerable<PSObject> output) =>
        [.. output.Select(item => (IReadOnlyDictionary<string, object?>)item.Properties.ToDictionary(property => property.Name, property => property.Value is PSObject value ? value.BaseObject : property.Value))];
}
