using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using YACMan.Core.ConnectionSettings.Mcp;

namespace YACMan.App.Mcp.Tools;

internal sealed class McpConnectionTreeTool(Func<CancellationToken, Task<McpConnectionTree>> captureTree, McpApproval approval)
{
    [McpServerTool(Name = "read_connection_tree", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read the MCP-visible YACMan connection tree and active session types. Visible descendants may include their hidden ancestor names.")]
    public async Task<McpConnectionTree> ReadConnectionTreeAsync(RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken)
    {
        await approval.RequireAsync(context, "Allow the client to read the MCP-visible YACMan connection tree?", cancellationToken);
        return await captureTree(cancellationToken);
    }
}
