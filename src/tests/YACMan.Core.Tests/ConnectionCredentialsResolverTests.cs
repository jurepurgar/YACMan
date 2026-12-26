using YACMan.Abstractions.Credentials;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class ConnectionCredentialsResolverTests
{
    private sealed class Protector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }

    [Fact]
    public async Task InheritedProfilePromptsOnceAndUsesLatestProfile()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference first = new(Guid.NewGuid());
        SecretReference second = new(Guid.NewGuid());
        store.Add(new(first, SecretKind.UsernamePassword, "First", username: "first"));
        store.Add(new(second, SecretKind.UsernamePassword, "Second", username: "second", domain: "domain"));
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server");
        ConnectionDocument file = new(fileId, "File", [new(Guid.NewGuid(), "Group", [entry])]);
        ConnectionWorkspace Workspace(SecretReference reference) => new([file], new(credentials: new(new(profileId))),
            [new(profileId, "Profile", reference)]);
        ConnectionCredentialsResolver resolver = new(store);
        int prompts = 0;
        ValueTask<SecretValue?> Prompt(SecretPrompt prompt, CancellationToken token)
        {
            prompts++;
            return ValueTask.FromResult<SecretValue?>(new SecretValue([1, 2]));
        }
        using ResolvedCredentials? a = await resolver.ResolveAsync(Workspace(first), fileId, entryId, Prompt, TestContext.Current.CancellationToken);
        using ResolvedCredentials? b = await resolver.ResolveAsync(Workspace(first), fileId, entryId, Prompt, TestContext.Current.CancellationToken);
        using ResolvedCredentials? c = await resolver.ResolveAsync(Workspace(second), fileId, entryId, Prompt, TestContext.Current.CancellationToken);
        Assert.Equal(2, prompts);
        Assert.Equal("first", a!.Username);
        Assert.Equal("first", b!.Username);
        Assert.Equal("second", c!.Username);
        Assert.Equal("domain", c.Domain);
        Assert.Equal(new byte[] { 1, 2 }, c.Password!.Bytes.ToArray());
    }

    [Fact]
    public async Task AlternateProfilesUseTheirScopeWithoutChangingConfiguredCredentials()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        SecretReference globalSecret = new(Guid.NewGuid());
        SecretReference fileSecret = new(Guid.NewGuid(), fileId);
        store.Add(new(globalSecret, SecretKind.UsernamePassword, "Global", username: "global"));
        store.Add(new(fileSecret, SecretKind.UsernamePassword, "File", username: "file"));
        CredentialProfile global = new(Guid.NewGuid(), "Global", globalSecret);
        CredentialProfile local = new(Guid.NewGuid(), "File", fileSecret);
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server", new(credentials: new(new(Guid.NewGuid()))));
        ConnectionDocument file = new(fileId, "File", [new(Guid.NewGuid(), "Group", [entry])], profiles: [local]);
        ConnectionWorkspace workspace = new([file], globalProfiles: [global]);
        ConnectionCredentialsResolver resolver = new(store);
        static ValueTask<SecretValue?> Prompt(SecretPrompt prompt, CancellationToken token) => ValueTask.FromResult<SecretValue?>(new SecretValue([7]));

        using ResolvedCredentials? a = await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, cancellationToken: TestContext.Current.CancellationToken, profileOverride: new(global.Id));
        using ResolvedCredentials? b = await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, cancellationToken: TestContext.Current.CancellationToken, profileOverride: new(local.Id, fileId));
        Assert.Equal("global", a!.Username);
        Assert.Equal("file", b!.Username);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, cancellationToken: TestContext.Current.CancellationToken, profileOverride: new(local.Id, Guid.NewGuid())));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, cancellationToken: TestContext.Current.CancellationToken, profileOverride: new(Guid.NewGuid())));
    }

    [Fact]
    public async Task AlternateSshKeyProfileRequiresSshAndCancelledPasswordDoesNotFallBack()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        SecretReference keySecret = new(Guid.NewGuid(), fileId);
        SecretReference passwordSecret = new(Guid.NewGuid(), fileId);
        store.Add(new(keySecret, SecretKind.SshKeyFile, "Key", username: "sshuser", privateKeyPath: "keyfile"));
        store.Add(new(passwordSecret, SecretKind.UsernamePassword, "Password", username: "user"));
        CredentialProfile key = new(Guid.NewGuid(), "Key", keySecret);
        CredentialProfile password = new(Guid.NewGuid(), "Password", passwordSecret);
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Ssh, "server");
        ConnectionDocument file = new(fileId, "File", [new(Guid.NewGuid(), "Group", [entry])], profiles: [key, password]);
        ConnectionWorkspace workspace = new([file]);
        ConnectionCredentialsResolver resolver = new(store);
        static ValueTask<SecretValue?> Cancel(SecretPrompt prompt, CancellationToken token) => ValueTask.FromResult<SecretValue?>(null);

        using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace, fileId, entryId, Cancel, cancellationToken: TestContext.Current.CancellationToken, allowSshPrivateKey: true, profileOverride: new(key.Id, fileId));
        Assert.Equal("sshuser", credentials!.Username);
        Assert.Equal("keyfile", credentials.PrivateKeyPath);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, Cancel, cancellationToken: TestContext.Current.CancellationToken, profileOverride: new(key.Id, fileId)));
        Assert.Null(await resolver.ResolveAsync(workspace, fileId, entryId, Cancel, cancellationToken: TestContext.Current.CancellationToken, profileOverride: new(password.Id, fileId)));
    }

    [Fact]
    public async Task CancellationAndInvalidCredentialReferencesDoNotFallBack()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        SecretReference direct = new(Guid.NewGuid(), fileId);
        store.Add(new(direct, SecretKind.UsernamePassword, "User", username: "user"));
        ConnectionWorkspace Workspace(ProfileSelection selection) => new([new ConnectionDocument(fileId, "File",
            [new ConnectionGroup(Guid.NewGuid(), "Group", [new(entryId, "Server", ConnectionType.Rdp, "server", new(credentials: selection))])])]);
        ConnectionCredentialsResolver resolver = new(store);
        ValueTask<SecretValue?> Cancel(SecretPrompt prompt, CancellationToken token) => ValueTask.FromResult<SecretValue?>(null);
        Assert.Null(await resolver.ResolveAsync(Workspace(new(null, direct)), fileId, entryId, Cancel, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(Workspace(new(new(Guid.NewGuid()))), fileId, entryId, Cancel, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await resolver.ResolveAsync(Workspace(new(null, laps: new("example.org", true))), fileId, entryId, Cancel, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(Workspace(new(null, new(Guid.NewGuid(), fileId))), fileId, entryId, Cancel, TestContext.Current.CancellationToken));
    }

    private sealed record TestLookup(string? Domain, ExternalLookupIdentity? Identity);

    private sealed class FakeSource : IExternalCredentialSource
    {
        public string Id => "laps";
        public string DisplayName => "Fake";
        public object? Lookup { get; private set; }
        public string? Target { get; private set; }

        public ValueTask<ExternalCredential> GetCredentialAsync<TLookup>(ExternalCredentialRequest<TLookup> request, CancellationToken cancellationToken = default)
        {
            Lookup = request.Lookup;
            Target = request.Target;
            return ValueTask.FromResult(new ExternalCredential("admin", null, [9, 8], new(Id, "admin-name", "Admin")));
        }
    }

    [Fact]
    public async Task LapsSelectionRetrievesCredentialFromExternalSource()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
            [new(entryId, "Server", ConnectionType.Rdp, "server1", new(credentials: new(null, laps: new("example.org", true))))])])]);
        FakeSource source = new();
        ConnectionCredentialsResolver resolver = new(store, [new ExternalCredentialBinding<TestLookup>(source, (settings, identity) => new(((LapsSettings)settings).Domain, identity))]);
        List<string> stages = [];
        using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace, fileId, entryId, (_, _) => ValueTask.FromResult<SecretValue?>(null), cancellationToken: TestContext.Current.CancellationToken, externalSourceStarting: id =>
            {
                Assert.Null(source.Target);
                stages.Add(id);
            });
        Assert.Equal([ConnectionCredentialsResolver.LapsSourceId], stages);
        Assert.Equal("admin", credentials!.Username);
        Assert.Equal(new byte[] { 9, 8 }, credentials.Password!.Bytes.ToArray());
        Assert.Equal("Admin", credentials.Metadata!.DisplayName);
        Assert.Equal("server1", source.Target);
        TestLookup lookup = Assert.IsType<TestLookup>(source.Lookup);
        Assert.Equal("example.org", lookup.Domain);
        Assert.Null(lookup.Identity);
    }

    [Fact]
    public async Task AlternateLapsProfileResolvesForTargetWithoutUsingMissingConfiguredProfile()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        CredentialProfile profile = new(Guid.NewGuid(), "LAPS", laps: new("example.org", true));
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server", new(credentials: new(new(Guid.NewGuid()))));
        ConnectionDocument file = new(fileId, "File", [new(Guid.NewGuid(), "Group", [entry])], profiles: [profile]);
        ConnectionWorkspace workspace = new([file]);
        FakeSource source = new();
        ConnectionCredentialsResolver resolver = new(store, [new ExternalCredentialBinding<TestLookup>(source, (settings, identity) => new(((LapsSettings)settings).Domain, identity))]);

        using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace, fileId, entryId, (_, _) => ValueTask.FromResult<SecretValue?>(null), cancellationToken: TestContext.Current.CancellationToken, profileOverride: new(profile.Id, fileId));

        Assert.Equal("server", source.Target);
        Assert.Equal("admin", credentials!.Username);
        Assert.Equal(new byte[] { 9, 8 }, credentials.Password!.Bytes.ToArray());
    }

    [Fact]
    public async Task InheritedLapsProfileReportsExternalSourceBeforeLookup()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid(), profileId = Guid.NewGuid();
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server");
        ConnectionDocument file = new(fileId, "File", [new(Guid.NewGuid(), "Group", [entry])]);
        ConnectionWorkspace workspace = new([file], new(credentials: new(new(profileId))),
            [new(profileId, "LAPS", laps: new("example.org", true))]);
        FakeSource source = new();
        ConnectionCredentialsResolver resolver = new(store, [new ExternalCredentialBinding<TestLookup>(source, (settings, identity) => new(((LapsSettings)settings).Domain, identity))]);
        List<string> stages = [];

        using ResolvedCredentials? credentials = await resolver.ResolveAsync(workspace, fileId, entryId, (_, _) => ValueTask.FromResult<SecretValue?>(null), cancellationToken: TestContext.Current.CancellationToken, externalSourceStarting: id =>
            {
                Assert.Null(source.Target);
                stages.Add(id);
            });

        Assert.Equal([ConnectionCredentialsResolver.LapsSourceId], stages);
        Assert.Equal("server", source.Target);
        Assert.Equal("admin", credentials!.Username);
    }

    [Fact]
    public async Task NoCredentialsAndExplicitDisableDoNotPrompt()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), groupId = Guid.NewGuid(), entryId = Guid.NewGuid();
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server", new(credentials: new(null)));
        ConnectionDocument file = new(fileId, "File", [new(groupId, "Group", [entry])]);
        ConnectionCredentialsResolver resolver = new(store);
        static ValueTask<SecretValue?> FailPrompt(SecretPrompt prompt, CancellationToken token) => throw new Exception("Unexpected prompt");
        static void FailExternalSource(string sourceId) => throw new Exception("Unexpected external source");
        using ResolvedCredentials? disabled = await resolver.ResolveAsync(new([file], new(credentials: new(new(Guid.NewGuid())))), fileId, entryId, FailPrompt, cancellationToken: TestContext.Current.CancellationToken, externalSourceStarting: FailExternalSource);
        Assert.NotNull(disabled);
        Assert.Null(disabled.Username);
        Assert.Null(disabled.Password);
        ConnectionDocument emptyFile = new(fileId, "File", [new(groupId, "Group", [new(entryId, "Server", ConnectionType.Rdp, "server")])]);
        using ResolvedCredentials? empty = await resolver.ResolveAsync(new([emptyFile]), fileId, entryId, FailPrompt, TestContext.Current.CancellationToken);
        Assert.NotNull(empty);
        Assert.Null(empty.Password);
        await Assert.ThrowsAsync<KeyNotFoundException>(async () => await resolver.ResolveAsync(new([file]), fileId, groupId, FailPrompt, TestContext.Current.CancellationToken));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await resolver.ResolveAsync(new([file]), fileId, entryId, FailPrompt, cancellation.Token));
    }

    [Fact]
    public async Task InvalidSecretsAreRejectedAndCancelledPromptCanBeRetried()
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), fileId);
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
            [new(entryId, "Server", ConnectionType.Rdp, "server", new(credentials: new(null, reference)))])])]);
        ConnectionCredentialsResolver resolver = new(store);
        int prompts = 0;
        ValueTask<SecretValue?> Prompt(SecretPrompt prompt, CancellationToken token)
        {
            Assert.Equal(SecretPromptReason.ProviderUnavailable, prompt.Reason);
            return ValueTask.FromResult<SecretValue?>(++prompts == 1 ? null : new SecretValue([42]));
        }
        store.Add(new(reference, SecretKind.GatewayToken, "Wrong kind", username: "user"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, TestContext.Current.CancellationToken));
        store.Remove(reference);
        store.Add(new(reference, SecretKind.UsernamePassword, "Missing username"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, TestContext.Current.CancellationToken));
        store.Remove(reference);
        store.Add(new(reference, SecretKind.UsernamePassword, "Unavailable", "missing", [1], "user"));
        Assert.Null(await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, TestContext.Current.CancellationToken));
        ResolvedCredentials credentials = (await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, TestContext.Current.CancellationToken))!;
        ReadOnlyMemory<byte> borrowed = credentials.Password!.Bytes;
        Assert.Equal(42, borrowed.Span[0]);
        credentials.Dispose();
        Assert.Equal(0, borrowed.Span[0]);
        Assert.Equal(2, prompts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ResolvesDirectCredentialsAtEachHierarchyLevel(int level)
    {
        Protector protector = new();
        using SecretStore store = new([protector], protector);
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), level == 0 ? null : fileId);
        store.Add(new(reference, SecretKind.UsernamePassword, "User", username: "user"));
        SettingsOverrides settings = new(credentials: new(null, reference));
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server", level == 3 ? settings : null);
        ConnectionGroup group = new(Guid.NewGuid(), "Group", [entry], level == 2 ? settings : null);
        ConnectionDocument file = new(fileId, "File", [group], level == 1 ? settings : null);
        ConnectionWorkspace workspace = new([file], level == 0 ? settings : null);
        ConnectionCredentialsResolver resolver = new(store);
        static ValueTask<SecretValue?> Prompt(SecretPrompt prompt, CancellationToken token)
        {
            Assert.Equal(SecretPromptReason.NotSaved, prompt.Reason);
            return ValueTask.FromResult<SecretValue?>(new SecretValue([7]));
        }
        using ResolvedCredentials? result = await resolver.ResolveAsync(workspace, fileId, entryId, Prompt, TestContext.Current.CancellationToken);
        Assert.Equal("user", result!.Username);
        Assert.Equal(new byte[] { 7 }, result.Password!.Bytes.ToArray());
    }
}
