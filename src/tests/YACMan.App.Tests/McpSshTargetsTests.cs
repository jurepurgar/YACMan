using Xunit;
using YACMan.App.Mcp;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Ssh;

namespace YACMan.App.Tests;

public sealed class McpSshTargetsTests
{
    [Fact]
    public async Task GlobalRevocationBlocksExecutionAfterTargetApproval()
    {
        using SecretStore secrets = new([]);
        Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid();
        ConnectionEntry server = new(serverId, "Server", ConnectionType.Ssh, "localhost");
        ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [server])],
            new([new McpAccessSettings(true, [McpToolIds.RunCommand])]));
        McpWorkspaceState state = new(new([file]), secrets, McpToolIds.All);
        await using SshCommandService commands = new();
        McpSshTargets targets = new(_ => Task.FromResult(state), (_, _) => throw new InvalidOperationException("Unexpected credential prompt."),
            (_, _) => throw new InvalidOperationException("Unexpected host-key verification."),
            (_, _, _) => throw new InvalidOperationException("Unexpected host-key approval."), commands);
        CancellationToken token = TestContext.Current.CancellationToken;
        McpSshTarget target = await targets.GetTargetAsync(fileId, serverId, McpToolIds.RunCommand, token);
        state = state with { AllowedTools = McpToolIds.ReadOnly };
        UnauthorizedAccessException error = await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => targets.ExecuteCommandAsync(fileId, serverId, target, "echo no", token));
        Assert.Contains("disabled globally", error.Message);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => targets.GetTargetAsync(fileId, serverId, McpToolIds.RunCommand, token));
    }

    [Theory]
    [InlineData(false, McpToolIds.ReadFile)]
    [InlineData(true, McpToolIds.ReadFile)]
    [InlineData(false, McpToolIds.ListFiles)]
    [InlineData(true, McpToolIds.ListFiles)]
    [InlineData(false, McpToolIds.CopyFileFromServer)]
    [InlineData(true, McpToolIds.CopyFileFromServer)]
    [InlineData(false, McpToolIds.CopyFileToServer)]
    [InlineData(true, McpToolIds.CopyFileToServer)]
    [InlineData(false, McpToolIds.RunCommand)]
    [InlineData(true, McpToolIds.RunCommand)]
    public async Task PrivateKeyCredentialsReachSshService(bool hasPassphrase, string toolId)
    {
        using SecretStore secrets = new([]);
        Guid fileId = Guid.NewGuid(), serverId = Guid.NewGuid();
        string keyPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.key");
        SecretReference reference = new(Guid.NewGuid(), fileId);
        secrets.Add(new(reference, SecretKind.SshKeyFile, "Key", username: "user", privateKeyPath: keyPath, hasPassphrase: hasPassphrase));
        ConnectionEntry server = new(serverId, "Server", ConnectionType.Ssh, "localhost", new(credentials: new(null, reference)));
        ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [server])],
            new([new McpAccessSettings(true, [toolId])]));
        McpWorkspaceState state = new(new([file]), secrets, McpToolIds.All);
        int prompts = 0;
        await using SshCommandService commands = new();
        McpSshTargets targets = new(_ => Task.FromResult(state), (prompt, token) =>
        {
            prompts++;
            return ValueTask.FromResult<SecretValue?>(new SecretValue("passphrase"u8));
        }, (_, _) => throw new InvalidOperationException("Unexpected host-key verification."),
            (_, _, _) => throw new InvalidOperationException("Unexpected host-key approval."), commands);
        CancellationToken token = TestContext.Current.CancellationToken;
        McpSshTarget target = await targets.GetTargetAsync(fileId, serverId, toolId, token);
        using MemoryStream destination = new();
        SftpFileRequest request = toolId switch
        {
            McpToolIds.ReadFile => new SftpReadRequest("/file", 1, 1),
            McpToolIds.CopyFileFromServer => new SftpCopyRequest("/file", destination),
            McpToolIds.CopyFileToServer => new SftpUploadRequest("/file", destination),
            _ => new SftpListRequest("/", false, 0, 1)
        };

        FileNotFoundException error = await Assert.ThrowsAsync<FileNotFoundException>(() => toolId == McpToolIds.RunCommand
            ? targets.ExecuteCommandAsync(fileId, serverId, target, "echo test", token)
            : targets.ExecuteAsync(fileId, serverId, toolId, target, request, token));

        Assert.Equal(keyPath, error.FileName);
        Assert.Equal(hasPassphrase ? 1 : 0, prompts);
    }
}
