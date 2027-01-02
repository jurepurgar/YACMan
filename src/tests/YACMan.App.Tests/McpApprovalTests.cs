using ModelContextProtocol.Server;
using System.Net.Http.Headers;
using System.Text;
using Xunit;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.Storage;

namespace YACMan.App.Tests;

public sealed class McpApprovalTests
{
    [Theory]
    [InlineData(McpApprovalMode.ApproveEveryCall, "read_file", true, true)]
    [InlineData(McpApprovalMode.ApproveChanges, "read_file", true, false)]
    [InlineData(McpApprovalMode.ApproveChanges, "edit_file", false, true)]
    [InlineData(McpApprovalMode.ApproveCommandsAndScripts, "edit_file", false, false)]
    [InlineData(McpApprovalMode.ApproveChanges, "copy_file_from_server", false, true)]
    [InlineData(McpApprovalMode.ApproveChanges, "copy_file_to_server", false, true)]
    [InlineData(McpApprovalMode.ApproveChanges, "unknown", null, true)]
    [InlineData(McpApprovalMode.ApproveCommandsAndScripts, "copy_file_from_server", false, false)]
    [InlineData(McpApprovalMode.ApproveCommandsAndScripts, "copy_file_to_server", false, false)]
    [InlineData(McpApprovalMode.ApproveCommandsAndScripts, "run_command", false, true)]
    [InlineData(McpApprovalMode.ApproveCommandsAndScripts, "custom_script", true, false)]
    [InlineData(McpApprovalMode.ApproveCommandsAndScripts, "unknown", null, false)]
    [InlineData(McpApprovalMode.NoApproval, "run_command", false, false)]
    public void ModesUseHintsAndExplicitCommandClassification(McpApprovalMode mode, string name, bool? readOnly, bool expected)
    {
        Assert.Equal(expected, McpApproval.RequiresApproval(mode, name, readOnly));
    }

    [Theory]
    [InlineData(nameof(McpFileTools.ListFilesAsync), true)]
    [InlineData(nameof(McpFileTools.ReadFileAsync), true)]
    [InlineData(nameof(McpFileTools.EditFileAsync), false)]
    [InlineData(nameof(McpFileTools.CopyFileFromServerAsync), false)]
    [InlineData(nameof(McpFileTools.CopyFileToServerAsync), false)]
    public void FileToolHintsMatchTheirApprovalBehavior(string method, bool readOnly)
    {
        McpServerTool tool = McpServerTool.Create(typeof(McpFileTools).GetMethod(method)!, new McpFileTools(null!));
        Assert.Equal(readOnly, tool.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.Equal(!readOnly, McpApproval.RequiresApproval(McpApprovalMode.ApproveChanges,
            tool.ProtocolTool.Name, tool.ProtocolTool.Annotations?.ReadOnlyHint));
    }

    [Fact]
    public void CommandToolRequiresApprovalInChangeAndCommandModes()
    {
        McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.NoApproval));
        McpServerTool tool = McpServerTool.Create(typeof(McpCommandTools).GetMethod(nameof(McpCommandTools.RunCommandAsync))!,
            new McpCommandTools(null!, null!, null!, approval));
        Assert.Equal(McpToolIds.RunCommand, tool.ProtocolTool.Name);
        Assert.False(tool.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(McpApproval.RequiresApproval(McpApprovalMode.ApproveChanges, tool.ProtocolTool.Name, tool.ProtocolTool.Annotations?.ReadOnlyHint));
        Assert.True(McpApproval.RequiresApproval(McpApprovalMode.ApproveCommandsAndScripts, tool.ProtocolTool.Name, tool.ProtocolTool.Annotations?.ReadOnlyHint));
    }

    [Theory]
    [InlineData(nameof(McpEventLogTools.ListEventLogsAsync))]
    [InlineData(nameof(McpEventLogTools.ReadEventLogAsync))]
    public void EventLogToolHintsAreReadOnly(string method)
    {
        McpServerTool tool = McpServerTool.Create(typeof(McpEventLogTools).GetMethod(method)!, new McpEventLogTools(null!));
        Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.False(McpApproval.RequiresApproval(McpApprovalMode.ApproveChanges,
            tool.ProtocolTool.Name, tool.ProtocolTool.Annotations?.ReadOnlyHint));
    }

    [Fact]
    public async Task ReadOnlyTreeCallUsesActualToolHintAndLivePolicy()
    {
        McpApprovalMode mode = McpApprovalMode.ApproveChanges;
        int captures = 0;
        McpApproval approval = new(_ => Task.FromResult(mode));
        McpConnectionTreeTool tree = new(_ =>
        {
            captures++;
            return Task.FromResult(new McpConnectionTree([]));
        }, approval);
        McpPowerShellRunner powerShell = new(null!, approval);
        McpFileRunner files = new(null!, powerShell, null!, approval);
        await using McpServerService server = new(tree, new McpEventLogTools(powerShell), new McpFileTools(files),
            new McpCommandTools(null!, null!, null!, approval), (_, _) => Task.FromResult(true), isAvailable: true);
        await server.StartAsync(McpServerService.SelectFreePort());
        using HttpClient client = new();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            await McpOAuthTestClient.GetTokenAsync(server, TestContext.Current.CancellationToken));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2026-07-28");
        client.DefaultRequestHeaders.Add("Mcp-Method", "tools/call");
        client.DefaultRequestHeaders.Add("Mcp-Name", "read_connection_tree");

        async Task<string> CallAsync()
        {
            using StringContent content = new("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"read_connection_tree\",\"arguments\":{},\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{}}}}", Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await client.PostAsync(server.Endpoint, content, TestContext.Current.CancellationToken);
            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {body}");
            return body;
        }

        string allowed = await CallAsync();
        Assert.Contains("files", allowed, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, captures);

        mode = McpApprovalMode.ApproveEveryCall;
        string rejected = await CallAsync();
        Assert.Contains("elicitation", rejected, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, captures);

        mode = McpApprovalMode.NoApproval;
        string allowedAgain = await CallAsync();
        Assert.Contains("files", allowedAgain, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, captures);
    }
}
