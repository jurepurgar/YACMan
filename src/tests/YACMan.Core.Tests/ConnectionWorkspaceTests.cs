using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using Xunit;

namespace YACMan.Core.Tests;

public class ConnectionWorkspaceTests
{
    private sealed record DisplaySettings(string Value, bool Enabled = true) : SettingsSection;
    private sealed record TerminalSettings(string Value) : SettingsSection;
    private sealed record UnsetSettings : SettingsSection;
    private sealed record ProfileSection(ProfileReference Reference) : SettingsSection
    {
        public override IEnumerable<ProfileReference> ProfileReferences => [Reference];
    }

    private static SettingsOverrides Section(string value) => new([new DisplaySettings(value)]);

    private static SettingsOverrides Profile(ProfileReference? reference) => new(credentials: new(reference));

    private static ConnectionGroup Branch(ConnectionGroup child, SettingsOverrides? overrides = null) =>
        new(Guid.NewGuid(), "Branch", [], overrides, groups: [child]);

    [Fact]
    public void ProfileReferencesIdentifyExplicitSourcesAndSectionsAcrossOpenFiles()
    {
        CredentialProfile profile = new(Guid.NewGuid(), "Shared");
        ProfileReference reference = new(profile.Id);
        Guid firstId = Guid.NewGuid();
        ProfileReference localReference = new(profile.Id, firstId);
        SettingsOverrides both = new([new RdpGatewaySettings(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, reference)],
            new(reference));
        ConnectionEntry server = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", both);
        ConnectionEntry inherited = new(Guid.NewGuid(), "Inherited", ConnectionType.Rdp, "other");
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [server, inherited], Profile(reference));
        ConnectionGroup parent = Branch(leaf);
        ConnectionDocument first = new(firstId, "First", [parent], Profile(reference), [new CredentialProfile(profile.Id, "Local")]);
        ConnectionDocument second = new(Guid.NewGuid(), "Second", [], Profile(reference));
        ConnectionWorkspace workspace = new([first, second], Profile(reference), [profile]);

