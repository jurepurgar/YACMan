using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using Xunit;

namespace YACMan.Core.Tests;

public class RdpModelIntegrationTests
{
    [Fact]
    public void RdpSectionsResolveThroughCoreWithoutClientProject()
    {
        CredentialProfile profile = new(Guid.NewGuid(), "Gateway");
        ProfileReference reference = new(profile.Id);
        RdpGatewaySettings gateway = new(RdpGatewayUsage.Always, "gateway.example", RdpGatewayCredentials.Profile, reference);
        RdpLocalResourcesSettings resources = new(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.FullScreenOnly,
            true, true, false, false, false, false, RdpDriveRedirection.Selected, ["C:"]);
        RdpSecuritySettings security = new(RdpServerAuthentication.Warn, true, false, RdpCredentialProtection.None);
        RdpConnectionSettings connection = new(3390);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server.example", new([connection]));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], new([gateway, resources, security]));
        ConnectionDocument file = new(Guid.NewGuid(), "File", [group]);
        ConnectionWorkspace workspace = new([file], globalProfiles: [profile]);

        Assert.Equal(3390, workspace.ResolveSection<RdpConnectionSettings>(file.Id, entry.Id)!.Value.Port);
        Assert.Same(gateway, workspace.ResolveSection<RdpGatewaySettings>(file.Id, entry.Id)!.Value);
        Assert.Same(resources, workspace.ResolveSection<RdpLocalResourcesSettings>(file.Id, entry.Id)!.Value);
        Assert.Same(security, workspace.ResolveSection<RdpSecuritySettings>(file.Id, entry.Id)!.Value);
        Assert.Empty(workspace.FindMissingProfiles());
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(reference));
    }

    [Fact]
    public void RdpModelsPreservePortValidationAndDriveCopies()
    {
        Assert.Equal(3389, RdpConnectionSettings.Default.Port);
        Assert.Throws<ArgumentOutOfRangeException>(() => new RdpConnectionSettings(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RdpConnectionSettings(65536));
        string[] drives = ["C:"];
        RdpLocalResourcesSettings resources = new(RdpSoundPlayback.Local, false, RdpKeyboardCombinations.Local,
            false, false, false, false, false, false, RdpDriveRedirection.Selected, drives);
        drives[0] = "D:";
        Assert.Equal("C:", Assert.Single(resources.SelectedDrives));
    }
}
