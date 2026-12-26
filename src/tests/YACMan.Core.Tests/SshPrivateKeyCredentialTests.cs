using System.Text.Json.Nodes;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class SshPrivateKeyCredentialTests : IDisposable
{
    private readonly string directory = Path.GetFullPath(Path.Combine("ssh-key-tests-" + Guid.NewGuid().ToString("N")));
    private readonly Protector protector = new();
    private readonly JsonFileStorage storage = new();

    public SshPrivateKeyCredentialTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    private sealed class Protector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => [.. plaintext.ToArray().Select(value => (byte)(value ^ 0x5a))];
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => Protect(ciphertext);
    }

    private SecretStore NewStore() => new([protector], protector);
    private static ValueTask<SecretValue?> NoPrompt(SecretPrompt prompt, CancellationToken token) => throw new Exception("Unexpected prompt");
    private static ProtectedSecret Key(SecretReference reference, bool hasPassphrase = false) =>
        new(reference, SecretKind.SshKeyFile, "Key", username: "alice", domain: "domain", privateKeyPath: @"C:\keys\id_ed25519", hasPassphrase: hasPassphrase);

    [Fact]
    public void InvalidKeyMetadataIsRejected()
    {
        SecretReference reference = new(Guid.NewGuid());
        Assert.Throws<ArgumentNullException>(() => new ProtectedSecret(reference, SecretKind.SshKeyFile, "Key"));
        Assert.Throws<ArgumentException>(() => new ProtectedSecret(reference, SecretKind.SshKeyFile, "Key", privateKeyPath: "  "));
        Assert.Throws<ArgumentException>(() => new ProtectedSecret(reference, SecretKind.SshKeyFile, "Key", "test", [1], privateKeyPath: "key"));
        Assert.Throws<ArgumentException>(() => new ProtectedSecret(reference, SecretKind.UsernamePassword, "Password", privateKeyPath: "key"));
        Assert.Throws<ArgumentException>(() => new ProtectedSecret(reference, SecretKind.GatewayToken, "Token", hasPassphrase: true));
        using SecretStore store = NewStore();
        using SecretValue value = new([1]);
        Assert.Throws<ArgumentException>(() => store.Protect(reference, SecretKind.SshKeyFile, "Key", "test", value, privateKeyPath: "key"));
    }

    [Fact]
    public void KeyRoundTripsInBothScopesAndOldJsonRemainsCompatible()
    {
        using SecretStore store = NewStore();
        Guid fileId = Guid.NewGuid();
        SecretReference fileReference = new(Guid.NewGuid(), fileId);
        SecretReference globalReference = new(Guid.NewGuid());
        using SecretValue passphrase = new([1, 2, 3]);
        ProtectedSecret encrypted = store.Protect(fileReference, SecretKind.SshKeyFile, "Key", "test", passphrase,
            "alice", "domain", @"C:\keys\key", true);
        string filePath = Path.Combine(directory, "connections.json");
        storage.SaveConnection(filePath, new(new(fileId, "File", []), [encrypted]));
        ProtectedSecret loaded = Assert.Single(storage.LoadConnection(filePath).Secrets);
        Assert.Equal(SecretKind.SshKeyFile, loaded.Kind);
        Assert.Equal(@"C:\keys\key", loaded.PrivateKeyPath);
        Assert.True(loaded.HasPassphrase);
        Assert.Equal(encrypted.GetCiphertext(), loaded.GetCiphertext());
        Assert.NotEqual(passphrase.Bytes.ToArray(), loaded.GetCiphertext());

        string globalPath = Path.Combine(directory, "global.json");
        ProtectedSecret plain = Key(globalReference);
        storage.SaveApplication(globalPath, new(new(SettingsOverrides.Empty, [], [plain]), new([])));
        ProtectedSecret global = Assert.Single(storage.LoadApplication(globalPath).Settings.Secrets);
        Assert.Equal(plain.PrivateKeyPath, global.PrivateKeyPath);
        Assert.False(global.HasPassphrase);
        Assert.Null(global.GetCiphertext());

        ProtectedSecret password = new(globalReference, SecretKind.UsernamePassword, "Password", username: "alice");
        storage.SaveApplication(globalPath, new(new(SettingsOverrides.Empty, [], [password]), new([])));
        JsonNode node = JsonNode.Parse(File.ReadAllText(globalPath))!;
        JsonObject secret = node["settings"]!["secrets"]![0]!.AsObject();
        Assert.False(secret.ContainsKey("privateKeyPath"));
        Assert.False(secret.ContainsKey("hasPassphrase"));
        Assert.False(Assert.Single(storage.LoadApplication(globalPath).Settings.Secrets).HasPassphrase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InheritedSharedKeyResolvesWithoutPromptAndRejectsOtherProtocols(bool profileSelection)
    {
        using SecretStore store = NewStore();
        Guid fileId = Guid.NewGuid(), firstId = Guid.NewGuid(), secondId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid());
        store.Add(Key(reference));
        ConnectionDocument file = new(fileId, "File", [new(Guid.NewGuid(), "Group", [
            new(firstId, "First", ConnectionType.Ssh, "one"), new(secondId, "Second", ConnectionType.Ssh, "two")])]);
        CredentialProfile profile = new(profileId, "Key", reference);
        SettingsOverrides defaults = new(credentials: profileSelection ? new(new(profileId)) : new(null, reference));
        ConnectionWorkspace workspace = new([file], defaults, [profile]);
        Assert.Equal(CredentialProfileKind.SshKeyFile, CredentialProfileKindResolver.GetKind(profile, null, store.Snapshot()));
        ConnectionCredentialsResolver resolver = new(store);
        foreach (Guid entryId in new[] { firstId, secondId })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, NoPrompt, TestContext.Current.CancellationToken));
            using ResolvedCredentials? result = await resolver.ResolveAsync(workspace, fileId, entryId, NoPrompt, cancellationToken: TestContext.Current.CancellationToken, allowSshPrivateKey: true);
            Assert.Equal("alice", result!.Username);
            Assert.Equal("domain", result.Domain);
            Assert.Equal(@"C:\keys\id_ed25519", result.PrivateKeyPath);
            Assert.Null(result.Password);
        }
    }

    [Fact]
    public async Task ProtectedAndPromptedPassphrasesAreResolvedAndCancellationCanRetry()
    {
        using SecretStore store = NewStore();
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), fileId);
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
            [new(entryId, "Server", ConnectionType.Ssh, "server", new(credentials: new(null, reference)))])])]);
        ConnectionCredentialsResolver resolver = new(store);
        store.Add(Key(reference, true));
        int prompts = 0;
        ValueTask<SecretValue?> Prompt(SecretPrompt prompt, CancellationToken token)
        {
            Assert.Equal(SecretPromptReason.NotSaved, prompt.Reason);
            prompts++;
            return ValueTask.FromResult<SecretValue?>(prompts == 1 ? null : new SecretValue([7, 8]));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, TestContext.Current.CancellationToken));
        Assert.Equal(0, prompts);
        Assert.Null(await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, cancellationToken: TestContext.Current.CancellationToken, allowSshPrivateKey: true));
        using (ResolvedCredentials? prompted = await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, cancellationToken: TestContext.Current.CancellationToken, allowSshPrivateKey: true))
        {
            Assert.Equal(new byte[] { 7, 8 }, prompted!.Password!.Bytes.ToArray());
            Assert.Equal(@"C:\keys\id_ed25519", prompted.PrivateKeyPath);
        }
        using (ResolvedCredentials? cached = await resolver.ResolveAsync(workspace, fileId, entryId, NoPrompt, cancellationToken: TestContext.Current.CancellationToken, allowSshPrivateKey: true))
        {
            Assert.Equal(new byte[] { 7, 8 }, cached!.Password!.Bytes.ToArray());
        }
        Assert.Equal(2, prompts);
        store.Remove(reference);
        using SecretValue passphrase = new([9]);
        store.Add(store.Protect(reference, SecretKind.SshKeyFile, "Protected", "test", passphrase, "alice", privateKeyPath: "key", hasPassphrase: true));
        using ResolvedCredentials? saved = await resolver.ResolveAsync(workspace, fileId, entryId, NoPrompt, cancellationToken: TestContext.Current.CancellationToken, allowSshPrivateKey: true);
        Assert.Equal(new byte[] { 9 }, saved!.Password!.Bytes.ToArray());
        Assert.Equal("key", saved.PrivateKeyPath);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, NoPrompt, cancellation.Token, allowSshPrivateKey: true));
    }

    [Fact]
    public void WorkspaceAcceptsScopedKeysRetainsSharedReferencesAndRejectsGatewayAndLaps()
    {
        using SecretStore store = NewStore();
        string globalPath = Path.Combine(directory, "global.json"), filePath = Path.Combine(directory, "connections.json");
        WorkspaceSession session = WorkspaceSession.Load(globalPath, storage, store);
        session.Create(filePath);
        ConnectionDocument original = Assert.Single(session.Files).Document;
        SecretReference reference = new(Guid.NewGuid(), original.Id);
        CredentialProfile profile = new(Guid.NewGuid(), "Key", reference);
        ConnectionDocument document = new(original.Id, original.Name, [], new(credentials: new(null, reference)), [profile]);
        session.UpdateDocument(document, [Key(reference)]);
        session.Save(original.Id);
        document = new(original.Id, original.Name, [], profiles: [profile]);
        session.UpdateDocument(document);
        session.Save(original.Id);
        Assert.Equal(reference, Assert.Single(storage.LoadConnection(filePath).Secrets).Reference);
        session.DeleteProfile(new(profile.Id, original.Id));
        session.Save(original.Id);
        Assert.Empty(store.Snapshot());

        SecretReference globalReference = new(Guid.NewGuid());
        CredentialProfile globalProfile = new(Guid.NewGuid(), "Global key", globalReference);
        session.SaveProfile(null, globalProfile, Key(globalReference));
        session.UpdateGlobalSettings(new(credentials: new(null, globalReference)));
        session.DeleteProfile(new(globalProfile.Id));
        Assert.Single(store.Snapshot());
        session.UpdateGlobalSettings(SettingsOverrides.Empty);
        Assert.Empty(store.Snapshot());

        SecretReference globalDirect = new(Guid.NewGuid());
        session.UpdateGlobalSettings(new(credentials: new(null, globalDirect)), [Key(globalDirect)]);
        Assert.Equal(globalDirect, Assert.Single(storage.LoadApplication(globalPath).Settings.Secrets).Reference);
        session.UpdateGlobalSettings(SettingsOverrides.Empty);
        Assert.Empty(store.Snapshot());

        SecretReference localProfileReference = new(Guid.NewGuid(), original.Id);
        CredentialProfile localProfile = new(Guid.NewGuid(), "Local", localProfileReference);
        session.SaveProfile(original.Id, localProfile, Key(localProfileReference));
        session.Save(original.Id);
        Assert.Equal(localProfileReference, Assert.Single(storage.LoadConnection(filePath).Secrets).Reference);
        session.DeleteProfile(new(localProfile.Id, original.Id));
        session.Save(original.Id);
        Assert.Empty(store.Snapshot());

        SecretReference invalid = new(Guid.NewGuid(), original.Id);
        RdpGatewaySettings gateway = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectPassword, directSecret: invalid);
        ConnectionDocument wrongGateway = new(original.Id, original.Name, [], new([gateway]));
        Assert.Throws<ArgumentException>(() => session.UpdateDocument(wrongGateway, [Key(invalid)]));
        ConnectionDocument wrongLaps = new(original.Id, original.Name, [], new(credentials: new(null, invalid, new("domain", false))));
        Assert.Throws<ArgumentException>(() => session.UpdateDocument(wrongLaps, [Key(invalid)]));
        SecretReference lapsReference = new(Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => session.SaveProfile(null, new(Guid.NewGuid(), "LAPS", lapsReference, new("domain", false)), Key(lapsReference)));
        RdpGatewaySettings globalGateway = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectPassword, directSecret: lapsReference);
        Assert.Throws<ArgumentException>(() => session.UpdateGlobalSettings(new([globalGateway], new(null, lapsReference)), [Key(lapsReference)]));
        Assert.Throws<ArgumentException>(() => session.UpdateGlobalSettings(new(credentials: new(null, lapsReference, new("domain", false))), [Key(lapsReference)]));
    }

    [Fact]
    public async Task GatewayCannotUseKeyProfileOrDirectKey()
    {
        using SecretStore store = NewStore();
        Guid fileId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid());
        store.Add(Key(reference, true));
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [])], globalProfiles: [new(profileId, "Key", reference)]);
        RdpGatewaySettings profile = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(profileId));
        RdpGatewaySettings direct = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectPassword, directSecret: reference);
        Assert.Throws<InvalidOperationException>(() => RdpGatewayCredentialsResolver.ResolveProfile(workspace, fileId, profile, store));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, profile, store, NoPrompt, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, direct, store, NoPrompt, TestContext.Current.CancellationToken));
    }
}
