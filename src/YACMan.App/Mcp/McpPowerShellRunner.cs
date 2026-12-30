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

    public async Task<McpFileCopyResult> CopyAsync(RequestContext<CallToolRequestParams> context, Guid fileId, Guid serverId,
        string path, string destination, CancellationToken cancellationToken)
    {
        const int chunkSize = 256 * 1024;
        McpServerTarget target = await targets.GetTargetAsync(fileId, serverId, McpToolIds.CopyFile, cancellationToken);
        await approval.RequireAsync(context, $"Allow '{McpToolIds.CopyFile}' on '{target.Name}' ({target.Host}:{target.Port}, HTTPS: {target.UseHttps}, configuration: {target.Configuration})?\nFile ID: {fileId}\nServer ID: {serverId}\nRemote file: {JsonSerializer.Serialize(path)}\nLocal destination (replace if it exists): {JsonSerializer.Serialize(destination)}", cancellationToken);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(McpFileCopy.Timeout);
        try
        {
            long size = await McpFileCopy.WriteAsync(destination, async (stream, token) =>
            {
                await CopyChunksAsync(stream, chunkSize, (offset, ct) => targets.ExecuteAsync(fileId, serverId, McpToolIds.CopyFile, target,
                    Tools.McpFileScripts.ReadChunk, new Dictionary<string, object?> { ["Path"] = path, ["Offset"] = offset, ["ChunkSize"] = chunkSize }, ct), token);
                if (await targets.GetTargetAsync(fileId, serverId, McpToolIds.CopyFile, token) != target)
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
