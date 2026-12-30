using Xunit;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;

namespace YACMan.Core.Tests;

public sealed class McpConnectionTreeTests
{
    [Fact]
    public void VisibleItemsAppearWithoutAllowedActionsIncludingEmptyGroups()
    {
        ConnectionEntry server = new(Guid.NewGuid(), "server", ConnectionType.Ssh, "example.test");
        ConnectionGroup group = new(Guid.NewGuid(), "group", [server]);
        ConnectionGroup empty = new(Guid.NewGuid(), "empty", []);
        ConnectionDocument file = new(Guid.NewGuid(), "file", [group, empty], Visible());
        ConnectionWorkspace workspace = new([file]);
        McpConnectionState state = new(true, ["Ssh", "PowerShell"]);

        McpConnectionTree result = McpConnectionTreeBuilder.Build(workspace, (fileId, groupId, entryId) =>
        {
            Assert.Equal(file.Id, fileId);
            Assert.Equal(group.Id, groupId);
            Assert.Equal(server.Id, entryId);
            return state;
        });

        McpConnectionFile foundFile = Assert.Single(result.Files);
        Assert.Equal(file.Id, foundFile.Id);
        Assert.Equal(2, foundFile.Groups.Count);
        McpConnectionEntry found = Assert.Single(foundFile.Groups[0].Servers);
        Assert.Equal(server.Id, found.Id);
        Assert.Equal("example.test", found.Host);
        Assert.Equal("Ssh", found.Type);
        Assert.True(found.Connected);
        Assert.Equal(["Ssh", "PowerShell"], found.ActiveSessionTypes);
        Assert.Empty(foundFile.Groups[1].Servers);
    }

    [Fact]
    public void VisibleDescendantIncludesHiddenAncestorsButNotHiddenSiblings()
    {
        ConnectionEntry visible = new(Guid.NewGuid(), "visible", ConnectionType.Rdp, "host", Visible());
        ConnectionEntry hidden = new(Guid.NewGuid(), "hidden", ConnectionType.Ssh, "private");
        ConnectionGroup child = new(Guid.NewGuid(), "child", [visible, hidden]);
        ConnectionGroup hiddenSibling = new(Guid.NewGuid(), "hidden sibling", []);
        ConnectionGroup parent = new(Guid.NewGuid(), "parent", [], groups: [child, hiddenSibling]);
        ConnectionDocument file = new(Guid.NewGuid(), "hidden file", [parent]);
        int calls = 0;
        McpConnectionTree result = McpConnectionTreeBuilder.Build(new([file]), (_, _, _) =>
        {
            calls++;
            return new(false, []);
        });

        McpConnectionFile foundFile = Assert.Single(result.Files);
        Assert.Equal("hidden file", foundFile.Name);
        McpConnectionGroup foundParent = Assert.Single(foundFile.Groups);
        Assert.Equal("parent", foundParent.Name);
        McpConnectionGroup foundChild = Assert.Single(foundParent.Groups);
        Assert.Equal("child", foundChild.Name);
        Assert.Equal(visible.Id, Assert.Single(foundChild.Servers).Id);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void HiddenOverridesAndDefaultVisibilityExcludeItems()
    {
        ConnectionEntry hidden = new(Guid.NewGuid(), "hidden", ConnectionType.Ssh, "host", Hidden());
        ConnectionGroup group = new(Guid.NewGuid(), "visible", [hidden]);
        ConnectionDocument visibleFile = new(Guid.NewGuid(), "visible file", [group], Visible());
        ConnectionDocument defaultFile = new(Guid.NewGuid(), "default file", [new(Guid.NewGuid(), "default group", [])]);
        McpConnectionTree result = McpConnectionTreeBuilder.Build(new([visibleFile, defaultFile]), (_, _, _) =>
            throw new InvalidOperationException("Hidden servers must not be queried."));

        McpConnectionFile found = Assert.Single(result.Files);
        Assert.Empty(Assert.Single(found.Groups).Servers);
    }

    private static SettingsOverrides Visible() => new([new McpAccessSettings(true, [])]);
    private static SettingsOverrides Hidden() => new([new McpAccessSettings(false, [])]);
}
