using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;
using Xunit;

namespace YACMan.Core.Tests;

public sealed class CredentialProfileKindTests
{
    [Theory]
    [InlineData(SecretKind.UsernamePassword, CredentialProfileKind.UsernamePassword)]
    [InlineData(SecretKind.GatewayToken, CredentialProfileKind.GatewayToken)]
    [InlineData(SecretKind.GatewayCookie, CredentialProfileKind.Unavailable)]
    public void ClassifiesSecretsInTheirProfileScope(SecretKind secretKind, CredentialProfileKind expected)
    {
        Guid fileId = Guid.NewGuid();
        SecretReference reference = new(Guid.NewGuid(), fileId);
        CredentialProfile profile = new(Guid.NewGuid(), "Profile", reference);
        ProtectedSecret secret = new(reference, secretKind, "Secret");

        Assert.Equal(expected, CredentialProfileKindResolver.GetKind(profile, fileId, [secret]));
        Assert.Equal(CredentialProfileKind.Unavailable, CredentialProfileKindResolver.GetKind(profile, null, [secret]));
        Assert.Equal(CredentialProfileKind.Unavailable, CredentialProfileKindResolver.GetKind(profile, fileId, []));
    }

    [Fact]
    public void ClassifiesLapsIndependentlyOfLookupSecretKind()
    {
        SecretReference lookup = new(Guid.NewGuid());
        CredentialProfile profile = new(Guid.NewGuid(), "LAPS", lookup, new(null, false));
        ProtectedSecret secret = new(lookup, SecretKind.GatewayToken, "Wrong lookup type");

        Assert.Equal(CredentialProfileKind.Laps, CredentialProfileKindResolver.GetKind(profile, null, [secret]));
        Assert.Equal(CredentialProfileKind.Unavailable,
            CredentialProfileKindResolver.GetKind(new CredentialProfile(Guid.NewGuid(), "Empty"), null, []));
    }
}
