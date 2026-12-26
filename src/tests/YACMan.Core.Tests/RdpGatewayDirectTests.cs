using System.Text;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using YACMan.Core.Storage;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class RdpGatewayDirectTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "YACManGatewayDirect-" + Guid.NewGuid().ToString("N"));
    private readonly Protector protector = new();
    public RdpGatewayDirectTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectCredentialsPersistResolveAndAreRemoved(bool global, bool token)
    {
        JsonFileStorage storage = new();
        string appPath = Path.Combine(directory, "app.json"), filePath = Path.Combine(directory, "file.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(appPath, storage, secrets);
        session.Create(filePath);
        ConnectionDocument file = Assert.Single(session.Files).Document;
        SecretReference server = new(Guid.NewGuid(), global ? null : file.Id);
        SecretReference gateway = new(Guid.NewGuid(), global ? null : file.Id);
        RdpGatewayCredentials mode = token ? RdpGatewayCredentials.DirectToken : RdpGatewayCredentials.DirectPassword;
        RdpGatewaySettings settings = new(RdpGatewayUsage.Always, "gateway", mode, directSecret: gateway);
        SettingsOverrides overrides = new([settings], new(null, server));
        ProtectedSecret serverSecret = new(server, SecretKind.UsernamePassword, "Server", username: "remote");
        ProtectedSecret gatewaySecret = new(gateway, token ? SecretKind.GatewayToken : SecretKind.UsernamePassword, "Gateway", username: token ? null : "gateway-user", domain: token ? null : "domain");
        if (global)
        {
            session.UpdateGlobalSettings(overrides, [serverSecret, gatewaySecret]);
            Assert.Equal(settings, storage.LoadApplication(appPath).Settings.Defaults.GetSection<RdpGatewaySettings>());
        }
        else
        {
            session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(file, overrides), [serverSecret, gatewaySecret]);
            session.Save(file.Id);
            Assert.Equal(settings, storage.LoadConnection(filePath).Document.Overrides.GetSection<RdpGatewaySettings>());
        }
        Assert.Equal(2, secrets.Snapshot().Count);
        int prompts = 0;
        ValueTask<SecretValue?> Prompt(SecretPrompt request, CancellationToken cancellationToken)
        {
            prompts++;
            return ValueTask.FromResult<SecretValue?>(new SecretValue("value"u8));
        }
        if (token)
        {
            using SecretValue? value = await RdpGatewayCredentialsResolver.ResolveTokenAsync(session.Workspace, file.Id, settings, secrets, Prompt, TestContext.Current.CancellationToken);
            Assert.Equal("value", Encoding.UTF8.GetString(value!.Bytes.Span));
        }
        else
        {
            using ResolvedCredentials? value = await RdpGatewayCredentialsResolver.ResolvePasswordAsync(session.Workspace, file.Id, settings, secrets, Prompt, TestContext.Current.CancellationToken);
            Assert.Equal("gateway-user", value!.Username);
            Assert.Equal("domain", value.Domain);
            Assert.Equal("value", Encoding.UTF8.GetString(value.Password!.Bytes.Span));
        }
        Assert.Equal(1, prompts);
        if (global)
        {
            session.UpdateGlobalSettings(SettingsOverrides.Empty);
            Assert.Empty(storage.LoadApplication(appPath).Settings.Secrets);
        }
        else
        {
            session.UpdateDocument(ConnectionDocumentEditor.EditFileSettings(Assert.Single(session.Files).Document, SettingsOverrides.Empty));
            session.Save(file.Id);
            Assert.Empty(storage.LoadConnection(filePath).Secrets);
        }
        Assert.Empty(secrets.Snapshot());
    }

    [Fact]
    public async Task WrongKindScopeMissingAndCancellationAreRejected()
    {
        using SecretStore secrets = new([protector], protector);
        Guid fileId = Guid.NewGuid();
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [])]);
        SecretReference reference = new(Guid.NewGuid(), fileId);
        RdpGatewaySettings settings = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectToken, directSecret: reference);
        ValueTask<SecretValue?> Cancel(SecretPrompt _, CancellationToken __) => ValueTask.FromResult<SecretValue?>(null);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        secrets.Add(new(reference, SecretKind.UsernamePassword, "Wrong", username: "user"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        secrets.Remove(reference);
        secrets.Add(new(reference, SecretKind.GatewayToken, "Token"));
        Assert.Null(await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        RdpGatewaySettings foreign = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectToken, directSecret: new(Guid.NewGuid(), Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolveTokenAsync(workspace, fileId, foreign, secrets, Cancel, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentException>(() => new ConnectionDocument(fileId, "File", [], new([foreign])));
        Assert.Throws<ArgumentException>(() => new ConnectionWorkspace([], new([settings])));
        Assert.Throws<ArgumentException>(() => new RdpGatewaySettings(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectToken));
    }

    [Fact]
    public void FailedGlobalSaveRollsBackBothNewSecrets()
    {
        string path = Path.Combine(directory, "app.json");
        using SecretStore secrets = new([protector], protector);
        WorkspaceSession session = WorkspaceSession.Load(path, new JsonFileStorage(), secrets);
        SecretReference server = new(Guid.NewGuid()), gateway = new(Guid.NewGuid());
        SettingsOverrides settings = new([new RdpGatewaySettings(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.DirectToken, directSecret: gateway)], new(null, server));
        File.WriteAllText(path, "{\"version\":3,\"kind\":\"application\"}");
        Assert.Throws<UnsupportedFileVersionException>(() => session.UpdateGlobalSettings(settings,
            [new(server, SecretKind.UsernamePassword, "Server", username: "user"), new(gateway, SecretKind.GatewayToken, "Gateway")]));
        Assert.Empty(secrets.Snapshot());
        Assert.Empty(session.Workspace.GlobalDefaults.Sections);
    }

    private sealed class Protector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }
}
