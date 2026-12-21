using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class MissingProfileRepairTests
{
    [Fact]
    public void ScanAndRepairDistinguishCredentialsFromGatewayAtSameSource()
    {
        ProfileReference missing = new(Guid.NewGuid());
        SecretReference secret = new(Guid.NewGuid());
        CredentialProfile profile = new(Guid.NewGuid(), "Replacement", secret);
        ProtectedSecret protectedSecret = new(secret, SecretKind.UsernamePassword, "Password");
        RdpGatewaySettings gateway = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, missing);
        ConnectionEntry server = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", new([gateway], new(missing)), "notes");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [server]);
        ConnectionDocument file = new(Guid.NewGuid(), "File", [group]);
        ConnectionWorkspace workspace = new([file], globalProfiles: [profile]);
        ProfileReferenceIssue[] issues = [.. workspace.FindMissingProfiles()];
        Assert.Equal(2, issues.Length);
        Assert.Contains(issues, issue => issue.SectionType is null);
        Assert.Contains(issues, issue => issue.SectionType == typeof(RdpGatewaySettings));

        ConnectionWorkspace repaired = MissingProfileRepair.Apply(workspace, [issues.Single(issue => issue.SectionType is null)],
            MissingProfileRepairAction.Replace, new(profile.Id), [protectedSecret]);
        ConnectionEntry updated = repaired.Files[0].FindEntry(server.Id);
        Assert.Equal(new ProfileReference(profile.Id), updated.Overrides.Credentials!.Reference);
        Assert.Equal(missing, updated.Overrides.GetSection<RdpGatewaySettings>()!.Profile);
        Assert.Equal("notes", updated.Notes);
        Assert.Equal(missing, workspace.Files[0].FindEntry(server.Id).Overrides.Credentials!.Reference);
        Assert.Single(repaired.FindMissingProfiles());
    }

    [Theory]
    [InlineData(MissingProfileRepairAction.Inherit)]
    [InlineData(MissingProfileRepairAction.NoCredentials)]
    public void RemovingCredentialsDistinguishesInheritanceFromExplicitNone(MissingProfileRepairAction action)
    {
        ProfileReference missing = new(Guid.NewGuid());
        ConnectionDocument file = new(Guid.NewGuid(), "File", [], new(credentials: new(missing)));
        ConnectionWorkspace workspace = new([file]);
        ConnectionWorkspace repaired = MissingProfileRepair.Apply(workspace, workspace.FindMissingProfiles(), action, null, []);
        ProfileSelection? result = repaired.Files[0].Overrides.Credentials;
        if (action == MissingProfileRepairAction.Inherit)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.NotNull(result);
            Assert.Null(result.Reference);
        }
        Assert.Empty(repaired.FindMissingProfiles());
    }

    [Fact]
    public void GatewayRepairPreservesOtherSettingsAndSupportsTokenAndInheritance()
    {
        ProfileReference missing = new(Guid.NewGuid());
        SecretReference token = new(Guid.NewGuid());
        CredentialProfile profile = new(Guid.NewGuid(), "Token", token);
        ProtectedSecret protectedSecret = new(token, SecretKind.GatewayToken, "Token");
        RdpGatewaySettings gateway = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, missing);
        RdpConnectionSettings connection = new(3390);
        ConnectionWorkspace workspace = new([], new([gateway, connection]), [profile]);
        ProfileReferenceIssue issue = Assert.Single(workspace.FindMissingProfiles());
        ConnectionWorkspace replaced = MissingProfileRepair.Apply(workspace, [issue], MissingProfileRepairAction.Replace, new(profile.Id), [protectedSecret]);
        RdpGatewaySettings result = replaced.GlobalDefaults.GetSection<RdpGatewaySettings>()!;
        Assert.Equal(RdpGatewayCredentials.AccessToken, result.Credentials);
        Assert.Equal("gateway", result.Hostname);
        Assert.Same(connection, replaced.GlobalDefaults.GetSection<RdpConnectionSettings>());
        ConnectionWorkspace inherited = MissingProfileRepair.Apply(workspace, [issue], MissingProfileRepairAction.Inherit, null, []);
        Assert.Null(inherited.GlobalDefaults.GetSection<RdpGatewaySettings>());
        Assert.Same(connection, inherited.GlobalDefaults.GetSection<RdpConnectionSettings>());
        ConnectionWorkspace connectionCredentials = MissingProfileRepair.Apply(workspace, [issue], MissingProfileRepairAction.GatewayConnectionCredentials, null, []);
        Assert.Equal(RdpGatewayCredentials.Connection, connectionCredentials.GlobalDefaults.GetSection<RdpGatewaySettings>()!.Credentials);
    }

    [Fact]
    public void RepairRejectsUnavailableForeignIncompatibleAndStaleSelectionsWithoutModifyingSnapshot()
    {
        ProfileReference missing = new(Guid.NewGuid());
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        SecretReference secret = new(Guid.NewGuid(), firstId);
        CredentialProfile local = new(Guid.NewGuid(), "Local", secret);
        ProtectedSecret token = new(secret, SecretKind.GatewayToken, "Token");
        ProtectedSecret password = new(secret, SecretKind.UsernamePassword, "Password");
        ConnectionDocument first = new(firstId, "First", [], new(credentials: new(missing)), [local]);
        ConnectionDocument second = new(secondId, "Second", [], new(credentials: new(missing)));
        ConnectionWorkspace workspace = new([first, second]);
        ProfileReferenceIssue[] issues = [.. workspace.FindMissingProfiles()];
        ProfileReference replacement = new(local.Id, firstId);
        Assert.Throws<InvalidOperationException>(() => MissingProfileRepair.Apply(workspace, issues, MissingProfileRepairAction.Replace, replacement, [password]));
        Assert.Throws<InvalidOperationException>(() => MissingProfileRepair.Apply(workspace, [issues[0]], MissingProfileRepairAction.Replace, replacement, [token]));
        Assert.Throws<InvalidOperationException>(() => MissingProfileRepair.Apply(workspace, [issues[0]], MissingProfileRepairAction.Replace, new(Guid.NewGuid()), []));
        Assert.Throws<InvalidOperationException>(() => MissingProfileRepair.Apply(workspace, [issues[0] with { Reference = new(Guid.NewGuid()) }], MissingProfileRepairAction.Inherit, null, []));
        Assert.Equal(2, workspace.FindMissingProfiles().Count);
    }

    [Fact]
    public void BulkRepairChangesOnlySelectedLocationsAcrossFiles()
    {
        ProfileReference missing = new(Guid.NewGuid());
        SecretReference secret = new(Guid.NewGuid());
        CredentialProfile replacement = new(Guid.NewGuid(), "Shared", secret);
        ProtectedSecret protectedSecret = new(secret, SecretKind.UsernamePassword, "Secret");
        ConnectionDocument[] files = [.. Enumerable.Range(0, 3).Select(i => new ConnectionDocument(Guid.NewGuid(), $"File {i}", [], new(credentials: new(missing))))];
        ConnectionWorkspace workspace = new(files, globalProfiles: [replacement]);
        ConnectionWorkspace repaired = MissingProfileRepair.Apply(workspace, workspace.FindMissingProfiles().Take(2), MissingProfileRepairAction.Replace, new(replacement.Id), [protectedSecret]);
        Assert.Equal(new ProfileReference(replacement.Id), repaired.Files[0].Overrides.Credentials!.Reference);
        Assert.Equal(new ProfileReference(replacement.Id), repaired.Files[1].Overrides.Credentials!.Reference);
        Assert.Equal(missing, repaired.Files[2].Overrides.Credentials!.Reference);
        Assert.Single(repaired.FindMissingProfiles());
    }

    [Fact]
    public void RepairNestedGroupChangesInheritedCredentialsWithoutChangingEntryOverrides()
    {
        Guid fileId = Guid.NewGuid();
        ProfileReference missing = new(Guid.NewGuid(), fileId);
        SecretReference secret = new(Guid.NewGuid(), fileId);
        CredentialProfile profile = new(Guid.NewGuid(), "Local", secret);
        ProtectedSecret protectedSecret = new(secret, SecretKind.UsernamePassword, "Password");
        ConnectionEntry server = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", notes: "keep");
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [server], new(credentials: new(missing)));
        ConnectionGroup parent = new(Guid.NewGuid(), "Parent", [], groups: [leaf]);
        ConnectionDocument file = new(fileId, "File", [parent], profiles: [profile]);
        ConnectionWorkspace workspace = new([file]);
        ConnectionWorkspace repaired = MissingProfileRepair.Apply(workspace, workspace.FindMissingProfiles(), MissingProfileRepairAction.Replace,
            new(profile.Id, fileId), [protectedSecret]);
        Assert.Equal(new ProfileReference(profile.Id, fileId), repaired.ResolveCredentials(fileId, server.Id)!.Value.Reference);
        Assert.Equal(leaf.Id, repaired.ResolveCredentials(fileId, server.Id)!.Source.NodeId);
        Assert.Same(server, repaired.Files[0].FindEntry(server.Id));
        Assert.Null(repaired.Files[0].FindEntry(server.Id).Overrides.Credentials);
        Assert.Equal(missing, workspace.ResolveCredentials(fileId, server.Id)!.Value.Reference);
    }
}
