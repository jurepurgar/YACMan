using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class SecretProtectionRotationTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManRotation-" + Guid.NewGuid().ToString("N"));
    private readonly JsonFileStorage storage = new();
    private readonly Protector protector = new("configured", requiresConfiguration: true);

    public SecretProtectionRotationTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    private static ProviderConfiguration Configuration(string value) => ProviderConfiguration.Create(new TestProtectorConfiguration(value));

    private SettingsOverrides Settings(string value) => new([new SecretProtectionSettings(new Dictionary<string, ProviderConfiguration> { [protector.Id] = Configuration(value) })]);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedFileRemainsUnchangedAndCanRecoverBySelectingPreviousConfiguration(bool replaceGlobalConfiguration)
    {
        string app = Path.Combine(directory, "application.json");
        string path = Path.Combine(directory, "connections.yacman");
        Guid fileId = Guid.NewGuid();
        using SecretStore secrets = new([protector], protector);
        using SecretValue value = new([1, 2, 3]);
        ProtectedSecret old = secrets.Protect(new(Guid.NewGuid(), fileId), SecretKind.UsernamePassword, "account", protector.Id, value, configuration: Configuration("old"));
        storage.SaveApplication(app, new(new(Settings("old"), [], []), new([])));
        storage.SaveConnection(path, new(new ConnectionDocument(fileId, "File", []), [old]));
        byte[] before = File.ReadAllBytes(path);
        WorkspaceSession workspace = WorkspaceSession.Load(app, storage, secrets);
        workspace.UpdateGlobalSettings(replaceGlobalConfiguration ? Settings("new") : SettingsOverrides.Empty);
        Assert.Equal(before, File.ReadAllBytes(path));
        workspace.Open(path);
        Assert.Equal(before, File.ReadAllBytes(path));
        bool prompted = false;
        using (SecretValue? unavailable = await secrets.ResolveAsync(old.Reference, (request, token) =>
        {
            prompted = true;
            Assert.Equal(SecretPromptReason.DecryptionFailed, request.Reason);
            return ValueTask.FromResult<SecretValue?>(null);
        }, TestContext.Current.CancellationToken, replaceGlobalConfiguration ? Configuration("new") : null))
        {
            Assert.Null(unavailable);
        }
        Assert.True(prompted);
        workspace.UpdateDocument(new ConnectionDocument(fileId, "File", [], Settings("old")));
        workspace.Save(fileId);
        using SecretValue? recovered = await secrets.ResolveAsync(old.Reference, (request, token) => throw new InvalidOperationException("Unexpected prompt"),
            TestContext.Current.CancellationToken, Configuration("old"));
        Assert.Equal(new byte[] { 1, 2, 3 }, recovered!.Bytes.ToArray());
    }

    [Fact]
    public void ExplicitConfigurationChangeIsAtomicAndDoesNotConvertMemoryOnlySecrets()
    {
        string app = Path.Combine(directory, "application.json");
        string path = Path.Combine(directory, "connections.yacman");
        Guid fileId = Guid.NewGuid();
        using SecretStore secrets = new([protector], protector);
        using SecretValue value = new([5, 6]);
        ProtectedSecret old = secrets.Protect(new(Guid.NewGuid(), fileId), SecretKind.UsernamePassword, "account", protector.Id, value, configuration: Configuration("old"));
        ProtectedSecret memory = new(new(Guid.NewGuid(), fileId), SecretKind.UsernamePassword, "memory");
        ConnectionDocument document = new(fileId, "File", [], Settings("old"));
        storage.SaveConnection(path, new(document, [old, memory]));
        WorkspaceSession workspace = WorkspaceSession.Load(app, storage, secrets);
        workspace.Open(path);
        protector.UnavailableConfiguration = "old";
        ConnectionDocument updated = new(fileId, "File", [], Settings("new"));
        Assert.Throws<SecretProtectionException>(() => workspace.UpdateDocument(updated));
        Assert.False(workspace.IsDirty(fileId));
        Assert.Equal("old", workspace.Files[0].Document.Overrides.GetSection<SecretProtectionSettings>()!.GetConfiguration(protector.Id)!.Read<TestProtectorConfiguration>().Key);
        Assert.Equal(old.GetCiphertext(), secrets.Snapshot().Single(s => s.Reference == old.Reference).GetCiphertext());
        protector.UnavailableConfiguration = null;
        workspace.UpdateDocument(updated);
        workspace.Save(fileId);
        ConnectionFileData result = storage.LoadConnection(path);
        Assert.Equal("new", protector.GetKeyIdentifier(result.Secrets.Single(s => s.Reference == old.Reference).GetCiphertext()!.AsSpan()));
        Assert.Null(result.Secrets.Single(s => s.Reference == memory.Reference).GetCiphertext());
    }

    [Fact]
    public void GlobalChangeMarksOpenInheritedFileDirtyButDoesNotSaveItOrChangeOverride()
    {
        string app = Path.Combine(directory, "application.json");
        string inheritedPath = Path.Combine(directory, "inherited.yacman");
        string overridePath = Path.Combine(directory, "override.yacman");
        Guid inheritedId = Guid.NewGuid();
        Guid overrideId = Guid.NewGuid();
        using SecretStore secrets = new([protector], protector);
        using SecretValue value = new([9, 8, 7]);
        ProtectedSecret global = secrets.Protect(new(Guid.NewGuid()), SecretKind.UsernamePassword, "global", protector.Id, value, configuration: Configuration("old"));
        ProtectedSecret inherited = secrets.Protect(new(Guid.NewGuid(), inheritedId), SecretKind.UsernamePassword, "inherited", protector.Id, value, configuration: Configuration("old"));
        ProtectedSecret local = secrets.Protect(new(Guid.NewGuid(), overrideId), SecretKind.UsernamePassword, "local", protector.Id, value, configuration: Configuration("old"));
        storage.SaveApplication(app, new(new(Settings("old"), [], [global]), new([])));
        storage.SaveConnection(inheritedPath, new(new ConnectionDocument(inheritedId, "Inherited", []), [inherited]));
        storage.SaveConnection(overridePath, new(new ConnectionDocument(overrideId, "Override", [], Settings("old")), [local]));
        WorkspaceSession workspace = WorkspaceSession.Load(app, storage, secrets);
        workspace.Open(inheritedPath);
        workspace.Open(overridePath);
        protector.UnavailableConfiguration = "old";
        Assert.Throws<SecretProtectionException>(() => workspace.UpdateGlobalSettings(Settings("new")));
        Assert.Equal("old", storage.LoadApplication(app).Settings.Defaults.GetSection<SecretProtectionSettings>()!.GetConfiguration(protector.Id)!.Read<TestProtectorConfiguration>().Key);
        Assert.Equal(global.GetCiphertext(), Assert.Single(storage.LoadApplication(app).Settings.Secrets).GetCiphertext());
        protector.UnavailableConfiguration = null;
        workspace.UpdateDocument(new ConnectionDocument(inheritedId, "Edited", []));
        Assert.True(workspace.IsDirty(inheritedId));
        workspace.UpdateGlobalSettings(Settings("new"));
        Assert.Equal("new", protector.GetKeyIdentifier(Assert.Single(storage.LoadApplication(app).Settings.Secrets).GetCiphertext()!.AsSpan()));
        Assert.Equal("Inherited", storage.LoadConnection(inheritedPath).Document.Name);
        Assert.Equal("old", protector.GetKeyIdentifier(Assert.Single(storage.LoadConnection(inheritedPath).Secrets).GetCiphertext()!.AsSpan()));
        Assert.Equal("new", protector.GetKeyIdentifier(secrets.Snapshot().Single(s => s.Reference == inherited.Reference).GetCiphertext()!.AsSpan()));
        Assert.Equal("Edited", workspace.Files.First(file => file.Document.Id == inheritedId).Document.Name);
        Assert.True(workspace.IsDirty(inheritedId));
        Assert.False(workspace.IsDirty(overrideId));
        Assert.Throws<InvalidOperationException>(() => workspace.Close(inheritedId));
        workspace.Save(inheritedId);
        Assert.False(workspace.IsDirty(inheritedId));
        Assert.Equal("Edited", storage.LoadConnection(inheritedPath).Document.Name);
        Assert.Null(storage.LoadConnection(inheritedPath).Document.Overrides.GetSection<SecretProtectionSettings>());
        workspace.Close(inheritedId);
        workspace.Close(overrideId);
        workspace.Open(inheritedPath);
        workspace.Open(overridePath);
        Assert.Equal("new", protector.GetKeyIdentifier(Assert.Single(storage.LoadConnection(inheritedPath).Secrets).GetCiphertext()!.AsSpan()));
        Assert.Equal("old", protector.GetKeyIdentifier(Assert.Single(storage.LoadConnection(overridePath).Secrets).GetCiphertext()!.AsSpan()));
    }

    [Fact]
    public void FailedGlobalSaveLeavesOpenFilesAndSecretsUnchanged()
    {
        string app = Path.Combine(directory, "application.json");
        string firstPath = Path.Combine(directory, "first.yacman");
        string secondPath = Path.Combine(directory, "second.yacman");
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        using SecretStore secrets = new([protector], protector);
        using SecretValue value = new([4, 5, 6]);
        ProtectedSecret first = secrets.Protect(new(Guid.NewGuid(), firstId), SecretKind.UsernamePassword, "first", protector.Id, value, configuration: Configuration("old"));
        ProtectedSecret second = secrets.Protect(new(Guid.NewGuid(), secondId), SecretKind.UsernamePassword, "second", protector.Id, value, configuration: Configuration("old"));
        storage.SaveApplication(app, new(new(Settings("old"), [], []), new([])));
        storage.SaveConnection(firstPath, new(new ConnectionDocument(firstId, "First", []), [first]));
        storage.SaveConnection(secondPath, new(new ConnectionDocument(secondId, "Second", []), [second]));
        WorkspaceSession workspace = WorkspaceSession.Load(app, storage, secrets);
        workspace.Open(firstPath);
        workspace.Open(secondPath);
        byte[] firstBefore = File.ReadAllBytes(firstPath);
        byte[] secondBefore = File.ReadAllBytes(secondPath);
        const string future = "{\"version\":3,\"kind\":\"application\"}";
        File.WriteAllText(app, future);

        Assert.Throws<UnsupportedFileVersionException>(() => workspace.UpdateGlobalSettings(Settings("new")));
        Assert.Equal(future, File.ReadAllText(app));
        Assert.Equal("old", workspace.Workspace.GlobalDefaults.GetSection<SecretProtectionSettings>()!.GetConfiguration(protector.Id)!.Read<TestProtectorConfiguration>().Key);
        Assert.Equal(firstBefore, File.ReadAllBytes(firstPath));
        Assert.Equal(secondBefore, File.ReadAllBytes(secondPath));
        Assert.False(workspace.IsDirty(firstId));
        Assert.False(workspace.IsDirty(secondId));
        Assert.Equal(first.GetCiphertext(), secrets.Snapshot().Single(s => s.Reference == first.Reference).GetCiphertext());
        Assert.Equal(second.GetCiphertext(), secrets.Snapshot().Single(s => s.Reference == second.Reference).GetCiphertext());
    }

    [Fact]
    public void CleanOpenFilesBecomeDirtyAndDiscardKeepsOldCiphertext()
    {
        string app = Path.Combine(directory, "application.json");
        string firstPath = Path.Combine(directory, "first.yacman");
        string secondPath = Path.Combine(directory, "second.yacman");
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        using SecretStore secrets = new([protector], protector);
        using SecretValue value = new([4, 5, 6]);
        ProtectedSecret first = secrets.Protect(new(Guid.NewGuid(), firstId), SecretKind.UsernamePassword, "first", protector.Id, value, configuration: Configuration("old"));
        ProtectedSecret second = secrets.Protect(new(Guid.NewGuid(), secondId), SecretKind.UsernamePassword, "second", protector.Id, value, configuration: Configuration("old"));
        storage.SaveApplication(app, new(new(Settings("old"), [], []), new([])));
        storage.SaveConnection(firstPath, new(new ConnectionDocument(firstId, "First", []), [first]));
        storage.SaveConnection(secondPath, new(new ConnectionDocument(secondId, "Second", []), [second]));
        byte[] firstBefore = File.ReadAllBytes(firstPath);
        byte[] secondBefore = File.ReadAllBytes(secondPath);
        WorkspaceSession workspace = WorkspaceSession.Load(app, storage, secrets);
        workspace.Open(firstPath);
        workspace.Open(secondPath);

        workspace.UpdateGlobalSettings(Settings("new"));
        Assert.True(workspace.IsDirty(firstId));
        Assert.True(workspace.IsDirty(secondId));
        Assert.Equal(firstBefore, File.ReadAllBytes(firstPath));
        Assert.Equal(secondBefore, File.ReadAllBytes(secondPath));
        workspace.Close(firstId, discardChanges: true);
        workspace.Open(firstPath);
        Assert.False(workspace.IsDirty(firstId));
        Assert.Equal(first.GetCiphertext(), secrets.Snapshot().Single(s => s.Reference == first.Reference).GetCiphertext());
        workspace.UpdateDocument(new ConnectionDocument(firstId, "First", [], Settings("old")));
        workspace.Save(firstId);
        Assert.Equal(new byte[] { 4, 5, 6 }, protector.Unprotect(Assert.Single(storage.LoadConnection(firstPath).Secrets).GetCiphertext()!, new TestProtectorConfiguration("old")));
        workspace.Save(secondId);
        Assert.Equal(new byte[] { 4, 5, 6 }, protector.Unprotect(Assert.Single(storage.LoadConnection(secondPath).Secrets).GetCiphertext()!, new TestProtectorConfiguration("new")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClearingGlobalConfigurationUsedBySecretFailsWithoutChangingState(bool globalSecret)
    {
        string app = Path.Combine(directory, "application.json");
        string path = Path.Combine(directory, "connections.yacman");
        Guid fileId = Guid.NewGuid();
        using SecretStore secrets = new([protector], protector);
        using SecretValue value = new([1, 2, 3]);
        ProtectedSecret secret = secrets.Protect(new(Guid.NewGuid(), globalSecret ? null : fileId), SecretKind.UsernamePassword,
            "account", protector.Id, value, configuration: Configuration("old"));
        storage.SaveApplication(app, new(new(Settings("old"), [], globalSecret ? [secret] : []), new([])));
        if (!globalSecret)
        {
            storage.SaveConnection(path, new(new ConnectionDocument(fileId, "File", []), [secret]));
        }
        WorkspaceSession workspace = WorkspaceSession.Load(app, storage, secrets);
        if (!globalSecret)
        {
            workspace.Open(path);
        }

        SecretProtectionException error = Assert.Throws<SecretProtectionException>(() => workspace.UpdateGlobalSettings(SettingsOverrides.Empty));
        Assert.Contains("Cannot remove the configuration", error.Message);
        Assert.Equal("old", workspace.Workspace.GlobalDefaults.GetSection<SecretProtectionSettings>()!.GetConfiguration(protector.Id)!.Read<TestProtectorConfiguration>().Key);
        Assert.Equal("old", storage.LoadApplication(app).Settings.Defaults.GetSection<SecretProtectionSettings>()!.GetConfiguration(protector.Id)!.Read<TestProtectorConfiguration>().Key);
        Assert.Equal(secret.GetCiphertext(), secrets.Snapshot().Single(s => s.Reference == secret.Reference).GetCiphertext());
        if (!globalSecret)
        {
            Assert.False(workspace.IsDirty(fileId));
            Assert.Equal(secret.GetCiphertext(), Assert.Single(storage.LoadConnection(path).Secrets).GetCiphertext());
        }
    }

    [Fact]
    public void ConfigurationFollowsSecretScopeRatherThanConnectionFile()
    {
        Guid fileId = Guid.NewGuid();
        ConnectionDocument file = new(fileId, "File", [], Settings("local"));
        ConnectionWorkspace workspace = new([file], Settings("global"));
        ProtectedSecret global = new(new(Guid.NewGuid()), SecretKind.UsernamePassword, "global", protector.Id, [1]);
        ProtectedSecret local = new(new(Guid.NewGuid(), fileId), SecretKind.UsernamePassword, "local", protector.Id, [1]);

        Assert.Equal("global", workspace.GetSecretProtectionConfiguration(global)!.Read<TestProtectorConfiguration>().Key);
        Assert.Equal("local", workspace.GetSecretProtectionConfiguration(local)!.Read<TestProtectorConfiguration>().Key);
    }
}
