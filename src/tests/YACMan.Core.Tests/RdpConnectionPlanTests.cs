using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class RdpConnectionPlanTests
{
    [Fact]
    public void ResolvesNearestConnectionAndSecuritySections()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        RdpConnectionSettings global = new(3390);
        RdpConnectionSettings groupSettings = new(3391, "program", "directory", "cookie");
        RdpSecuritySettings security = new(RdpServerAuthentication.DoNotConnect, false, false, RdpCredentialProtection.None);
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server.example", new([security]));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], new([groupSettings]));
        ConnectionDocument file = new(fileId, "File", [group]);
        RdpConnectionPlan plan = RdpConnectionPlan.Create(new([file], new([global])), fileId, entryId);
        Assert.Equal("server.example", plan.Host);
        Assert.Same(groupSettings, plan.Connection);
        Assert.Same(security, plan.Security);
    }

    [Fact]
    public void ResolvesNearestLocalResourceSectionAsAWhole()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        RdpLocalResourcesSettings global = new(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.Local,
            true, false, false, false, false, false, RdpDriveRedirection.None);
        RdpLocalResourcesSettings groupResources = new(RdpSoundPlayback.Remote, true, RdpKeyboardCombinations.Remote,
            false, true, false, true, true, true, RdpDriveRedirection.Selected, ["C:"]);
        RdpLocalResourcesSettings entryResources = new(RdpSoundPlayback.DoNotPlay, false, RdpKeyboardCombinations.FullScreenOnly,
            false, false, false, false, false, false, RdpDriveRedirection.All);
        RdpLocalResourcesSettings fileResources = new(RdpSoundPlayback.Local, true, RdpKeyboardCombinations.Local,
            true, true, false, true, true, true, RdpDriveRedirection.None);
        ConnectionWorkspace Workspace(bool useFile, bool useGroup, bool useEntry) => new([
            new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
                [new ConnectionEntry(entryId, "Server", ConnectionType.Rdp, "server", useEntry ? new([entryResources]) : new())],
                useGroup ? new([groupResources]) : new())], useFile ? new([fileResources]) : new())], new([global]));

        Assert.Same(global, RdpConnectionPlan.Create(Workspace(false, false, false), fileId, entryId).Resources);
        Assert.Same(fileResources, RdpConnectionPlan.Create(Workspace(true, false, false), fileId, entryId).Resources);
        Assert.Same(groupResources, RdpConnectionPlan.Create(Workspace(true, true, false), fileId, entryId).Resources);
        Assert.Same(entryResources, RdpConnectionPlan.Create(Workspace(true, true, true), fileId, entryId).Resources);
    }

    [Fact]
    public void UsesDefaultConnectionAndRejectsUnsupportedEntriesAndSettings()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        ConnectionWorkspace Workspace(ConnectionType type, params SettingsSection[] sections) => new([
            new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
                [new ConnectionEntry(entryId, "Server", type, "server", new(sections))])])]);
        RdpConnectionPlan defaultPlan = RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp), fileId, entryId);
        Assert.Same(RdpConnectionSettings.Default, defaultPlan.Connection);
        Assert.Null(defaultPlan.Security);
        Assert.Null(defaultPlan.Resources);
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Ssh), fileId, entryId));
        Assert.Throws<KeyNotFoundException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp), fileId, Guid.NewGuid()));
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpGatewaySettings(RdpGatewayUsage.Always, "gateway")), fileId, entryId));
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpLocalResourcesSettings(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.Local,
                false, false, true, false, false, false, RdpDriveRedirection.None)), fileId, entryId));
        Assert.Throws<ArgumentException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpLocalResourcesSettings(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.Local,
                false, false, false, false, false, false, RdpDriveRedirection.Selected)), fileId, entryId));
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpSecuritySettings(RdpServerAuthentication.Warn, true, true, RdpCredentialProtection.None)), fileId, entryId));
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpSecuritySettings(RdpServerAuthentication.Warn, true, false, RdpCredentialProtection.RemoteCredentialGuard)), fileId, entryId));
    }
}
