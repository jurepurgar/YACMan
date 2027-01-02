using System.Management.Automation.Runspaces;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using YACMan.PowerShell;
using YACMan.Ssh;

namespace YACMan.App.Tests;

public sealed class McpFileEditRoutingTests
{
    [Theory]
    [InlineData(ConnectionType.Rdp)]
    [InlineData(ConnectionType.Ssh)]
    public async Task EditRequiresApprovalBindsInputsAndUsesSelectedTransport(ConnectionType type)
    {
        string path = Path.Combine(Path.GetTempPath(), $"yacman-edit-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "first\r\nsetting=old\n", TestContext.Current.CancellationToken);
        try
        {
            using SecretStore secrets = new([]);
            Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid();
            ConnectionEntry entry = new(serverId, "Server", type, "example.test");
            ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])],
                new([new McpAccessSettings(true, [McpToolIds.EditFile])]));
            McpWorkspaceState state = new(new([file]), secrets, McpToolIds.All);
            McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.ApproveChanges));
            await using FakeTargets targets = new();
            McpPowerShellRunner powerShell = new(targets, approval);
            McpFileRunner files = new(_ => Task.FromResult(state), powerShell, targets, approval);
            await using McpServerService server = new(new McpConnectionTreeTool(_ => Task.FromResult(new McpConnectionTree([])), approval),
                new McpEventLogTools(powerShell), new McpFileTools(files), new McpCommandTools(_ => Task.FromResult(state), targets, null!, approval),
                (_, _) => Task.FromResult(true), isAvailable: true);
            await server.StartAsync(McpServerService.SelectFreePort());
            using HttpClient client = new();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await McpOAuthTestClient.GetTokenAsync(server, TestContext.Current.CancellationToken));
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
            client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2026-07-28");
            client.DefaultRequestHeaders.Add("Mcp-Method", "tools/call");
            client.DefaultRequestHeaders.Add("Mcp-Name", McpToolIds.EditFile);

            async Task<string> CallAsync(string? requestState = null, string replacement = "setting=new", string original = "setting=old", string? pathOverride = null)
            {
                object? responses = requestState is null ? null : new { approval = new { action = "accept" } };
                string body = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "tools/call",
                    @params = new
                    {
                        name = McpToolIds.EditFile,
                        arguments = new { fileId, serverId, path = pathOverride ?? path, oldText = original, newText = replacement },
                        requestState,
                        inputResponses = responses,
                        _meta = new Dictionary<string, object> { ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28", ["io.modelcontextprotocol/clientCapabilities"] = new { elicitation = new { form = new { } } } }
                    }
                });
                using StringContent request = new(body, Encoding.UTF8, "application/json");
                using HttpResponseMessage response = await client.PostAsync(server.Endpoint, request, TestContext.Current.CancellationToken);
                Assert.True(response.IsSuccessStatusCode);
                return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            }

            string pending = await CallAsync();
            string data = Assert.Single(pending.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal)));
            using JsonDocument pendingResponse = JsonDocument.Parse(data[5..]);
            Assert.Contains("setting=old", pending);
            Assert.Contains("setting=new", pending);
            if (type == ConnectionType.Ssh)
            {
                Assert.Contains("partial changes", pending);
            }
            Assert.Equal(0, targets.Executions);
            string requestState = pendingResponse.RootElement.GetProperty("result").GetProperty("requestState").GetString()!;
            Assert.Contains("changed while waiting for approval", await CallAsync(requestState, replacement: "different"));
            Assert.Contains("changed while waiting for approval", await CallAsync(requestState, original: "different"));
            Assert.Contains("changed while waiting for approval", await CallAsync(requestState, pathOverride: path + ".different"));
            targets.Host = "changed.example.test";
            Assert.Contains("changed while waiting for approval", await CallAsync(requestState));
            targets.Host = "example.test";
            Assert.Equal(0, targets.Executions);
            string result = await CallAsync(requestState);
            Assert.Contains("BytesWritten", result, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("isError\":true", result);
            Assert.Equal(1, targets.Executions);
            Assert.Equal("first\r\nsetting=new\n", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(ConnectionType.Rdp)]
    [InlineData(ConnectionType.Ssh)]
    public async Task ReadFileReturnsRequestedRangeAndHasMore(ConnectionType type)
    {
        string path = Path.Combine(Path.GetTempPath(), $"yacman-read-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "first\r\nsecond\nthird", TestContext.Current.CancellationToken);
        try
        {
            using SecretStore secrets = new([]);
            Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid();
            ConnectionEntry entry = new(serverId, "Server", type, "example.test");
            ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])],
                new([new McpAccessSettings(true, [McpToolIds.ReadFile])]));
            McpWorkspaceState state = new(new([file]), secrets, McpToolIds.ReadOnly);
            McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.NoApproval));
            await using FakeTargets targets = new();
            McpPowerShellRunner powerShell = new(targets, approval);
            McpFileRunner files = new(_ => Task.FromResult(state), powerShell, targets, approval);
            await using McpServerService server = new(new McpConnectionTreeTool(_ => Task.FromResult(new McpConnectionTree([])), approval),
                new McpEventLogTools(powerShell), new McpFileTools(files), new McpCommandTools(_ => Task.FromResult(state), targets, null!, approval),
                (_, _) => Task.FromResult(true), isAvailable: true);
            await server.StartAsync(McpServerService.SelectFreePort());
            using HttpClient client = new();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await McpOAuthTestClient.GetTokenAsync(server, TestContext.Current.CancellationToken));
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
            client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2026-07-28");
            client.DefaultRequestHeaders.Add("Mcp-Method", "tools/call");
            client.DefaultRequestHeaders.Add("Mcp-Name", McpToolIds.ReadFile);
            string body = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new
                {
                    name = McpToolIds.ReadFile,
                    arguments = new { fileId, serverId, path, startLine = 2, maxLines = 1 },
                    _meta = new Dictionary<string, object> { ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28", ["io.modelcontextprotocol/clientCapabilities"] = new { } }
                }
            });
            using StringContent request = new(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await client.PostAsync(server.Endpoint, request, TestContext.Current.CancellationToken);
            string payload = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {payload}");
            string data = Assert.Single(payload.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal)));
            using JsonDocument document = JsonDocument.Parse(data[5..]);
            JsonElement content = Assert.Single(document.RootElement.GetProperty("result").GetProperty("content").EnumerateArray());
            using JsonDocument resultDocument = JsonDocument.Parse(content.GetProperty("text").GetString()!);
            JsonElement result = resultDocument.RootElement;
            Assert.True(result.GetProperty("hasMore").GetBoolean());
            JsonElement line = Assert.Single(result.GetProperty("items").EnumerateArray());
            Assert.Equal(2, line.GetProperty("LineNumber").GetInt32());
            Assert.Equal("second", line.GetProperty("Text").GetString());
            Assert.Equal("\n", line.GetProperty("LineEnding").GetString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class FakeTargets : IMcpPowerShellTargets, IMcpSshFileTargets, IAsyncDisposable
    {
        private readonly PowerShellConnection connection;
        public int Executions { get; private set; }
        public string Host { get; set; } = "example.test";

        public FakeTargets()
        {
            Runspace runspace = RunspaceFactory.CreateRunspace();
            runspace.Open();
            connection = new(runspace);
        }

        Task<McpServerTarget> IMcpPowerShellTargets.GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken token) =>
            Task.FromResult(new McpServerTarget("Server", Host, 5985, false, "Microsoft.PowerShell"));

        Task<McpSshTarget> IMcpSshFileTargets.GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken token) =>
            Task.FromResult(new McpSshTarget("Server", Host, 22));

        public async Task<PowerShellScriptResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpServerTarget approvedTarget,
            PowerShellScriptDefinition script, IReadOnlyDictionary<string, object?> parameters, CancellationToken token)
        {
            Executions++;
            return await PowerShellScriptExecutor.ExecuteAsync(connection, script, parameters, token);
        }

        public async Task<SftpFileResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpSshTarget approvedTarget,
            SftpFileRequest request, CancellationToken token)
        {
            Executions++;
            if (request is SftpReadRequest read)
            {
                Assert.Equal(2, read.StartLine);
                Assert.Equal(2, read.Limit);
                Assert.True(read.ProbeLast);
                return new([
                    new Dictionary<string, object?> { ["LineNumber"] = 2, ["Text"] = "second", ["LineEnding"] = "\n", ["Truncated"] = false },
                    new Dictionary<string, object?> { ["LineNumber"] = 3 }
                ]);
            }
            SftpEditRequest edit = Assert.IsType<SftpEditRequest>(request);
            byte[] original = await File.ReadAllBytesAsync(edit.Path, token);
            byte[] changed = McpTextFile.Decode(original).Replace(edit.OldText, edit.NewText);
            await File.WriteAllBytesAsync(edit.Path, changed, token);
            return new([new Dictionary<string, object?> { ["BytesWritten"] = changed.Length }]);
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
