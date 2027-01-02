using ModelContextProtocol;
using System.Management.Automation;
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

public sealed class McpCommandTests
{
    private static async Task<PowerShellScriptResult> RunScriptAsync(string command)
    {
        Runspace runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        await using PowerShellConnection connection = new(runspace);
        return await PowerShellScriptExecutor.ExecuteAsync(connection, McpCommandTools.Script,
            new Dictionary<string, object?> { ["Command"] = command }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PowerShellReturnsOutputAndNonTerminatingErrors()
    {
        PowerShellScriptResult result = await RunScriptAsync("'hello'; Write-Error 'failure'; 'after'");
        PSObject item = Assert.Single(result.Output);
        string output = Assert.IsType<string>(item.Properties["Output"].Value);
        string errors = Assert.IsType<string>(item.Properties["Errors"].Value);
        Assert.Contains("hello", output);
        Assert.Contains("after", output);
        Assert.Contains("failure", errors);
        Assert.Equal(true, item.Properties["HadErrors"].Value);
    }

    [Fact]
    public async Task PowerShellReportsLastNativeExitCode()
    {
        PowerShellScriptResult result = await RunScriptAsync("cmd.exe /c exit 17");
        Assert.Equal(17, Assert.Single(result.Output).Properties["LastNativeExitCode"].Value);
    }

    [Fact]
    public async Task PowerShellAcceptsOutputAtTheLimit()
    {
        PowerShellScriptResult result = await RunScriptAsync("'x' * (1048576 - [Environment]::NewLine.Length)");
        Assert.Equal(1048576, Assert.IsType<string>(Assert.Single(result.Output).Properties["Output"].Value).Length);
    }

    [Fact]
    public async Task PowerShellFailsRatherThanReturningExcessOutput()
    {
        Exception error = await Assert.ThrowsAnyAsync<Exception>(() => RunScriptAsync("'x' * 1048577"));
        Assert.Contains("1048576-character limit", error.Message);
    }

    [Theory]
    [InlineData("Get-Item 'C:\\logs\\*.txt' | Where-Object { $_.Name -match '<test>' }")]
    [InlineData("echo `name`\necho 'test'")]
    [InlineData("before\n```\nafter")]
    [InlineData("before\n``````\nafter\n")]
    public void ApprovalShowsLiteralCommandInsideSafeFence(string command)
    {
        string formatted = McpCommandTools.FormatCommandForApproval(command);
        int firstNewline = formatted.IndexOf('\n');
        string fence = formatted[..firstNewline];
        Assert.True(fence.Length >= 3);
        Assert.All(fence, character => Assert.Equal('`', character));
        Assert.DoesNotContain(fence, command);
        Assert.Equal($"{fence}\n{command}\n{fence}", formatted);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid\0command")]
    public async Task InvalidCommandsAreRejectedBeforeWorkspaceAccess(string command)
    {
        McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.NoApproval));
        McpCommandTools tools = new(_ => throw new InvalidOperationException("Unexpected workspace access"), null!, null!, approval);
        await Assert.ThrowsAsync<McpException>(() => tools.RunCommandAsync(null!, Guid.NewGuid(), Guid.NewGuid(), command, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeniedCommandDoesNotReachTransport()
    {
        using SecretStore secrets = new([]);
        Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid();
        ConnectionEntry server = new(serverId, "Server", ConnectionType.Ssh, "localhost");
        ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [server])],
            new([new McpAccessSettings(true, [McpToolIds.ReadFile])]));
        McpWorkspaceState state = new(new([file]), secrets, McpToolIds.All);
        McpApproval approval = new(_ => Task.FromResult(McpApprovalMode.NoApproval));
        McpCommandTools tools = new(_ => Task.FromResult(state), null!, null!, approval);
        McpException error = await Assert.ThrowsAsync<McpException>(() => tools.RunCommandAsync(null!, fileId, serverId, "echo no", TestContext.Current.CancellationToken));
        Assert.Contains("not allowed", error.Message);
    }

    [Theory]
    [InlineData(ConnectionType.Rdp)]
    [InlineData(ConnectionType.Ssh)]
    public async Task HttpToolRoutesExactCommandAndEnforcesApproval(ConnectionType type)
    {
        using SecretStore secrets = new([]);
        Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid(), otherFileId = Guid.NewGuid(), otherServerId = Guid.NewGuid();
        ConnectionEntry entry = new(serverId, "Server", type, "example.test");
        ConnectionEntry otherEntry = new(otherServerId, "Server", type, "example.test");
        ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry, otherEntry])],
            new([new McpAccessSettings(true, [McpToolIds.RunCommand])]));
        ConnectionDocument otherFile = new(otherFileId, "Other file", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])],
            new([new McpAccessSettings(true, [McpToolIds.RunCommand])]));
        McpWorkspaceState state = new(new([file, otherFile]), secrets, McpToolIds.All);
        McpApprovalMode mode = McpApprovalMode.ApproveChanges;
        McpApproval approval = new(_ => Task.FromResult(mode));
        FakeTargets targets = new();
        McpPowerShellRunner powerShell = new(targets, approval);
        McpFileRunner files = new(null!, powerShell, null!, approval);
        McpCommandTools tool = new(_ => Task.FromResult(state), targets, targets, approval);
        await using McpServerService server = new(new McpConnectionTreeTool(_ => Task.FromResult(new McpConnectionTree([])), approval),
            new McpEventLogTools(powerShell), new McpFileTools(files), tool, (_, _) => Task.FromResult(true), isAvailable: true);
        await server.StartAsync(McpServerService.SelectFreePort());
        using HttpClient client = new();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await McpOAuthTestClient.GetTokenAsync(server, TestContext.Current.CancellationToken));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        client.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2026-07-28");
        client.DefaultRequestHeaders.Add("Mcp-Method", "tools/call");
        client.DefaultRequestHeaders.Add("Mcp-Name", McpToolIds.RunCommand);
        const string command = "echo 'C:\\logs\\*.txt' | Where-Object { $_ -match '<test>' }";
        async Task<string> CallAsync(bool supportsElicitation = false, string? requestState = null, string? commandOverride = null,
            Guid? fileOverride = null, Guid? serverOverride = null)
        {
            object capabilities = supportsElicitation ? new { elicitation = new { form = new { } } } : new { };
            object? responses = requestState is null ? null : new { approval = new { action = "accept" } };
            string body = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new
                {
                    name = McpToolIds.RunCommand,
                    arguments = new { fileId = fileOverride ?? fileId, serverId = serverOverride ?? serverId, command = commandOverride ?? command },
                    requestState,
                    inputResponses = responses,
                    _meta = new Dictionary<string, object> { ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28", ["io.modelcontextprotocol/clientCapabilities"] = capabilities }
                }
            });
            using StringContent content = new(body, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await client.PostAsync(server.Endpoint, content, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode);
            return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }

        Assert.Contains("elicitation", await CallAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Null(targets.Command);
        string pending = await CallAsync(supportsElicitation: true);
        string data = Assert.Single(pending.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal)));
        using JsonDocument pendingResponse = JsonDocument.Parse(data[5..]);
        string transport = type == ConnectionType.Rdp ? "PowerShell" : "SSH";
        int port = type == ConnectionType.Rdp ? 5985 : 22;
        string expectedMessage = $"Run this {transport} command on 'Server' (example.test:{port})?\n\n```\n{command}\n```";
        Assert.True(ContainsString(pendingResponse.RootElement, expectedMessage), pending);
        Assert.False(ContainsString(pendingResponse.RootElement, "File ID:"));
        Assert.False(ContainsString(pendingResponse.RootElement, "Server ID:"));
        Assert.False(ContainsString(pendingResponse.RootElement, "Microsoft.PowerShell"));
        Assert.Null(targets.Command);
        string requestState = pendingResponse.RootElement.GetProperty("result").GetProperty("requestState").GetString()!;
        string changedCommand = await CallAsync(supportsElicitation: true, requestState: requestState, commandOverride: command + " changed");
        Assert.Contains("changed while waiting for approval", changedCommand);
        Assert.Null(targets.Command);
        string changedFile = await CallAsync(supportsElicitation: true, requestState: requestState, fileOverride: otherFileId);
        Assert.Contains("changed while waiting for approval", changedFile);
        Assert.Null(targets.Command);
        string changedServer = await CallAsync(supportsElicitation: true, requestState: requestState, serverOverride: otherServerId);
        Assert.Contains("changed while waiting for approval", changedServer);
        Assert.Null(targets.Command);
        if (type == ConnectionType.Rdp)
        {
            targets.Configuration = "Changed.Configuration";
            string changedTarget = await CallAsync(supportsElicitation: true, requestState: requestState);
            Assert.Contains("changed while waiting for approval", changedTarget);
            Assert.Null(targets.Command);
            targets.Configuration = "Microsoft.PowerShell";
        }
        string approved = await CallAsync(supportsElicitation: true, requestState: requestState);
        Assert.Contains("result text", approved);
        Assert.Equal(command, targets.Command);
        mode = McpApprovalMode.NoApproval;
        string result = await CallAsync();
        Assert.Equal(command, targets.Command);
        Assert.Contains(type == ConnectionType.Rdp ? "PowerShell" : "SSH", result);
        Assert.Contains("result text", result);
        if (type == ConnectionType.Ssh)
        {
            Assert.Contains("17", result);
        }
    }

    private static bool ContainsString(JsonElement element, string expected) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString()?.Contains(expected, StringComparison.Ordinal) == true,
        JsonValueKind.Object => element.EnumerateObject().Any(property => ContainsString(property.Value, expected)),
        JsonValueKind.Array => element.EnumerateArray().Any(item => ContainsString(item, expected)),
        _ => false
    };

    private sealed class FakeTargets : IMcpPowerShellTargets, IMcpSshCommandTargets
    {
        public string? Command { get; private set; }
        public string Configuration { get; set; } = "Microsoft.PowerShell";
        Task<McpServerTarget> IMcpPowerShellTargets.GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken token) =>
            Task.FromResult(new McpServerTarget("Server", "example.test", 5985, false, Configuration));
        Task<McpSshTarget> IMcpSshCommandTargets.GetTargetAsync(Guid fileId, Guid serverId, string toolId, CancellationToken token) =>
            Task.FromResult(new McpSshTarget("Server", "example.test", 22));
        public Task<PowerShellScriptResult> ExecuteAsync(Guid fileId, Guid serverId, string toolId, McpServerTarget approvedTarget,
            PowerShellScriptDefinition script, IReadOnlyDictionary<string, object?> parameters, CancellationToken token)
        {
            Command = (string)parameters["Command"]!;
            PSObject output = new();
            output.Properties.Add(new PSNoteProperty("Output", "result text"));
            output.Properties.Add(new PSNoteProperty("Errors", ""));
            output.Properties.Add(new PSNoteProperty("HadErrors", false));
            output.Properties.Add(new PSNoteProperty("LastNativeExitCode", null));
            return Task.FromResult(new PowerShellScriptResult(script, [output], [], [], [], []));
        }
        public Task<SshCommandResult> ExecuteCommandAsync(Guid fileId, Guid serverId, McpSshTarget approvedTarget, string command, CancellationToken token)
        {
            Command = command;
            return Task.FromResult(new SshCommandResult("result text", "", 17, null));
        }
    }
}
