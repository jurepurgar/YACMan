using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class CredentialProfileManagementTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManProfileTests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();
    private readonly Protector protector = new();

    public CredentialProfileManagementTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void GlobalEditsUpdateAllConsumersAndDeletionIsBlockedUntilUnreferenced()
    {
        string globalPath = Path.Combine(directory, "global.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, secrets);
        Guid profileId = Guid.NewGuid();
        SecretReference first = new(Guid.NewGuid());
        session.SaveProfile(null, new(profileId, "Shared", first), new(first, SecretKind.UsernamePassword, "Shared"));
        session.Create(Path.Combine(directory, "one.json"));
        session.Create(Path.Combine(directory, "two.json"));
        foreach (var file in session.Files.ToArray())
        {
            session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file.Document,
                new(credentials: new(new(profileId)))));
        }

        session.CaptureSession = () => new([], treeWidth: 375);
        SecretReference second = new(Guid.NewGuid());
        session.SaveProfile(null, new(profileId, "Renamed", second, new("example.org", false)),
            new(second, SecretKind.UsernamePassword, "Lookup", "test", [9]));
        Assert.Equal(375, storage.LoadApplication(globalPath).Session.TreeWidth);
        Assert.Equal(2, storage.LoadApplication(globalPath).Session.OpenFiles.Count);
        foreach (var file in session.Files)
        {
            CredentialProfile effective = session.Workspace.ResolveProfile(file.Document.Id, null)!;
            Assert.Equal("Renamed", effective.Name);
            Assert.Equal(second, effective.Secret);
            Assert.Equal("example.org", effective.Laps!.Domain);
        }
        Assert.Throws<InvalidOperationException>(() => session.DeleteProfile(new(profileId)));
        Assert.Equal(second, Assert.Single(storage.LoadApplication(globalPath).Settings.Secrets).Reference);
        Assert.Equal(second, Assert.Single(secrets.Snapshot()).Reference);
    }

    [Fact]
    public void FileProfileReplacementRetainsOldSecretUntilSuccessfulSaveAndDiscardRestoresIt()
    {
        string path = Path.Combine(directory, "file.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Create(path);
        Guid fileId = Assert.Single(session.Files).Document.Id, profileId = Guid.NewGuid();
        SecretReference first = new(Guid.NewGuid(), fileId);
        session.SaveProfile(fileId, new(profileId, "First", first), new(first, SecretKind.UsernamePassword, "First", "test", [1]));
        session.Save(fileId);
        session.SaveProfile(fileId, new(profileId, "First", first));
        Assert.False(session.IsDirty(fileId));
        SecretReference second = new(Guid.NewGuid(), fileId);
        session.SaveProfile(fileId, new(profileId, "Second", second), new(second, SecretKind.UsernamePassword, "Second"));
        Assert.True(session.IsDirty(fileId));
        Assert.Equal(2, secrets.Snapshot().Count);
        Assert.Equal(first, Assert.Single(storage.LoadConnection(path).Secrets).Reference);
        session.Close(fileId, discardChanges: true);
        session.Open(path);
        Assert.Equal(first, Assert.Single(secrets.Snapshot()).Reference);
        Assert.Equal("First", Assert.Single(Assert.Single(session.Files).Document.Profiles).Name);
        session.SaveProfile(fileId, new(profileId, "Second", second), new(second, SecretKind.UsernamePassword, "Second"));
        session.Save(fileId);
        Assert.Equal(second, Assert.Single(secrets.Snapshot()).Reference);
        Assert.Null(Assert.Single(storage.LoadConnection(path).Secrets).GetCiphertext());
    }

    [Fact]
    public void FileProfileEditSurvivesSubsequentSettingsEditAndSave()
    {
        string path = Path.Combine(directory, "file.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Create(path);
        ConnectionDocument original = Assert.Single(session.Files).Document;
        Guid profileId = Guid.NewGuid();
        SecretReference secret = new(Guid.NewGuid(), original.Id);
        session.SaveProfile(original.Id, new(profileId, "Original", secret), new(secret, SecretKind.UsernamePassword, "Original"));
        session.Save(original.Id);

        session.SaveProfile(original.Id, new(profileId, "Renamed", secret));
        ConnectionDocument current = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditFile(current, "Edited file", new(credentials: new(new(profileId, original.Id)))));
        session.Save(original.Id);

        ConnectionDocument saved = storage.LoadConnection(path).Document;
        Assert.Equal("Edited file", saved.Name);
        Assert.Equal("Renamed", Assert.Single(saved.Profiles).Name);
        Assert.Equal(new ProfileReference(profileId, original.Id), saved.Overrides.Credentials!.Reference);
    }

    [Fact]
    public void GlobalSaveFailureDoesNotRegisterNewSecretOrAlterProfile()
    {
        string path = Path.Combine(directory, "global.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        Guid id = Guid.NewGuid();
        SecretReference first = new(Guid.NewGuid());
        session.SaveProfile(null, new(id, "Original", first), new(first, SecretKind.UsernamePassword, "Original"));
        const string future = "{\"version\":3,\"kind\":\"global\"}";
        File.WriteAllText(path, future);
        SecretReference second = new(Guid.NewGuid());
        Assert.Throws<UnsupportedFileVersionException>(() => session.SaveProfile(null, new(id, "Changed", second),
            new(second, SecretKind.UsernamePassword, "Changed")));
        Assert.Equal(future, File.ReadAllText(path));
        Assert.Equal("Original", Assert.Single(session.Workspace.GlobalProfiles).Name);
        Assert.Equal(first, Assert.Single(secrets.Snapshot()).Reference);
    }

    [Fact]
    public void FileProfileDeleteRespectsReferencesAndCleansUpAfterSave()
    {
        string path = Path.Combine(directory, "file.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
        session.Create(path);
        ConnectionDocument file = Assert.Single(session.Files).Document;
        Guid profileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), file.Id);
        session.SaveProfile(file.Id, new(profileId, "Profile", reference), new(reference, SecretKind.UsernamePassword, "Profile"));
        file = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file, new(credentials: new(new(profileId, file.Id)))));
        Assert.Throws<InvalidOperationException>(() => session.DeleteProfile(new(profileId, file.Id)));
        file = Assert.Single(session.Files).Document;
        session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file, SettingsOverrides.Empty));
        session.DeleteProfile(new(profileId, file.Id));
        Assert.Single(secrets.Snapshot());
        session.Save(file.Id);
        Assert.Empty(secrets.Snapshot());
        Assert.Empty(storage.LoadConnection(path).Document.Profiles);
    }

    [Fact]
    public void LapsProfilesRoundTripAndInvalidScopesAreRejected()
    {
        string path = Path.Combine(directory, "global.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(path, storage, secrets);
        CredentialProfile profile = new(Guid.NewGuid(), "LAPS", laps: new("example.org", true));
        session.SaveProfile(null, profile);
        CredentialProfile loaded = Assert.Single(storage.LoadApplication(path).Settings.Profiles);
        Assert.True(loaded.Laps!.UseCurrentAccount);
        Assert.Equal("example.org", loaded.Laps.Domain);
        Assert.Throws<ArgumentException>(() => new CredentialProfile(Guid.NewGuid(), "Invalid", laps: new("example.org", false)));
        Assert.Throws<ArgumentException>(() => session.SaveProfile(null,
            new(Guid.NewGuid(), "Foreign", new(Guid.NewGuid(), Guid.NewGuid()))));
    }

    private sealed class Protector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }
}
