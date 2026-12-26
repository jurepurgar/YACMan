using System.Text;
using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class RdpGatewayPasswordTests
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
    public async Task ResolvesPasswordProfileInItsScopeAndCachesPrompt(bool global)
    {
        Protector protector = new();
        using SecretStore secrets = new([protector], protector);
        Guid fileId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), global ? null : fileId);
        secrets.Add(new(reference, SecretKind.UsernamePassword, "Gateway", username: "user", domain: "domain"));
        CredentialProfile profile = new(profileId, "Gateway", reference);
        ConnectionDocument file = new(fileId, "File", [], profiles: global ? [] : [profile]);
        ConnectionWorkspace workspace = new([file], globalProfiles: global ? [profile] : []);
        RdpGatewaySettings settings = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(profileId, global ? null : fileId));
        int prompts = 0;
        ValueTask<SecretValue?> Prompt(SecretPrompt request, CancellationToken token)
        {
            prompts++;
            return ValueTask.FromResult<SecretValue?>(new SecretValue("password"u8));
        }
        using ResolvedCredentials? first = await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, settings, secrets, Prompt, TestContext.Current.CancellationToken);
        using ResolvedCredentials? second = await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, settings, secrets, Prompt, TestContext.Current.CancellationToken);
        Assert.Equal("user", first!.Username);
        Assert.Equal("domain", first.Domain);
        Assert.Equal("password", Encoding.UTF8.GetString(first.Password!.Bytes.Span));
        Assert.Equal("password", Encoding.UTF8.GetString(second!.Password!.Bytes.Span));
        Assert.Equal(1, prompts);
    }

    [Fact]
    public async Task RejectsWrongKindLapsMissingForeignScopeAndHonorsCancellation()
    {
        Protector protector = new();
        using SecretStore secrets = new([protector], protector);
        Guid fileId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), fileId);
        CredentialProfile profile = new(profileId, "Gateway", reference);
        ConnectionDocument file = new(fileId, "File", [], profiles: [profile]);
        ConnectionWorkspace workspace = new([file]);
        RdpGatewaySettings settings = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(profileId, fileId));
        ValueTask<SecretValue?> Cancel(SecretPrompt _, CancellationToken __) => ValueTask.FromResult<SecretValue?>(null);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        secrets.Add(new(reference, SecretKind.GatewayToken, "Token"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        secrets.Remove(reference);
        secrets.Add(new(reference, SecretKind.UsernamePassword, "Password", username: "user"));
        Assert.Null(await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
        RdpGatewaySettings foreign = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(profileId, Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolvePasswordAsync(workspace, fileId, foreign, secrets, Cancel, TestContext.Current.CancellationToken));
        CredentialProfile laps = new(profileId, "LAPS", laps: new(null, true));
        ConnectionWorkspace lapsWorkspace = new([new ConnectionDocument(fileId, "File", [], profiles: [laps])]);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await RdpGatewayCredentialsResolver.ResolvePasswordAsync(lapsWorkspace, fileId, settings, secrets, Cancel, TestContext.Current.CancellationToken));
    }
}
