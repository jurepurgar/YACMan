using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Management.Automation;
using System.Text.Json;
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
internal sealed class McpPowerShellRunner(IMcpPowerShellTargets targets)
{
    public async Task<McpPowerShellResult> RunAsync(RequestContext<CallToolRequestParams> context, string toolId,
        Guid fileId, Guid serverId, PowerShellScriptDefinition script, IReadOnlyDictionary<string, object?> parameters,
        int maxItems, CancellationToken cancellationToken)
    {
        try
        {
            McpServerTarget target = await targets.GetTargetAsync(fileId, serverId, toolId, cancellationToken);
            string inputs = JsonSerializer.Serialize(parameters);
            McpApproval.Require(context, $"""
                Allow '{toolId}' on '{target.Name}' ({target.Host}:{target.Port}, HTTPS: {target.UseHttps}, configuration: {target.Configuration})?
                File ID: {fileId}
                Server ID: {serverId}
                Inputs: {inputs}
                Maximum results: {maxItems}
                """);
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

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> ToItems(IEnumerable<PSObject> output) =>
        [.. output.Select(item => (IReadOnlyDictionary<string, object?>)item.Properties.ToDictionary(property => property.Name, property => property.Value is PSObject value ? value.BaseObject : property.Value))];
}
