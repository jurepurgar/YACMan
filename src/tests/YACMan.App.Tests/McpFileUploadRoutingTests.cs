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

public sealed class McpFileUploadRoutingTests
{
    [Theory]
    [InlineData(ConnectionType.Rdp)]
    [InlineData(ConnectionType.Ssh)]
    public async Task UploadRequiresApprovalAndRoutesToTheSelectedTransport(ConnectionType type)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"yacman-upload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string source = Path.Combine(directory, "source[1].bin");
        string destination = type == ConnectionType.Rdp ? Path.Combine(directory, "destination[1].bin") : "/remote/destination[1].bin";
        byte[] content = Enumerable.Range(0, 262145).Select(index => (byte)(index % 256)).ToArray();
        try
        {
            await File.WriteAllBytesAsync(source, content, TestContext.Current.CancellationToken);
            using SecretStore secrets = new([]);
            Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid();
            ConnectionEntry entry = new(serverId, "Server", type, "example.test");
            ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])],
                new([new McpAccessSettings(true, [McpToolIds.CopyFileToServer])]));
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
            client.DefaultRequestHeaders.Add("Mcp-Name", McpToolIds.CopyFileToServer);

            async Task<string> CallAsync(string? requestState = null, string? destinationOverride = null)
            {
                object? responses = requestState is null ? null : new { approval = new { action = "accept" } };
                string body = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "tools/call",
                    @params = new
                    {
                        name = McpToolIds.CopyFileToServer,
                        arguments = new { fileId, serverId, sourcePath = source, destinationPath = destinationOverride ?? destination },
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
            Assert.Contains("Local source", pending);
            Assert.Contains("Remote destination", pending);
            Assert.Equal(0, targets.Executions);
            string requestState = pendingResponse.RootElement.GetProperty("result").GetProperty("requestState").GetString()!;
            Assert.Contains("changed while waiting for approval", await CallAsync(requestState, destination + ".changed"));
            Assert.Equal(0, targets.Executions);
            string result = await CallAsync(requestState);
            Assert.Contains("262145", result);
            Assert.True(targets.Executions > 0);
            if (type == ConnectionType.Rdp)
            {
                Assert.Equal(content, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
            }
            else
            {
                Assert.Equal(destination, targets.RemotePath);
                Assert.Equal(content, targets.Uploaded);
            }
        }
        finally
        {
            File.Delete(source);
            if (type == ConnectionType.Rdp)
            {
                File.Delete(destination);
            }
            Directory.Delete(directory);
        }
    }

    private sealed class FakeTargets : IMcpPowerShellTargets, IMcpSshFileTargets, IAsyncDisposable
    {
        private readonly PowerShellConnection connection;
        public int Executions { get; private set; }
        public string? RemotePath { get; private set; }
        public byte[]? Uploaded { get; private set; }

        public FakeTargets()
        {
            Runspace runspace = RunspaceFactory.CreateRunspace();
            runspace.Open();
            connection = new(runspace);
        }

        Task<McpServerTarget> IMcpPowerShellTargets.GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken token) =>
            Task.FromResult(new McpServerTarget("Server", "example.test", 5985, false, "Microsoft.PowerShell"));

        Task<McpSshTarget> IMcpSshFileTargets.GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken token) =>
            Task.FromResult(new McpSshTarget("Server", "example.test", 22));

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
            SftpUploadRequest upload = Assert.IsType<SftpUploadRequest>(request);
            RemotePath = upload.Path;
            using MemoryStream data = new();
            await upload.Source.CopyToAsync(data, token);
            Uploaded = data.ToArray();
            return new([]);
        }

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
