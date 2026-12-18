using YACMan.Abstractions.Secrets;
using YACMan.Core.ConnectionSettings.Rdp;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class RdpGatewayProfileSelectionTests
{
    private sealed class Protector : ISecretProtector
    {
        public string Id => "test";
        public byte[] Protect(ReadOnlySpan<byte> plaintext) => plaintext.ToArray();
        public byte[] Unprotect(ReadOnlySpan<byte> ciphertext) => ciphertext.ToArray();
    }

    [Theory]
    [InlineData(false, RdpGatewayCredentials.Profile, SecretKind.GatewayToken, RdpGatewayCredentials.AccessToken)]
    [InlineData(false, RdpGatewayCredentials.AccessToken, SecretKind.UsernamePassword, RdpGatewayCredentials.Profile)]
    [InlineData(true, RdpGatewayCredentials.Profile, SecretKind.GatewayToken, RdpGatewayCredentials.AccessToken)]
    [InlineData(true, RdpGatewayCredentials.AccessToken, SecretKind.UsernamePassword, RdpGatewayCredentials.Profile)]
    [InlineData(false, RdpGatewayCredentials.Profile, SecretKind.UsernamePassword, RdpGatewayCredentials.Profile)]
    [InlineData(false, RdpGatewayCredentials.AccessToken, SecretKind.GatewayToken, RdpGatewayCredentials.AccessToken)]
    public void UsesCurrentProfileKind(bool global, RdpGatewayCredentials saved, SecretKind kind, RdpGatewayCredentials expected)
    {
        Guid fileId = Guid.NewGuid(), profileId = Guid.NewGuid();
        SecretReference secret = new(Guid.NewGuid(), global ? null : fileId);
        CredentialProfile profile = new(profileId, "Gateway", secret);
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [], profiles: global ? [] : [profile])], globalProfiles: global ? [profile] : []);
        using SecretStore secrets = new([], new Protector());
        secrets.Add(new(secret, kind, "Gateway"));
        RdpGatewaySettings settings = new(RdpGatewayUsage.Always, "gateway", saved, new(profileId, global ? null : fileId));

        RdpGatewaySettings resolved = RdpGatewayCredentialsResolver.ResolveProfile(workspace, fileId, settings, secrets);
        Assert.Equal(expected, resolved.Credentials);
        Assert.Equal(settings.Profile, resolved.Profile);
        Assert.Equal(settings.Hostname, resolved.Hostname);
        Assert.Equal(settings.Usage, resolved.Usage);
    }

    [Fact]
    public void RejectsLapsAndUnavailableProfilesButDoesNotResolveDisabledGateway()
    {
        Guid fileId = Guid.NewGuid(), profileId = Guid.NewGuid();
        CredentialProfile profile = new(profileId, "LAPS", laps: new(null, true));
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [], profiles: [profile])]);
        using SecretStore secrets = new([], new Protector());
        RdpGatewaySettings active = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(profileId, fileId));
        Assert.Throws<InvalidOperationException>(() => RdpGatewayCredentialsResolver.ResolveProfile(workspace, fileId, active, secrets));
        RdpGatewaySettings missing = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(Guid.NewGuid(), fileId));
        Assert.Throws<InvalidOperationException>(() => RdpGatewayCredentialsResolver.ResolveProfile(workspace, fileId, missing, secrets));
        RdpGatewaySettings foreign = new(RdpGatewayUsage.Always, "gateway", RdpGatewayCredentials.Profile, new(profileId, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => RdpGatewayCredentialsResolver.ResolveProfile(workspace, fileId, foreign, secrets));
        RdpGatewaySettings disabled = new(RdpGatewayUsage.Never, credentials: RdpGatewayCredentials.Profile, profile: new(Guid.NewGuid()));
        Assert.Same(disabled, RdpGatewayCredentialsResolver.ResolveProfile(workspace, fileId, disabled, secrets));
    }
}
