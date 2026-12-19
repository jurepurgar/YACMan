using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class ConnectionEditingTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManEditingTests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();
    private readonly Protector protector = new();

    public ConnectionEditingTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void FileDisplayNameEditsPersistIndependentlyOfPathAndPreserveContents()
    {
        string path = Path.Combine(directory, "connections.json");
        string copyPath = Path.Combine(directory, "another-path.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        Guid fileId = Guid.NewGuid();
        ConnectionGroup group = new(Guid.NewGuid(), "Group", []);
        CredentialProfile profile = new(Guid.NewGuid(), "Profile");
        SettingsOverrides settings = new([new RdpConnectionSettings(3391)]);
        ConnectionDocument original = new(fileId, "Original", [group], settings, [profile]);
        storage.SaveConnection(path, new(original, []));
        session.Open(path);
        original = Assert.Single(session.Files).Document;

        Assert.Same(original, ConnectionDocumentEditor.EditFile(original, original.Name, original.Overrides));
        Assert.Throws<ArgumentException>(() => ConnectionDocumentEditor.EditFile(original, " ", original.Overrides));
        ConnectionDocument renamed = ConnectionDocumentEditor.EditFile(original, "Display name", original.Overrides);
        Assert.Equal(original.Id, renamed.Id);
        Assert.Same(original.Overrides, renamed.Overrides);
        Assert.Same(Assert.Single(original.Groups), Assert.Single(renamed.Groups));
        Assert.Same(Assert.Single(original.Profiles), Assert.Single(renamed.Profiles));
        session.UpdateDocument(renamed);
        Assert.True(session.IsDirty(fileId));
        Assert.Equal("Original", storage.LoadConnection(path).Document.Name);
        Assert.Throws<InvalidOperationException>(() => session.Close(fileId));
        session.Save(fileId);
        Assert.False(session.IsDirty(fileId));
        Assert.Equal("Display name", storage.LoadConnection(path).Document.Name);
        session.SaveAs(fileId, copyPath);
        Assert.Equal("Display name", storage.LoadConnection(copyPath).Document.Name);
        session.Close(fileId);
        Assert.Empty(session.Files);
        Assert.True(File.Exists(copyPath));
        session.Open(copyPath);
        Assert.Equal("Display name", Assert.Single(session.Files).Document.Name);
    }

    [Fact]
    public void EditsRebuildOnlyAncestorsAndEnforceGroupKinds()
    {
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server");
        ConnectionGroup leaf = new(Guid.NewGuid(), "Leaf", [entry]);
        ConnectionGroup middle = new(Guid.NewGuid(), "Branch", [], groups: [leaf]);
        ConnectionGroup root = new(Guid.NewGuid(), "Branch", [], groups: [middle]);
        ConnectionGroup other = new(Guid.NewGuid(), "Other", []);
        ConnectionDocument original = new(Guid.NewGuid(), "File", [root, other]);
        ConnectionDocument renamed = ConnectionDocumentEditor.RenameGroup(original, leaf.Id, "Renamed");
        Assert.Equal("Leaf", original.FindGroup(leaf.Id).Name);
        Assert.Equal("Renamed", renamed.FindGroup(leaf.Id).Name);
        Assert.Same(other, renamed.FindGroup(other.Id));
        Assert.NotSame(root, renamed.FindGroup(root.Id));
        renamed = ConnectionDocumentEditor.EditGroup(renamed, middle.Id, "Updated branch", new([new RdpConnectionSettings(3392)]), GroupColor.Blue);
        Assert.Equal(leaf.Id, Assert.Single(renamed.FindGroup(middle.Id).Groups).Id);
        Assert.Equal(entry.Id, renamed.FindEntry(entry.Id).Id);
        ConnectionDocument edited = ConnectionDocumentEditor.EditEntry(renamed, leaf.Id, entry.Id, "New", "new-host", SettingsOverrides.Empty);
        Assert.Equal("new-host", edited.FindEntry(entry.Id).Host);
        Assert.Equal("server", original.FindEntry(entry.Id).Host);
        ConnectionGroup added = new(Guid.NewGuid(), "Added", []);
        ConnectionDocument withGroup = ConnectionDocumentEditor.AddGroup(edited, added, middle.Id);
        Assert.Equal(middle.Id, withGroup.GetParentGroupId(added.Id));
        Assert.Throws<ArgumentException>(() => ConnectionDocumentEditor.AddEntry(withGroup, middle.Id, new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "server")));
        Assert.Throws<ArgumentException>(() => ConnectionDocumentEditor.AddGroup(withGroup, added, leaf.Id));
        Assert.Throws<KeyNotFoundException>(() => ConnectionDocumentEditor.DeleteGroup(withGroup, added.Id, root.Id));
        ConnectionDocument deleted = ConnectionDocumentEditor.DeleteGroup(withGroup, leaf.Id, middle.Id);
        Assert.Throws<KeyNotFoundException>(() => deleted.FindEntry(entry.Id));
        Assert.Same(entry, original.FindEntry(entry.Id));
        Assert.Same(added, deleted.FindGroup(added.Id));
    }

    [Fact]
    public void GlobalRdpDefaultsPersistAndApplyToInheritingConnections()
    {
        string globalPath = Path.Combine(directory, "global.json");
        string filePath = Path.Combine(directory, "connections.json");
        Guid fileId = Guid.NewGuid();
        ConnectionEntry inherited = new(Guid.NewGuid(), "Inherited", ConnectionType.Rdp, "host");
        ConnectionEntry overridden = new(Guid.NewGuid(), "Override", ConnectionType.Rdp, "host", new([new RdpConnectionSettings(3395)]));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [inherited, overridden]);
        storage.SaveConnection(filePath, new(new ConnectionDocument(fileId, "File", [group]), []));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        session.Open(filePath);
        SecretReference reference = new(Guid.NewGuid());
        ProfileSelection credentials = new(null, reference);
        session.UpdateGlobalSettings(new(credentials: credentials), [new(reference, SecretKind.UsernamePassword, "Global")]);

        RdpConnectionSettings connection = new(3391);
        RdpSecuritySettings security = new(RdpServerAuthentication.DoNotConnect, false, false, RdpCredentialProtection.None);
        session.UpdateGlobalSettings(new([connection, security], credentials));
        Assert.False(session.IsDirty(fileId));
        Assert.Equal(SettingsSourceKind.Global, session.Workspace.ResolveSection<RdpConnectionSettings>(fileId, inherited.Id)!.Source.Kind);
        Assert.Equal(3391, session.Workspace.ResolveSection<RdpConnectionSettings>(fileId, inherited.Id)!.Value.Port);
        Assert.Equal(3395, session.Workspace.ResolveSection<RdpConnectionSettings>(fileId, overridden.Id)!.Value.Port);
        Assert.Equal(reference, session.Workspace.ResolveCredentials(fileId, inherited.Id)!.Value.DirectSecret);

        GlobalData saved = storage.LoadApplication(globalPath).Settings;
        Assert.Equal(3391, saved.Defaults.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Equal(security, saved.Defaults.GetSection<RdpSecuritySettings>());
        Assert.Equal(reference, saved.Defaults.Credentials!.DirectSecret);
        Assert.Equal(reference, Assert.Single(saved.Secrets).Reference);
        using SecretStore reopenedSecrets = new([protector], protector);
        WorkspaceSession reopened = WorkspaceSession.Load(globalPath, storage, reopenedSecrets);
        Assert.Equal(3391, reopened.Workspace.ResolveSection<RdpConnectionSettings>(fileId, inherited.Id)!.Value.Port);
    }

    [Fact]
    public void EditsRoundTripAndPreserveSettingsProfilesNotesAndSecrets()
    {
        string path = Path.Combine(directory, "file.json");
        Guid fileId = Guid.NewGuid();
        CredentialProfile profile = new(Guid.NewGuid(), "Profile");
        SettingsOverrides fileSettings = new([new RdpConnectionSettings(3391)]);
        SettingsOverrides groupSettings = new([new RdpConnectionSettings(3392)]);
        SettingsOverrides entrySettings = new([new RdpConnectionSettings(3393)]);
        ConnectionEntry entry = new(Guid.NewGuid(), "Old", ConnectionType.Rdp, "old", entrySettings, "keep notes");
        ConnectionGroup group = new(Guid.NewGuid(), "Old group", [entry], groupSettings);
        ConnectionDocument original = new(fileId, "File", [group], fileSettings, [profile]);
        ProtectedSecret secret = new(new(Guid.NewGuid(), fileId), SecretKind.GatewayToken, "Token", "provider", [1, 2, 3]);
        storage.SaveConnection(path, new(original, [secret]));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        ConnectionDocument document = Assert.Single(session.Files).Document;
        document = ConnectionDocumentEditor.RenameGroup(document, group.Id, "Renamed");
        document = ConnectionDocumentEditor.EditEntry(document, group.Id, entry.Id, "Server", ConnectionType.Ssh, "new-host");
        ConnectionGroup added = new(Guid.NewGuid(), "Added", []);
        document = ConnectionDocumentEditor.AddGroup(document, added);
        ConnectionEntry addedEntry = new(Guid.NewGuid(), "Other", ConnectionType.Rdp, "other-host");
        document = ConnectionDocumentEditor.AddEntry(document, added.Id, addedEntry);
        session.UpdateDocument(document);
        Assert.True(session.IsDirty(fileId));
        Assert.Equal("Old group", Assert.Single(storage.LoadConnection(path).Document.Groups).Name);
        session.Save(fileId);
        Assert.False(session.IsDirty(fileId));
        ConnectionFileData loaded = storage.LoadConnection(path);
        Assert.Equal(3391, loaded.Document.Overrides.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Equal(profile.Id, Assert.Single(loaded.Document.Profiles).Id);
        ConnectionGroup savedGroup = loaded.Document.Groups[0];
        Assert.Equal("Renamed", savedGroup.Name);
        Assert.Equal(3392, savedGroup.Overrides.GetSection<RdpConnectionSettings>()!.Port);
        ConnectionEntry saved = Assert.Single(savedGroup.Entries);
        Assert.Equal(entry.Id, saved.Id);
        Assert.Equal("Server", saved.Name);
        Assert.Equal("new-host", saved.Host);
        Assert.Equal(ConnectionType.Ssh, saved.ConnectionType);
        Assert.Equal("keep notes", saved.Notes);
        Assert.Equal(3393, saved.Overrides.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Equal(addedEntry.Id, Assert.Single(loaded.Document.Groups[1].Entries).Id);
        Assert.Equal("provider", Assert.Single(loaded.Secrets).ProviderId);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(loaded.Secrets).GetCiphertext());
        document = ConnectionDocumentEditor.DeleteEntry(loaded.Document, added.Id, addedEntry.Id);
        document = ConnectionDocumentEditor.DeleteGroup(document, group.Id);
        session.UpdateDocument(document);
        session.Save(fileId);
        Assert.Empty(Assert.Single(storage.LoadConnection(path).Document.Groups).Entries);
    }

    [Fact]
    public void DirtyFileRequiresExplicitDiscardAndFailedSaveKeepsChanges()
    {
        string path = Path.Combine(directory, "file.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Create(path);
        ConnectionDocument document = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.AddGroup(document, new(Guid.NewGuid(), "Group", [])));
        Assert.Throws<InvalidOperationException>(() => session.Close(document.Id));
        const string future = "{\"version\":3,\"kind\":\"connections\"}";
        File.WriteAllText(path, future);
        Assert.Throws<UnsupportedFileVersionException>(() => session.Save(document.Id));
        Assert.True(session.IsDirty(document.Id));
        Assert.Equal(future, File.ReadAllText(path));
        session.Close(document.Id, discardChanges: true);
        Assert.Empty(session.Files);
    }

    [Fact]
    public void DirtyStateIsIndependentAndDiscardDoesNotSave()
    {
        string firstPath = Path.Combine(directory, "first.json");
        string secondPath = Path.Combine(directory, "second.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Create(firstPath);
        session.Create(secondPath);
        ConnectionDocument first = session.Files[0].Document;
        ConnectionDocument second = session.Files[1].Document;
        session.UpdateDocument(ConnectionDocumentEditor.AddGroup(first, new(Guid.NewGuid(), "First group", [])));
        session.UpdateDocument(ConnectionDocumentEditor.AddGroup(second, new(Guid.NewGuid(), "Second group", [])));
        session.Save(first.Id);
        Assert.False(session.IsDirty(first.Id));
        Assert.True(session.IsDirty(second.Id));
        session.Close(second.Id, discardChanges: true);
        Assert.Empty(storage.LoadConnection(secondPath).Document.Groups);
        Assert.Equal("First group", Assert.Single(storage.LoadConnection(firstPath).Document.Groups).Name);
    }

    [Fact]
    public void SaveAsClearsDirtyAndNoOpEditRemainsClean()
    {
        string path = Path.Combine(directory, "file.json");
        string copy = Path.Combine(directory, "copy.json");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        ConnectionDocument document = new(Guid.NewGuid(), "File", [group]);
        storage.SaveConnection(path, new(document, []));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        document = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditEntry(document, group.Id, entry.Id, "Server", ConnectionType.Rdp, "host"));
        Assert.False(session.IsDirty(document.Id));
        session.UpdateDocument(ConnectionDocumentEditor.AddGroup(document, new(Guid.NewGuid(), "New", [])));
        session.SaveAs(document.Id, copy);
        Assert.False(session.IsDirty(document.Id));
        Assert.Equal(2, storage.LoadConnection(copy).Document.Groups.Count);
        session.Close(document.Id);
    }

    [Fact]
    public void InvalidEditDoesNotChangeDocumentOrDirtyState()
    {
        string path = Path.Combine(directory, "file.json");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", []);
        ConnectionDocument document = new(Guid.NewGuid(), "File", [group]);
        storage.SaveConnection(path, new(document, []));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        document = Assert.Single(session.Files).Document;
        Assert.Throws<ArgumentException>(() => ConnectionDocumentEditor.RenameGroup(document, group.Id, " "));
        Assert.Throws<KeyNotFoundException>(() => ConnectionDocumentEditor.DeleteEntry(document, group.Id, Guid.NewGuid()));
        Assert.Throws<KeyNotFoundException>(() => ConnectionDocumentEditor.AddEntry(document, Guid.NewGuid(), new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host")));
        Assert.False(session.IsDirty(document.Id));
        Assert.Single(Assert.Single(session.Files).Document.Groups);
    }

    [Fact]
    public void SettingsEditsPreserveChildrenTypeNotesAndOtherScopes()
    {
        CredentialProfile profile = new(Guid.NewGuid(), "Profile");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Ssh, "host", notes: "notes");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        ConnectionDocument original = new(Guid.NewGuid(), "File", [group], profiles: [profile]);
        SettingsOverrides groupSettings = new([new RdpConnectionSettings(3391)]);
        SettingsOverrides entrySettings = new([new RdpConnectionSettings(3392)]);

        ConnectionDocument changed = ConnectionDocumentEditor.EditGroup(original, group.Id, "Renamed", groupSettings);
        changed = ConnectionDocumentEditor.EditEntry(changed, group.Id, entry.Id, "Renamed server", "new-host", entrySettings);
        ConnectionGroup savedGroup = Assert.Single(changed.Groups);
        ConnectionEntry savedEntry = Assert.Single(savedGroup.Entries);
        Assert.Equal(group.Id, savedGroup.Id);
        Assert.Same(groupSettings, savedGroup.Overrides);
        Assert.Equal(entry.Id, savedEntry.Id);
        Assert.Equal(ConnectionType.Ssh, savedEntry.ConnectionType);
        Assert.Equal("notes", savedEntry.Notes);
        Assert.Same(entrySettings, savedEntry.Overrides);
        Assert.Same(profile, Assert.Single(changed.Profiles));
        Assert.Equal("Group", Assert.Single(original.Groups).Name);
        Assert.Same(changed, ConnectionDocumentEditor.EditGroup(changed, group.Id, savedGroup.Name, savedGroup.Overrides));
        Assert.Same(changed, ConnectionDocumentEditor.EditEntry(changed, group.Id, entry.Id, savedEntry.Name, savedEntry.Host, savedEntry.Overrides));
    }

    [Fact]
    public void GroupColorSurvivesEditsAndSaveAndCanBeCleared()
    {
        string path = Path.Combine(directory, "color.json");
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], color: GroupColor.Blue);
        ConnectionDocument document = new(Guid.NewGuid(), "File", [group]);
        storage.SaveConnection(path, new(document, []));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        document = Assert.Single(session.Files).Document;
        document = ConnectionDocumentEditor.RenameGroup(document, group.Id, "Renamed");
        document = ConnectionDocumentEditor.EditGroup(document, group.Id, "Renamed", group.Overrides);
        ConnectionEntry other = new(Guid.NewGuid(), "Other", ConnectionType.Ssh, "host");
        document = ConnectionDocumentEditor.AddEntry(document, group.Id, other);
        document = ConnectionDocumentEditor.EditEntry(document, group.Id, other.Id, "Updated", ConnectionType.Rdp, "host");
        document = ConnectionDocumentEditor.EditEntry(document, group.Id, other.Id, "Updated again", "host", SettingsOverrides.Empty);
        document = ConnectionDocumentEditor.DeleteEntry(document, group.Id, other.Id);
        Assert.Equal(GroupColor.Blue, Assert.Single(document.Groups).Color);
        session.UpdateDocument(document);
        session.Save(document.Id);
        document = storage.LoadConnection(path).Document;
        Assert.Equal(GroupColor.Blue, Assert.Single(document.Groups).Color);
        Assert.Contains("\"color\": \"Blue\"", File.ReadAllText(path));
        document = ConnectionDocumentEditor.EditGroup(document, group.Id, "Renamed", Assert.Single(document.Groups).Overrides, null);
        session.UpdateDocument(document);
        Assert.True(session.IsDirty(document.Id));
        session.Save(document.Id);
        Assert.Null(Assert.Single(storage.LoadConnection(path).Document.Groups).Color);
        Assert.DoesNotContain("\"color\"", File.ReadAllText(path));
    }

    [Fact]
    public void AllGroupColorPresetsRoundTrip()
    {
        GroupColor[] colors = Enum.GetValues<GroupColor>();
        ConnectionGroup[] groups = [.. colors.Select(color => new ConnectionGroup(Guid.NewGuid(), color.ToString(), [], color: color))];
        ConnectionDocument document = new(Guid.NewGuid(), "File", groups);
        string path = Path.Combine(directory, "palette.json");

        storage.SaveConnection(path, new(document, []));

        Assert.Equal(colors, storage.LoadConnection(path).Document.Groups.Select(group => group.Color!.Value));
    }

    [Fact]
    public void DirectCredentialsRoundTripAndFailedSaveKeepsBothSecrets()
    {
        string path = Path.Combine(directory, "private.json");
        Guid fileId = Guid.NewGuid();
        SecretReference first = new(Guid.NewGuid(), fileId);
        SecretReference second = new(Guid.NewGuid(), fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", new(credentials: new(null, first)));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        ConnectionDocument document = new(fileId, "File", [group]);
        ProtectedSecret oldSecret = new(first, SecretKind.UsernamePassword, "Old", "test", [1, 2], "user");
        storage.SaveConnection(path, new(document, [oldSecret]));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        Assert.Equal(first, session.Workspace.ResolveCredentials(fileId, entry.Id)!.Value.DirectSecret);
        Assert.Throws<InvalidOperationException>(() => session.Workspace.ResolveProfile(fileId, entry.Id));
        document = Assert.Single(session.Files).Document;
        document = ConnectionDocumentEditor.EditEntry(document, group.Id, entry.Id, "Server", "host", new(credentials: new(null, second)));
        ProtectedSecret replacement = new(second, SecretKind.UsernamePassword, "New", username: "new user");
        session.UpdateDocument(document, [replacement]);
        Assert.Equal(2, secrets.Snapshot().Count);
        string saved = File.ReadAllText(path);
        File.WriteAllText(path, "{\"version\":3,\"kind\":\"connections\"}");
        Assert.Throws<UnsupportedFileVersionException>(() => session.Save(fileId));
        Assert.True(session.IsDirty(fileId));
        Assert.Equal(2, secrets.Snapshot().Count);
        File.WriteAllText(path, saved);
        session.Save(fileId);
        Assert.Equal(second, Assert.Single(secrets.Snapshot()).Reference);
        ConnectionFileData loaded = storage.LoadConnection(path);
        Assert.Equal(second, Assert.Single(Assert.Single(loaded.Document.Groups).Entries).Overrides.Credentials!.DirectSecret);
        Assert.True(Assert.Single(loaded.Secrets).IsMemoryOnly);
        Assert.Equal("new user", Assert.Single(loaded.Secrets).Username);
    }

    [Fact]
    public void DiscardingDirectCredentialChangesLeavesSavedFileUnchanged()
    {
        string path = Path.Combine(directory, "discard.json");
        Guid fileId = Guid.NewGuid();
        SecretReference first = new(Guid.NewGuid(), fileId);
        SecretReference second = new(Guid.NewGuid(), fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", new(credentials: new(null, first)));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        ConnectionDocument document = new(fileId, "File", [group]);
        storage.SaveConnection(path, new(document, [new(first, SecretKind.UsernamePassword, "Old", "test", [1])]));
        string original = File.ReadAllText(path);
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        document = ConnectionDocumentEditor.EditEntry(Assert.Single(session.Files).Document, group.Id, entry.Id,
            "Server", "host", new(credentials: new(null, second)));
        session.UpdateDocument(document, [new(second, SecretKind.UsernamePassword, "New")]);
        session.Close(fileId, discardChanges: true);
        Assert.Empty(secrets.Snapshot());
        Assert.Equal(original, File.ReadAllText(path));
        session.Open(path);
        Assert.Equal(first, session.Workspace.ResolveCredentials(fileId, entry.Id)!.Value.DirectSecret);
        Assert.Equal(first, Assert.Single(secrets.Snapshot()).Reference);
    }

    [Fact]
    public void DirectCredentialsAreValidAtEveryLevelButMustMatchTheirScope()
    {
        Guid fileId = Guid.NewGuid();
        SecretReference direct = new(Guid.NewGuid(), fileId);
        SettingsOverrides settings = new(credentials: new(null, direct));
        Assert.Throws<ArgumentException>(() => new ProfileSelection(new(Guid.NewGuid()), direct));
        Assert.Throws<ArgumentException>(() => new ConnectionWorkspace([], settings));
        _ = new ConnectionWorkspace([], new(credentials: new(null, new(Guid.NewGuid()))));
        _ = new ConnectionDocument(fileId, "File", [], settings);
        _ = new ConnectionDocument(fileId, "File", [new(Guid.NewGuid(), "Group", [], settings)]);
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [], settings));
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [new(Guid.NewGuid(), "Group", [], settings)]));
        ConnectionEntry foreign = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", settings);
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(Guid.NewGuid(), "File", [new(Guid.NewGuid(), "Group", [foreign])]));
    }

    [Fact]
    public void DeletingGroupRemovesOnlyUnreferencedDirectSecretsOnSaveAs()
    {
        string path = Path.Combine(directory, "source.json");
        string target = Path.Combine(directory, "copy.json");
        Guid fileId = Guid.NewGuid();
        SecretReference privateRef = new(Guid.NewGuid(), fileId);
        SecretReference sharedRef = new(Guid.NewGuid(), fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", new(credentials: new(null, privateRef)));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        CredentialProfile profile = new(Guid.NewGuid(), "Profile", sharedRef);
        ConnectionDocument document = new(fileId, "File", [group], profiles: [profile]);
        storage.SaveConnection(path, new(document, [new(privateRef, SecretKind.UsernamePassword, "Private"), new(sharedRef, SecretKind.UsernamePassword, "Shared")]));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        session.UpdateDocument(ConnectionDocumentEditor.DeleteGroup(Assert.Single(session.Files).Document, group.Id));
        Assert.Equal(2, secrets.Snapshot().Count);
        session.SaveAs(fileId, target);
        Assert.Equal(sharedRef, Assert.Single(secrets.Snapshot()).Reference);
        Assert.Equal(sharedRef, Assert.Single(storage.LoadConnection(target).Secrets).Reference);
        Assert.Equal(2, storage.LoadConnection(path).Secrets.Count);
        Assert.False(session.IsDirty(fileId));
    }

    [Fact]
    public void InvalidNewSecretDoesNotUpdateDocumentOrRegisterARecord()
    {
        string path = Path.Combine(directory, "invalid-secret.json");
        Guid fileId = Guid.NewGuid();
        SecretReference direct = new(Guid.NewGuid(), fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host", new(credentials: new(null, direct)));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", []);
        storage.SaveConnection(path, new(new ConnectionDocument(fileId, "File", [group]), []));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        ConnectionDocument before = Assert.Single(session.Files).Document;
        ConnectionDocument after = ConnectionDocumentEditor.AddEntry(before, group.Id, entry);
        Assert.Throws<ArgumentException>(() => session.UpdateDocument(after, [new(direct, SecretKind.GatewayToken, "Wrong kind")]));
        Assert.Same(before, Assert.Single(session.Files).Document);
        Assert.Empty(secrets.Snapshot());
        Assert.False(session.IsDirty(fileId));
    }

    [Fact]
    public void FileRdpEditsPersistAndInheritUnlessOverridden()
    {
        string path = Path.Combine(directory, "file-rdp.json");
        Guid fileId = Guid.NewGuid();
        ConnectionEntry inherited = new(Guid.NewGuid(), "Inherited", ConnectionType.Rdp, "host");
        ConnectionEntry overridden = new(Guid.NewGuid(), "Override", ConnectionType.Rdp, "host", new([new RdpConnectionSettings(3395)]));
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [inherited, overridden]);
        ConnectionDocument file = new(fileId, "File", [group]);
        storage.SaveConnection(path, new(file, []));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);

        ConnectionDocument original = Assert.Single(session.Files).Document;
        RdpConnectionSettings connection = new(3391);
        RdpSecuritySettings security = new(RdpServerAuthentication.DoNotConnect, false, false, RdpCredentialProtection.None);
        session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(original, new([connection, security])));
        Assert.True(session.IsDirty(fileId));
        Assert.Same(connection, session.Workspace.ResolveSection<RdpConnectionSettings>(fileId, inherited.Id)!.Value);
        Assert.Equal(SettingsSourceKind.File, session.Workspace.ResolveSection<RdpConnectionSettings>(fileId, inherited.Id)!.Source.Kind);
        Assert.Equal(3395, session.Workspace.ResolveSection<RdpConnectionSettings>(fileId, overridden.Id)!.Value.Port);
        Assert.Same(security, session.Workspace.ResolveSection<RdpSecuritySettings>(fileId, overridden.Id)!.Value);

        session.Save(fileId);
        ConnectionDocument loaded = storage.LoadConnection(path).Document;
        Assert.Equal(3391, loaded.Overrides.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Equal(security, loaded.Overrides.GetSection<RdpSecuritySettings>());
        ConnectionWorkspace reopened = new([loaded]);
        Assert.Equal(3391, reopened.ResolveSection<RdpConnectionSettings>(fileId, inherited.Id)!.Value.Port);
        Assert.Equal(3395, reopened.ResolveSection<RdpConnectionSettings>(fileId, overridden.Id)!.Value.Port);
    }

    [Fact]
    public void FileAndGroupCredentialEditsPersistAndResolveAtNearestLevel()
    {
        string path = Path.Combine(directory, "credentials.json");
        Guid fileId = Guid.NewGuid();
        CredentialProfile fileProfile = new(Guid.NewGuid(), "File profile");
        CredentialProfile groupProfile = new(Guid.NewGuid(), "Group profile");
        ProfileReference fileReference = new(fileProfile.Id, fileId);
        ProfileReference groupReference = new(groupProfile.Id, fileId);
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], new([new RdpConnectionSettings(3392)]));
        ConnectionDocument initial = new(fileId, "File", [group], new([new RdpConnectionSettings(3391)]), [fileProfile, groupProfile]);
        storage.SaveConnection(path, new(initial, []));
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Open(path);
        ConnectionDocument document = Assert.Single(session.Files).Document;
        Assert.Same(document, ConnectionDocumentEditor.EditFileSettings(document, document.Overrides));
        session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(document, new(document.Overrides.Sections, new(fileReference))));
        Assert.True(session.IsDirty(fileId));
        Assert.Equal(fileReference, session.Workspace.ResolveCredentials(fileId, entry.Id)!.Value.Reference);
        Assert.Equal(SettingsSourceKind.File, session.Workspace.ResolveCredentials(fileId, entry.Id)!.Source.Kind);
        document = Assert.Single(session.Files).Document;
        SettingsOverrides groupSettings = new(group.Overrides.Sections, new(groupReference));
        session.UpdateDocument(ConnectionDocumentEditor.EditGroup(document, group.Id, group.Name, groupSettings));
        Assert.Equal(groupReference, session.Workspace.ResolveCredentials(fileId, entry.Id)!.Value.Reference);
        Assert.Equal(group.Id, session.Workspace.ResolveCredentials(fileId, entry.Id)!.Source.NodeId);
        session.Save(fileId);
        ConnectionFileData loaded = storage.LoadConnection(path);
        Assert.Equal(fileReference, loaded.Document.Overrides.Credentials!.Reference);
        Assert.Equal(groupReference, Assert.Single(loaded.Document.Groups).Overrides.Credentials!.Reference);
        Assert.Equal(3391, loaded.Document.Overrides.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Equal(3392, Assert.Single(loaded.Document.Groups).Overrides.GetSection<RdpConnectionSettings>()!.Port);
        Assert.Equal(2, loaded.Document.Profiles.Count);
        Assert.Equal(entry.Id, Assert.Single(Assert.Single(loaded.Document.Groups).Entries).Id);
        document = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditGroup(document, group.Id, group.Name, new(groupSettings.Sections, new(null))));
        Assert.Null(session.Workspace.ResolveCredentials(fileId, entry.Id)!.Value.Reference);
        session.Close(fileId, discardChanges: true);
        Assert.Equal(groupReference, Assert.Single(storage.LoadConnection(path).Document.Groups).Overrides.Credentials!.Reference);
    }

    [Fact]
    public void FileAndGroupDirectSecretsInheritRoundTripAndCleanUpAfterSave()
    {
        string path = Path.Combine(directory, "direct-levels.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Create(path);
        ConnectionDocument file = Assert.Single(session.Files).Document;
        ConnectionEntry entry = new(Guid.NewGuid(), "Server", ConnectionType.Rdp, "host");
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry]);
        session.UpdateDocument(ConnectionDocumentEditor.AddGroup(file, group));
        SecretReference fileRef = new(Guid.NewGuid(), file.Id);
        file = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file, new(credentials: new(null, fileRef))),
            [new(fileRef, SecretKind.UsernamePassword, "File account")]);
        Assert.Equal(fileRef, session.Workspace.ResolveCredentials(file.Id, entry.Id)!.Value.DirectSecret);
        SecretReference groupRef = new(Guid.NewGuid(), file.Id);
        file = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditGroup(file, group.Id, group.Name,
            new(credentials: new(null, groupRef, new("example.org", false)))),
            [new(groupRef, SecretKind.UsernamePassword, "LAPS lookup", "test", [1, 2])]);
        Assert.Equal(groupRef, session.Workspace.ResolveCredentials(file.Id, entry.Id)!.Value.DirectSecret);
        session.Save(file.Id);
        ConnectionFileData loaded = storage.LoadConnection(path);
        Assert.Equal(fileRef, loaded.Document.Overrides.Credentials!.DirectSecret);
        Assert.Equal("example.org", Assert.Single(loaded.Document.Groups).Overrides.Credentials!.Laps!.Domain);
        Assert.Equal(2, loaded.Secrets.Count);
        file = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditGroup(file, group.Id, group.Name, SettingsOverrides.Empty));
        Assert.Equal(2, secrets.Snapshot().Count);
        session.Save(file.Id);
        Assert.Equal(fileRef, Assert.Single(secrets.Snapshot()).Reference);
        Assert.Equal(fileRef, session.Workspace.ResolveCredentials(file.Id, entry.Id)!.Value.DirectSecret);
    }

    [Fact]
    public void LapsSettingsValidateIdentityAndRoundTripCurrentAccount()
    {
        Assert.Null(new LapsSettings(" ", true).Domain);
        Assert.Throws<ArgumentException>(() => new ProfileSelection(null, laps: new("example.org", false)));
        Assert.Throws<ArgumentException>(() => new ProfileSelection(null, new(Guid.NewGuid()), new("example.org", true)));
        string path = Path.Combine(directory, "global-laps.json");
        SettingsOverrides settings = new(credentials: new(null, laps: new("example.org", true)));
        storage.SaveApplication(path, new(new(settings, [], []), new([])));
        ProfileSelection loaded = storage.LoadApplication(path).Settings.Defaults.Credentials!;
        Assert.Equal("example.org", loaded.Laps!.Domain);
        Assert.True(loaded.Laps.UseCurrentAccount);
        Assert.Null(loaded.DirectSecret);

        SettingsOverrides noDomain = new(credentials: new(null, laps: new(null, true)));
        storage.SaveApplication(path, new(new(noDomain, [], []), new([])));
        Assert.Null(storage.LoadApplication(path).Settings.Defaults.Credentials!.Laps!.Domain);
    }

    private sealed class Protector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }
}
