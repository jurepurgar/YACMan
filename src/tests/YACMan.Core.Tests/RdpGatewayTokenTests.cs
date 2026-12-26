using System.Text;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class RdpGatewayTokenTests
{
    private sealed class Protector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TokenProfilesResolveInTheirOwnScopeAndPromptOnce(bool global)
    {
        Protector protector = new();
        using SecretStore secrets = new([protector], protector);
        Guid fileId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference secret = new(Guid.NewGuid(), global ? null : fileId);
        secrets.Add(new(secret, SecretKind.GatewayToken, "Gateway"));
        CredentialProfile profile = new(profileId, "Gateway", secret);
        ConnectionDocument file = new(fileId, "File", [], profiles: global ? [] : [profile]);
        ConnectionWorkspace workspace = new([file], globalProfiles: global ? [profile] : []);
        RdpGatewaySettings settings = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.AccessToken,
            new(profileId, global ? null : fileId));
        int prompts = 0;
        ValueTask<SecretValue?> Prompt(SecretPrompt request, CancellationToken token)
        {
            prompts++;
            Assert.Equal(SecretKind.GatewayToken, request.Secret.Kind);
            return ValueTask.FromResult<SecretValue?>(new SecretValue("token"u8));
        }
        using SecretValue? first = await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Prompt, TestContext.Current.CancellationToken);
        using SecretValue? second = await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Prompt, TestContext.Current.CancellationToken);
        Assert.Equal("token", Encoding.UTF8.GetString(first!.Bytes.Span));
        Assert.Equal("token", Encoding.UTF8.GetString(second!.Bytes.Span));
        Assert.Equal(1, prompts);
    }

    [Fact]
    public async Task MissingWrongScopedWrongKindAndCancelledTokensDoNotFallBack()
    {
        Protector protector = new();
        using SecretStore secrets = new([protector], protector);
        Guid fileId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), fileId);
        CredentialProfile profile = new(profileId, "Gateway", reference);
        ConnectionDocument file = new(fileId, "File", [], profiles: [profile]);
        ConnectionWorkspace workspace = new([file]);
        RdpGatewaySettings settings = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.AccessToken, new(profileId, fileId));
        ValueTask<SecretValue?> Cancel(SecretPrompt _, CancellationToken __) => ValueTask.FromResult<SecretValue?>(null);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        secrets.Add(new(reference, SecretKind.UsernamePassword, "Wrong", username: "user"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        secrets.Remove(reference);
        secrets.Add(new(reference, SecretKind.GatewayToken, "Token"));
        Assert.Null(await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        ValueTask<SecretValue?> Empty(SecretPrompt _, CancellationToken __) => ValueTask.FromResult<SecretValue?>(new SecretValue([]));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Empty, TestContext.Current.CancellationToken));
        ValueTask<SecretValue?> Valid(SecretPrompt _, CancellationToken __) => ValueTask.FromResult<SecretValue?>(new SecretValue("valid"u8));
        using SecretValue? retried = await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Valid, TestContext.Current.CancellationToken);
        Assert.Equal("valid", Encoding.UTF8.GetString(retried!.Bytes.Span));
        RdpGatewaySettings foreign = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.AccessToken, new(profileId, Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, foreign, secrets, Cancel, TestContext.Current.CancellationToken));
        RdpGatewaySettings missing = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.AccessToken, new(Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, missing, secrets, Cancel, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TokenProfileAndGatewaySettingsRoundTripAndRespectReferenceLifetime()
    {
        string directory = Path.Combine(Path.GetTempPath(), "YACManGatewayTokenTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Protector protector = new();
            using SecretStore secrets = new([protector], protector);
            JsonFileStorage storage = new();
            WorkspaceSession session = WorkspaceSession.Load(Path.Combine(directory, "global.json"), storage, secrets);
            string path = Path.Combine(directory, "file.json");
            session.Create(path);
            Guid fileId = Assert.Single(session.Files).Document.Id, profileId = Guid.NewGuid();
            SecretReference secret = new(Guid.NewGuid(), fileId);
            session.SaveProfile(fileId, new(profileId, "Gateway", secret), new(secret, SecretKind.GatewayToken, "Gateway", "test", [1, 2]));
            ConnectionDocument file = Assert.Single(session.Files).Document;
            RdpGatewaySettings gateway = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.AccessToken, new(profileId, fileId));
            session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file, new([gateway])));
            file = Assert.Single(session.Files).Document;
            Guid groupId = Guid.NewGuid(), entryId = Guid.NewGuid();
            ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server");
            session.UpdateDocument(ConnectionDocumentEditor.AddGroup(file, new(groupId, "Group", [entry])));
            Assert.Equal(gateway, RdpConnectionPlan.Create(session.Workspace, fileId, entryId).Gateway);
            session.Save(fileId);
            ConnectionFileData loaded = storage.LoadConnection(path);
            Assert.Equal(gateway, loaded.Document.Overrides.GetSection<RdpGatewaySettings>());
            Assert.Equal(SecretKind.GatewayToken, Assert.Single(loaded.Secrets).Kind);
            Assert.Throws<InvalidOperationException>(() => session.DeleteProfile(new(profileId, fileId)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
