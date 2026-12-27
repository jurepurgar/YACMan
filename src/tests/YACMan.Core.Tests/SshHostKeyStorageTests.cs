using System.Text.Json;
using System.Text.Json.Nodes;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class SshHostKeyStorageTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManSshTests-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();
    private readonly TestProtector protector = new();

    public SshHostKeyStorageTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);
    private string PathFor(string name) => Path.Combine(directory, name);
    private SecretStore NewStore() => new([protector], protector);
    private static SshHostKey Key(byte value) => new("example.com", 22, "ssh-ed25519", [value]);

    [Fact]
    public void HostKeysAndSshSettingsRoundTripInBothScopes()
    {
        string file = PathFor("connections.json"), app = PathFor("application.json");
        ConnectionDocument document = new(Guid.NewGuid(), "File", [], new([new SshConnectionSettings(2222)]));
        storage.SaveConnection(file, new(document, [], [Key(1)]));
        storage.SaveApplication(app, new(new(new([new SshConnectionSettings(2200)]), [], [], [Key(2)]), new([])));
        ConnectionFileData loadedFile = storage.LoadConnection(file);
        ApplicationData loadedApp = storage.LoadApplication(app);
        Assert.Equal(2222, loadedFile.Document.Overrides.GetSection<SshConnectionSettings>()!.Port);
        Assert.Equal(2200, loadedApp.Settings.Defaults.GetSection<SshConnectionSettings>()!.Port);
        Assert.Equal(new byte[] { 1 }, Assert.Single(loadedFile.HostKeys).GetKey());
        Assert.Equal(new byte[] { 2 }, Assert.Single(loadedApp.Settings.HostKeys).GetKey());
    }

    [Theory]
    [InlineData(true, "null")]
    [InlineData(false, "null")]
    [InlineData(true, "{}")]
    [InlineData(false, "{}")]
    public void InvalidHostKeyCollectionCannotBeLoadedOrOverwritten(bool connection, string invalidValue)
    {
        string path = PathFor("invalid-host-keys.json");
        ConnectionFileData file = new(new(Guid.NewGuid(), "File", []), []);
        ApplicationData application = new(new(SettingsOverrides.Empty, [], []), new([]));
        if (connection)
        {
            storage.SaveConnection(path, file);
        }
        else
        {
            storage.SaveApplication(path, application);
        }
        JsonNode node = JsonNode.Parse(File.ReadAllText(path))!;
        JsonNode target = connection ? node : node["settings"]!;
        target["hostKeys"] = JsonNode.Parse(invalidValue);
        string invalid = node.ToJsonString();
        File.WriteAllText(path, invalid);
        if (connection)
        {
            Assert.Throws<JsonException>(() => storage.LoadConnection(path));
            Assert.Throws<JsonException>(() => storage.SaveConnection(path, file));
        }
        else
        {
            Assert.Throws<JsonException>(() => storage.LoadApplication(path));
            Assert.Throws<JsonException>(() => storage.SaveApplication(path, application));
        }
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    [Fact]
    public void SaveAndRestorePreservesFilePrecedenceAndPendingDocumentEdits()
    {
        string file = PathFor("connections.json"), app = PathFor("application.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(app, storage, secrets);
        session.Create(file);
        Guid fileId = Assert.Single(session.Files).Document.Id;
        session.UpdateOptions(ServerSortOrder.Name, null, null, true);
        session.SaveHostKey(fileId, Key(1), SshHostKeyScope.Application);
        Assert.True(storage.LoadApplication(app).Settings.UseModernVisualStyles);
        ConnectionDocument pending = ConnectionDocumentEditor.AddGroup(session.Files[0].Document, new(Guid.NewGuid(), "Unsaved", []));
        session.UpdateDocument(pending);
        session.SaveHostKey(fileId, Key(2), SshHostKeyScope.ConnectionFile);
        Assert.True(session.IsDirty(fileId));
        Assert.Empty(storage.LoadConnection(file).Document.Groups);
        Assert.Equal(SshHostKeyStatus.Changed, session.EvaluateHostKey(fileId, Key(1)).Status);
        Assert.Equal(SshHostKeyScope.ConnectionFile, session.EvaluateHostKey(fileId, Key(2)).Scope);
        session.Save(fileId);
        session.SaveApplication();

        using SecretStore restoredSecrets = NewStore();
        WorkspaceSession restored = WorkspaceSession.Load(app, storage, restoredSecrets);
        Assert.Equal("Unsaved", Assert.Single(restored.Files[0].Document.Groups).Name);
        Assert.Equal(SshHostKeyStatus.Match, restored.EvaluateHostKey(fileId, Key(2)).Status);
        Assert.Equal(SshHostKeyStatus.Changed, restored.EvaluateHostKey(fileId, Key(1)).Status);
        restored.UpdateGlobalSettings(SettingsOverrides.Empty);
        restored.SaveApplication();
        Assert.Equal(new byte[] { 1 }, Assert.Single(storage.LoadApplication(app).Settings.HostKeys).GetKey());
    }

    [Fact]
    public void FailedFileSaveLeavesTrustUnchanged()
    {
        string file = PathFor("connections.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("application.json"), storage, secrets);
        session.Create(file);
        Guid fileId = session.Files[0].Document.Id;
        session.SaveHostKey(fileId, Key(1), SshHostKeyScope.ConnectionFile);
        File.WriteAllText(file, "{\"version\":999,\"kind\":\"connections\"}");
        Assert.Throws<UnsupportedFileVersionException>(() => session.SaveHostKey(fileId, Key(2), SshHostKeyScope.ConnectionFile));
        Assert.Equal(SshHostKeyStatus.Match, session.EvaluateHostKey(fileId, Key(1)).Status);
        Assert.Equal(SshHostKeyStatus.Changed, session.EvaluateHostKey(fileId, Key(2)).Status);
    }

    [Fact]
    public void RejectsDuplicateAndMalformedHostKeysWithoutOverwriting()
    {
        string file = PathFor("connections.json");
        ConnectionDocument document = new(Guid.NewGuid(), "File", []);
        Assert.Throws<ArgumentException>(() => new ConnectionFileData(document, [], [Key(1), new("EXAMPLE.COM", 22, "ssh-ed25519", [2])]));
        storage.SaveConnection(file, new(document, [], [Key(1)]));
        JsonNode node = JsonNode.Parse(File.ReadAllText(file))!;
        node["hostKeys"]![0]!.AsObject().Remove("key");
        string invalid = node.ToJsonString();
        File.WriteAllText(file, invalid);
        Assert.Throws<JsonException>(() => storage.LoadConnection(file));
        Assert.Throws<JsonException>(() => storage.SaveConnection(file, new(document, [])));
        Assert.Equal(invalid, File.ReadAllText(file));
    }

    [Fact]
    public void ApplicationTrustCannotOverrideAFileKey()
    {
        string file = PathFor("connections.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("application.json"), storage, secrets);
        session.Create(file);
        Guid fileId = session.Files[0].Document.Id;
        session.SaveHostKey(fileId, Key(1), SshHostKeyScope.ConnectionFile);
        Assert.Throws<InvalidOperationException>(() => session.SaveHostKey(fileId, Key(2), SshHostKeyScope.Application));
        Assert.Equal(SshHostKeyStatus.Match, session.EvaluateHostKey(fileId, Key(1)).Status);
    }

    [Fact]
    public void ExternallyChangedApplicationTrustIsNotOverwritten()
    {
        string file = PathFor("connections.json"), app = PathFor("application.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(app, storage, secrets);
        session.Create(file);
        Guid fileId = session.Files[0].Document.Id;
        session.SaveHostKey(fileId, Key(1), SshHostKeyScope.Application);
        ApplicationData state = storage.LoadApplication(app);
        storage.SaveApplication(app, new(new(state.Settings.Defaults, state.Settings.Profiles, state.Settings.Secrets, [Key(2)]), state.Session));
        Assert.Throws<InvalidOperationException>(() => session.SaveHostKey(fileId, Key(3), SshHostKeyScope.Application));
        Assert.Equal(new byte[] { 2 }, Assert.Single(storage.LoadApplication(app).Settings.HostKeys).GetKey());
        Assert.Equal(SshHostKeyStatus.Match, session.EvaluateHostKey(fileId, Key(1)).Status);
    }

    [Fact]
    public void SaveAsRetainsFileHostKeys()
    {
        string file = PathFor("connections.json"), copy = PathFor("copy.json");
        using SecretStore secrets = NewStore();
        WorkspaceSession session = WorkspaceSession.Load(PathFor("application.json"), storage, secrets);
        session.Create(file);
        Guid fileId = session.Files[0].Document.Id;
        session.SaveHostKey(fileId, Key(1), SshHostKeyScope.ConnectionFile);
        session.SaveAs(fileId, copy);
        Assert.Equal(new byte[] { 1 }, Assert.Single(storage.LoadConnection(copy).HostKeys).GetKey());
        Assert.Equal(SshHostKeyStatus.Match, session.EvaluateHostKey(fileId, Key(1)).Status);
    }

    private sealed class TestProtector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }
}
