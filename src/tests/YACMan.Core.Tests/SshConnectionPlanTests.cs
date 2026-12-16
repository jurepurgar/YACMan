using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class SshConnectionPlanTests
{
    [Theory]
    [InlineData("user", "example.com", "user@example.com")]
    [InlineData("user", null, "user")]
    [InlineData("user", "", "user")]
    [InlineData("user", "  ", "user")]
    [InlineData("user@example.com", null, "user@example.com")]
    [InlineData("user@example.com", "other", "user@example.com@other")]
    public void FormatsUsernameWithOptionalDomain(string username, string? domain, string expected)
    {
        Assert.Equal(expected, SshConnectionPlan.FormatUsername(username, domain));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void RejectsMissingUsername(string? username)
    {
        Assert.ThrowsAny<ArgumentException>(() => SshConnectionPlan.FormatUsername(username!, "example.com"));
    }

    [Fact]
    public void UsesDefaultPortAndResolvesTheNearestOverride()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        SshConnectionSettings global = new(2200), file = new(2201), group = new(2202), entry = new(2203);
        ConnectionWorkspace Workspace(SshConnectionSettings? globalValue = null, SshConnectionSettings? fileValue = null,
            SshConnectionSettings? groupValue = null, SshConnectionSettings? entryValue = null) => new([
                new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
                    [new ConnectionEntry(entryId, "Server", ConnectionType.Ssh, "server", Settings(entryValue))],
                    Settings(groupValue))], Settings(fileValue))], Settings(globalValue));
        static SettingsOverrides Settings(SshConnectionSettings? value) => value is null ? SettingsOverrides.Empty : new([value]);

        SshConnectionPlan plan = SshConnectionPlan.Create(Workspace(), fileId, entryId);
        Assert.Equal("server", plan.Host);
        Assert.Equal(22, plan.Connection.Port);
        Assert.Same(global, SshConnectionPlan.Create(Workspace(global), fileId, entryId).Connection);
        Assert.Same(file, SshConnectionPlan.Create(Workspace(global, file), fileId, entryId).Connection);
        Assert.Same(group, SshConnectionPlan.Create(Workspace(global, file, group), fileId, entryId).Connection);
        Assert.Same(entry, SshConnectionPlan.Create(Workspace(global, file, group, entry), fileId, entryId).Connection);
    }

    [Fact]
    public void RejectsWrongProtocolAndInvalidPorts()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
            [new ConnectionEntry(entryId, "Server", ConnectionType.Rdp, "server")])])]);
        Assert.Throws<NotSupportedException>(() => SshConnectionPlan.Create(workspace, fileId, entryId));
        Assert.Throws<KeyNotFoundException>(() => SshConnectionPlan.Create(workspace, Guid.NewGuid(), entryId));
        Assert.Throws<KeyNotFoundException>(() => SshConnectionPlan.Create(workspace, fileId, Guid.NewGuid()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SshConnectionSettings(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SshConnectionSettings(65536));
    }
}
