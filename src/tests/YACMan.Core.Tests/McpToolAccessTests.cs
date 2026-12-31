using Xunit;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;

namespace YACMan.Core.Tests;

public sealed class McpToolAccessTests
{
    [Fact]
    public void AllowedVisibleServerIsReturnedWithItsGroup()
    {
        (ConnectionWorkspace workspace, Guid fileId, ConnectionGroup group, ConnectionEntry server) =
            Create(new McpAccessSettings(true, [McpToolIds.ReadEventLog]));

        McpToolTarget target = McpToolAccess.GetAllowedServer(workspace, fileId, server.Id, McpToolIds.ReadEventLog);

        Assert.Equal(group.Id, target.GroupId);
        Assert.Same(server, target.Server);
    }

    [Theory]
    [InlineData(false, McpToolIds.ReadEventLog)]
    [InlineData(true, McpToolIds.ListEventLogs)]
    [InlineData(true, McpToolIds.ListFiles)]
    [InlineData(true, McpToolIds.ReadFile)]
    public void HiddenServerOrToolThatIsNotAllowedIsRejected(bool visible, string allowedToolId)
    {
        (ConnectionWorkspace workspace, Guid fileId, _, ConnectionEntry server) = Create(new McpAccessSettings(visible, [allowedToolId]));

        Assert.Throws<UnauthorizedAccessException>(() =>
            McpToolAccess.GetAllowedServer(workspace, fileId, server.Id, McpToolIds.ReadEventLog));
    }

    [Theory]
    [InlineData(McpToolIds.ListFiles)]
    [InlineData(McpToolIds.ReadFile)]
    [InlineData(McpToolIds.EditFile)]
    [InlineData(McpToolIds.CopyFileFromServer)]
    [InlineData(McpToolIds.CopyFileToServer)]
    public void FileToolRequiresItsOwnPermission(string toolId)
    {
        (ConnectionWorkspace workspace, Guid fileId, _, ConnectionEntry server) = Create(new McpAccessSettings(true, [toolId]));

        Assert.Contains(toolId, McpToolIds.Actions);
        Assert.Same(server, McpToolAccess.GetAllowedServer(workspace, fileId, server.Id, toolId).Server);
        foreach (string other in McpToolIds.Actions.Where(other => other != toolId))
        {
            Assert.Throws<UnauthorizedAccessException>(() => McpToolAccess.GetAllowedServer(workspace, fileId, server.Id, other));
        }
    }

    [Fact]
    public void OldCopyPermissionDoesNotGrantEitherDirection()
    {
        (ConnectionWorkspace workspace, Guid fileId, _, ConnectionEntry server) = Create(new McpAccessSettings(true, ["copy_file"]));
        Assert.DoesNotContain("copy_file", McpToolIds.Actions);
        Assert.Throws<UnauthorizedAccessException>(() => McpToolAccess.GetAllowedServer(workspace, fileId, server.Id, McpToolIds.CopyFileFromServer));
        Assert.Throws<UnauthorizedAccessException>(() => McpToolAccess.GetAllowedServer(workspace, fileId, server.Id, McpToolIds.CopyFileToServer));
    }

    [Fact]
    public void RunCommandRequiresItsOwnPermission()
    {
        (ConnectionWorkspace denied, Guid deniedFile, _, ConnectionEntry deniedServer) = Create(new McpAccessSettings(true, [McpToolIds.ReadFile]));
        Assert.Throws<UnauthorizedAccessException>(() => McpToolAccess.GetAllowedServer(denied, deniedFile, deniedServer.Id, McpToolIds.RunCommand));

        (ConnectionWorkspace allowed, Guid allowedFile, _, ConnectionEntry allowedServer) = Create(new McpAccessSettings(true, [McpToolIds.RunCommand]));
        Assert.Contains(McpToolIds.RunCommand, McpToolIds.Actions);
        Assert.Same(allowedServer, McpToolAccess.GetAllowedServer(allowed, allowedFile, allowedServer.Id, McpToolIds.RunCommand).Server);
    }

    [Fact]
    public void UnknownServerIsRejected()
    {
        (ConnectionWorkspace workspace, Guid fileId, _, _) = Create(new McpAccessSettings(true, [McpToolIds.ReadEventLog]));

        Assert.Throws<UnauthorizedAccessException>(() =>
            McpToolAccess.GetAllowedServer(workspace, fileId, Guid.NewGuid(), McpToolIds.ReadEventLog));
    }

    private static (ConnectionWorkspace, Guid, ConnectionGroup, ConnectionEntry) Create(McpAccessSettings access)
    {
        ConnectionEntry server = new(Guid.NewGuid(), "server", ConnectionType.Rdp, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "group", [server]);
        ConnectionDocument file = new(Guid.NewGuid(), "file", [group], new([access]));
        return (new([file]), file.Id, group, server);
    }
}
