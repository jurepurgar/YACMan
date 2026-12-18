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
        RdpConnectionSettings groupSettings = new(3391, "program", "directory", "cookie", true);
        RdpGatewaySettings groupGateway = new(RdpGatewayUsage.Always, "gateway.example");
        RdpSecuritySettings security = new(RdpServerAuthentication.DoNotConnect, false, false, RdpCredentialProtection.None);
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server.example", new([security]));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], new([groupSettings, groupGateway]));
        ConnectionDocument file = new(fileId, "File", [group]);
        RdpConnectionPlan plan = RdpConnectionPlan.Create(new([file], new([global])), fileId, entryId);
        Assert.Equal("server.example", plan.Host);
        Assert.Same(groupSettings, plan.Connection);
        Assert.Same(groupGateway, plan.Gateway);
        Assert.True(plan.Connection.ConnectToAdministerServer);
        Assert.Same(security, plan.Security);
    }

    [Fact]
    public void ResolvesNearestLocalResourceSectionAsAWhole()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        RdpLocalResourcesSettings global = new(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.Local,
            true, false, false, false, false, false, RdpDriveRedirection.None);
        RdpLocalResourcesSettings groupResources = new(RdpSoundPlayback.Remote, true, RdpKeyboardCombinations.Remote,
            false, true, true, true, true, true, RdpDriveRedirection.Selected, ["C:"]);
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
        Assert.True(RdpConnectionPlan.Create(Workspace(true, true, false), fileId, entryId).Resources.WebAuthn);
        Assert.Same(entryResources, RdpConnectionPlan.Create(Workspace(true, true, true), fileId, entryId).Resources);
        Assert.False(RdpConnectionPlan.Create(Workspace(true, true, true), fileId, entryId).Resources.WebAuthn);
    }

    [Fact]
    public void SecurityDefaultsAndOverridesResolveAtEveryScope()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        RdpSecuritySettings global = new(RdpServerAuthentication.DoNotConnect, true, false, RdpCredentialProtection.None);
        RdpSecuritySettings fileSecurity = new(RdpServerAuthentication.AlwaysConnect, false, false, RdpCredentialProtection.None);
        RdpSecuritySettings groupSecurity = new(RdpServerAuthentication.Warn, false, false, RdpCredentialProtection.None);
        RdpSecuritySettings entrySecurity = new(RdpServerAuthentication.DoNotConnect, false, false, RdpCredentialProtection.None);
        ConnectionWorkspace Workspace(bool useGlobal, bool useFile, bool useGroup, bool useEntry) => new([
            new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
                [new ConnectionEntry(entryId, "Server", ConnectionType.Rdp, "server", useEntry ? new([entrySecurity]) : new())],
                useGroup ? new([groupSecurity]) : new())], useFile ? new([fileSecurity]) : new())],
            useGlobal ? new([global]) : new());

        Assert.Same(RdpSecuritySettings.Default, RdpConnectionPlan.Create(Workspace(false, false, false, false), fileId, entryId).Security);
        Assert.Same(global, RdpConnectionPlan.Create(Workspace(true, false, false, false), fileId, entryId).Security);
        Assert.Same(fileSecurity, RdpConnectionPlan.Create(Workspace(false, true, false, false), fileId, entryId).Security);
        Assert.Same(groupSecurity, RdpConnectionPlan.Create(Workspace(true, true, true, false), fileId, entryId).Security);
        Assert.Same(entrySecurity, RdpConnectionPlan.Create(Workspace(true, true, true, true), fileId, entryId).Security);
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
        Assert.Same(RdpGatewaySettings.Default, defaultPlan.Gateway);
        Assert.Same(RdpSecuritySettings.Default, defaultPlan.Security);
        Assert.Same(RdpLocalResourcesSettings.Default, defaultPlan.Resources);
        Assert.Equal(RdpServerAuthentication.Warn, defaultPlan.Security.ServerAuthentication);
        Assert.True(defaultPlan.Security.EnableCredSsp);
        Assert.False(defaultPlan.Security.UseWebAccount);
        Assert.Equal(RdpCredentialProtection.None, defaultPlan.Security.CredentialProtection);
        Assert.Equal(RdpSoundPlayback.Local, defaultPlan.Resources.SoundPlayback);
        Assert.False(defaultPlan.Resources.RecordAudio);
        Assert.Equal(RdpKeyboardCombinations.FullScreenOnly, defaultPlan.Resources.KeyboardCombinations);
        Assert.True(defaultPlan.Resources.Clipboard);
        Assert.False(defaultPlan.Resources.SmartCards);
        Assert.False(defaultPlan.Resources.WebAuthn);
        Assert.False(defaultPlan.Resources.Ports);
        Assert.False(defaultPlan.Resources.Location);
        Assert.False(defaultPlan.Resources.Printers);
        Assert.Equal(RdpDriveRedirection.None, defaultPlan.Resources.Drives);
        Assert.Empty(defaultPlan.Resources.SelectedDrives);
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Ssh), fileId, entryId));
        Assert.Throws<KeyNotFoundException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp), fileId, Guid.NewGuid()));
        RdpGatewaySettings gateway = new(RdpGatewayUsage.Detect, credentials: RdpGatewayCredentials.SmartCard);
        Assert.Same(gateway, RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp, gateway), fileId, entryId).Gateway);
        RdpGatewaySettings profileGateway = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(Guid.NewGuid()));
        Assert.Same(profileGateway, RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp, profileGateway), fileId, entryId).Gateway);
        Assert.Throws<ArgumentException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpLocalResourcesSettings(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.Local,
                false, false, false, false, false, false, RdpDriveRedirection.Selected)), fileId, entryId));
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpSecuritySettings(RdpServerAuthentication.Warn, true, true, RdpCredentialProtection.None)), fileId, entryId));
        Assert.Throws<NotSupportedException>(() => RdpConnectionPlan.Create(Workspace(ConnectionType.Rdp,
            new RdpSecuritySettings(RdpServerAuthentication.Warn, true, false, RdpCredentialProtection.RemoteCredentialGuard)), fileId, entryId));
    }
}