        IReadOnlyList<ProfileReferenceUsage> usages = workspace.FindProfileReferences(reference);
        Assert.Equal(6, usages.Count);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.Global), null), usages);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.File, firstId), null), usages);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.File, second.Id), null), usages);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.Node, firstId, leaf.Id), null), usages);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.Node, firstId, server.Id), null), usages);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.Node, firstId, server.Id), typeof(RdpGatewaySettings)), usages);
        Assert.DoesNotContain(usages, usage => usage.Source.NodeId == inherited.Id);
        Assert.Empty(workspace.FindProfileReferences(localReference));
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(reference));
        Assert.Empty(workspace.DeleteProfile(localReference).Files[0].Profiles);
    }

    [Fact]
    public void FileProfileReferencesIncludeForeignOpenFilesAndNestedGroups()
    {
        Guid fileId = Guid.NewGuid();
        CredentialProfile profile = new(Guid.NewGuid(), "Local");
        ProfileReference reference = new(profile.Id, fileId);
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [], Profile(reference));
        ConnectionDocument owner = new(fileId, "Owner", [Branch(leaf)], profiles: [profile]);
        ConnectionDocument foreign = new(Guid.NewGuid(), "Foreign", [], Profile(reference));
        ConnectionWorkspace workspace = new([owner, foreign]);

        IReadOnlyList<ProfileReferenceUsage> usages = workspace.FindProfileReferences(reference);
        Assert.Equal(2, usages.Count);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.Node, fileId, leaf.Id), null), usages);
        Assert.Contains(new ProfileReferenceUsage(new(SettingsSourceKind.File, foreign.Id), null), usages);
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(reference));
        Assert.Single(workspace.FindMissingProfiles());
    }

    [Fact]
    public void DeepInheritanceTracksSourceAndRdpPlanFindsEntry()
    {
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server");
        ConnectionGroup group = new(Guid.NewGuid(), "Leaf", [entry]);
        for (int i = 0; i < 80; i++)
        {
            group = Branch(group);
        }

        ConnectionGroup root = Branch(group, new([new RdpConnectionSettings(3390)]));
        ConnectionDocument document = new(Guid.NewGuid(), "File", [root]);
        ConnectionWorkspace workspace = new([document], new([new RdpConnectionSettings(3391)]));
        var resolved = workspace.ResolveSection<RdpConnectionSettings>(document.Id, entry.Id)!;
        Assert.Equal(3390, resolved.Value.Port);
        Assert.Equal(new SettingsSource(SettingsSourceKind.Node, document.Id, root.Id), resolved.Source);
        RdpConnectionPlan plan = RdpConnectionPlan.Create(workspace, document.Id, entry.Id);
        Assert.Equal("server", plan.Host);
        Assert.Equal(3390, plan.Connection.Port);
        Assert.Throws<KeyNotFoundException>(() => RdpConnectionPlan.Create(workspace, document.Id, root.Id));
        ConnectionDocument renamed = ConnectionDocumentEditor.RenameGroup(document, group.Id, "Deep");
        Assert.Equal("Deep", renamed.FindGroup(group.Id).Name);
        Assert.Equal("Branch", document.FindGroup(group.Id).Name);
    }

    [Fact]
    public void GroupProfileReferencesBlockDeletionAndReportSource()
    {
        Guid fileId = Guid.NewGuid();
        CredentialProfile profile = new(Guid.NewGuid(), "Profile");
        ProfileReference reference = new(profile.Id, fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server", new(credentials: new(reference)));
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [entry]);
        ConnectionDocument document = new(fileId, "File", [Branch(Branch(leaf))], profiles: [profile]);
        ConnectionWorkspace workspace = new([document]);
        Assert.Equal(profile, workspace.ResolveProfile(fileId, entry.Id));
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(reference));
        ConnectionDocument missing = new(fileId, "File", document.Groups);
        ProfileReferenceIssue issue = Assert.Single(new ConnectionWorkspace([missing]).FindMissingProfiles());
        Assert.Equal(reference, issue.Reference);
        Assert.Equal(new SettingsSource(SettingsSourceKind.Node, fileId, entry.Id), issue.Source);

        ConnectionEntry gatewayEntry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server");
        ConnectionGroup gatewayGroup = new(Guid.NewGuid(), "Gateway", [gatewayEntry],
            new([new RdpGatewaySettings(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, reference)]));
        ConnectionDocument gatewayDocument = new(fileId, "File", [Branch(gatewayGroup)], profiles: [profile]);
        Assert.Throws<InvalidOperationException>(() => new ConnectionWorkspace([gatewayDocument]).DeleteProfile(reference));
        ProfileReferenceIssue gatewayIssue = Assert.Single(new ConnectionWorkspace([new ConnectionDocument(fileId, "File", gatewayDocument.Groups)]).FindMissingProfiles());
        Assert.Equal(new SettingsSource(SettingsSourceKind.Node, fileId, gatewayGroup.Id), gatewayIssue.Source);
    }

    [Fact]
    public void SectionsResolveNearestWholeOverrideAndReportItsSource()
    {
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", overrides: Section("connection"));
        ConnectionEntry sibling = new(Guid.NewGuid(), "Sibling", ConnectionType.Ssh, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry, sibling], Section("group"));
        ConnectionDocument file = new(Guid.NewGuid(), "File", [group], Section("file"));
        ConnectionWorkspace workspace = new([file], Section("global"));

        Assert.Equal("connection", workspace.ResolveSection<DisplaySettings>(file.Id, entry.Id)!.Value.Value);
        Assert.Equal(new SettingsSource(SettingsSourceKind.Node, file.Id, entry.Id), workspace.ResolveSection<DisplaySettings>(file.Id, entry.Id)!.Source);
        Assert.Equal("group", workspace.ResolveSection<DisplaySettings>(file.Id, sibling.Id)!.Value.Value);
        Assert.Equal(group.Id, workspace.ResolveSection<DisplaySettings>(file.Id, sibling.Id)!.Source.NodeId);
        Assert.Equal(SettingsSourceKind.File, workspace.ResolveSection<DisplaySettings>(file.Id, null)!.Source.Kind);
        Assert.Null(workspace.ResolveSection<UnsetSettings>(file.Id, entry.Id));
    }

    [Fact]
    public void FilesInheritIndependentTypedSections()
    {
        ConnectionGroup firstGroup = new(Guid.NewGuid(), "Group", []);
        ConnectionGroup secondGroup = new(Guid.NewGuid(), "Group", []);
        ConnectionDocument first = new(Guid.NewGuid(), "First", [firstGroup], Section("one"));
        ConnectionDocument second = new(Guid.NewGuid(), "Second", [secondGroup]);
        ConnectionWorkspace workspace = new([first, second], new([new DisplaySettings("global"), new TerminalSettings("terminal")]));

        Assert.Equal("one", workspace.ResolveSection<DisplaySettings>(first.Id, firstGroup.Id)!.Value.Value);
        Assert.Equal("global", workspace.ResolveSection<DisplaySettings>(second.Id, secondGroup.Id)!.Value.Value);
        Assert.Equal("terminal", workspace.ResolveSection<TerminalSettings>(first.Id, firstGroup.Id)!.Value.Value);
        Assert.Equal(SettingsSourceKind.Global, workspace.ResolveSection<DisplaySettings>(second.Id, secondGroup.Id)!.Source.Kind);
        Assert.Throws<KeyNotFoundException>(() => workspace.ResolveSection<DisplaySettings>(first.Id, secondGroup.Id));
        Assert.Throws<KeyNotFoundException>(() => workspace.ResolveSection<DisplaySettings>(Guid.NewGuid(), null));
    }

    [Fact]
    public void ExplicitSectionReplacesAllValuesAndDefaultHasItsOwnSource()
    {
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", overrides: new([new DisplaySettings("", false)]));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        ConnectionDocument file = new(Guid.NewGuid(), "File", [group]);
        ConnectionWorkspace workspace = new([file], Section("global"));

        Assert.Equal(new DisplaySettings("", false), workspace.ResolveSection<DisplaySettings>(file.Id, entry.Id)!.Value);
        TerminalSettings defaults = new("default");
        var result = workspace.ResolveSection(file.Id, entry.Id, defaults);
        Assert.Same(defaults, result.Value);
        Assert.Equal(SettingsSourceKind.ProtocolDefault, result.Source.Kind);
        Assert.Throws<KeyNotFoundException>(() => workspace.ResolveSection(Guid.NewGuid(), null, defaults));
    }

    [Fact]
    public void CredentialsInheritOverrideAndExplicitDisableSeparately()
    {
        ProfileReference global = new(Guid.NewGuid());
        ProfileReference local = new(Guid.NewGuid(), Guid.NewGuid());
        ConnectionEntry disabled = new(Guid.NewGuid(), "Disabled", ConnectionType.Rdp, "host", overrides: Profile(null));
        ConnectionEntry inherited = new(Guid.NewGuid(), "Inherited", ConnectionType.Ssh, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [disabled, inherited], Profile(local));
        ConnectionDocument file = new(local.FileId!.Value, "File", [group]);
        ConnectionWorkspace workspace = new([file], Profile(global));

        Assert.Equal(global, workspace.ResolveCredentials(file.Id, null)!.Value.Reference);
        Assert.Equal(local, workspace.ResolveCredentials(file.Id, inherited.Id)!.Value.Reference);
        Assert.Equal(group.Id, workspace.ResolveCredentials(file.Id, inherited.Id)!.Source.NodeId);
        Assert.Null(workspace.ResolveCredentials(file.Id, disabled.Id)!.Value.Reference);
        Assert.Equal(disabled.Id, workspace.ResolveCredentials(file.Id, disabled.Id)!.Source.NodeId);
    }

    [Fact]
    public void MissingAndForeignProfileReferencesAreReportedWithoutBlockingOpening()
    {
        Guid fileId = Guid.NewGuid();
        ProfileReference missing = new(Guid.NewGuid());
        ProfileReference foreign = new(Guid.NewGuid(), Guid.NewGuid());
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", overrides: Profile(missing));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], Profile(foreign));
        ConnectionDocument file = new(fileId, "File", [group]);
        ConnectionWorkspace workspace = new([file]);

        Assert.Equal(missing, workspace.ResolveCredentials(fileId, entry.Id)!.Value.Reference);
        Assert.Contains(workspace.FindMissingProfiles(), issue => issue.Reference == missing && issue.Source.NodeId == entry.Id);
        Assert.Contains(workspace.FindMissingProfiles(), issue => issue.Reference == foreign && issue.Source.NodeId == group.Id);
        Assert.Equal(2, workspace.FindMissingProfiles().Count);
        Assert.Throws<InvalidOperationException>(() => workspace.ResolveProfile(fileId, entry.Id));
        Assert.Throws<InvalidOperationException>(() => workspace.ResolveProfile(fileId, group.Id));
    }

    [Fact]
    public void ProfileResolutionUsesScopeEvenWhenIdsMatch()
    {
        Guid fileId = Guid.NewGuid();
        Guid profileId = Guid.NewGuid();
        CredentialProfile global = new(profileId, "Global");
        CredentialProfile local = new(profileId, "Local");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", overrides: Profile(new(profileId, fileId)));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        ConnectionDocument file = new(fileId, "File", [group], profiles: [local]);
        ConnectionWorkspace workspace = new([file], Profile(new(profileId)), [global]);
        Assert.Same(global, workspace.ResolveProfile(fileId, group.Id));
        Assert.Same(local, workspace.ResolveProfile(fileId, entry.Id));
        Assert.Empty(workspace.FindMissingProfiles());
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(new(profileId)));
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(new(profileId, fileId)));
    }

    [Fact]
    public void DeletionChecksDirectOverridesEvenWhenTheyAreShadowed()
    {
        CredentialProfile profile = new(Guid.NewGuid(), "Shared");
        ProfileReference reference = new(profile.Id);
        ConnectionEntry child = new(Guid.NewGuid(), "Child", ConnectionType.Rdp, "host", overrides: Profile(null));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [child], Profile(reference));
        ConnectionDocument file = new(Guid.NewGuid(), "File", [group]);
        ConnectionWorkspace workspace = new([file], globalProfiles: [profile]);

        Assert.Empty(workspace.FindMissingProfiles());
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(reference));
        ConnectionWorkspace closed = new([], globalProfiles: [profile]);
        ConnectionWorkspace deleted = closed.DeleteProfile(reference);
        Assert.Empty(deleted.GlobalProfiles);
        ConnectionWorkspace reopened = new([file], globalProfiles: deleted.GlobalProfiles);
        Assert.Single(reopened.FindMissingProfiles());
    }

    [Fact]
    public void FileProfilesAreScopedAndUnusedProfilesCanBeDeleted()
    {
        Guid firstId = Guid.NewGuid();
        CredentialProfile profile = new(Guid.NewGuid(), "Profile");
        ProfileReference local = new(profile.Id, firstId);
        ConnectionDocument first = new(firstId, "First", [], profiles: [profile]);
        ConnectionDocument second = new(Guid.NewGuid(), "Second", [], Profile(local));
        ConnectionWorkspace workspace = new([first, second], globalProfiles: [new CredentialProfile(profile.Id, "Global")]);
        Assert.Single(workspace.FindMissingProfiles());
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(local));

        ConnectionWorkspace withoutReference = new([first], globalProfiles: workspace.GlobalProfiles);
        ConnectionWorkspace deleted = withoutReference.DeleteProfile(local);
        Assert.Empty(deleted.Files[0].Profiles);
        Assert.Single(deleted.GlobalProfiles);
        Assert.Single(withoutReference.Files[0].Profiles);
    }

    [Fact]
    public void SectionProfileReferencesAreCheckedForScopeAndDeletion()
    {
        Guid fileId = Guid.NewGuid();
        CredentialProfile profile = new(Guid.NewGuid(), "Gateway");
        ProfileReference reference = new(profile.Id, fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host",
            new([new ProfileSection(reference)]));
        ConnectionDocument file = new(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])], profiles: [profile]);
        ConnectionWorkspace workspace = new([file]);
        Assert.Empty(workspace.FindMissingProfiles());
        Assert.Throws<InvalidOperationException>(() => workspace.DeleteProfile(reference));
        ConnectionWorkspace missing = new([new ConnectionDocument(fileId, "File", file.Groups)]);
        Assert.Equal(reference, Assert.Single(missing.FindMissingProfiles()).Reference);
        Assert.Throws<ArgumentException>(() => new ConnectionWorkspace([], new([new ProfileSection(reference)])));
    }

    [Fact]
    public void SnapshotsCopyCollectionsAndRejectDuplicates()
    {
        DisplaySettings original = new("original");
        SettingsSection[] sections = [original];
        SettingsOverrides settings = new(sections);
        sections[0] = new DisplaySettings("changed");
        Assert.Same(original, settings.GetSection<DisplaySettings>());
        Assert.Throws<NotSupportedException>(() => ((IList<SettingsSection>)settings.Sections).Add(new UnsetSettings()));
        Assert.Throws<ArgumentException>(() => new SettingsOverrides([original, new DisplaySettings("duplicate")]));
        Assert.Throws<ArgumentNullException>(() => new SettingsOverrides([null!]));
        ConnectionDocument file = new(Guid.NewGuid(), "File", []);
        Assert.Throws<ArgumentException>(() => new ConnectionWorkspace([file, file]));
        CredentialProfile profile = new(Guid.NewGuid(), "Profile");
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [], profiles: [profile, profile]));
        Assert.Throws<ArgumentException>(() => new ConnectionWorkspace([], Profile(new ProfileReference(Guid.NewGuid(), Guid.NewGuid()))));
    }
}
