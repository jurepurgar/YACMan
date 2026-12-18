using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionTree;

public enum CredentialProfileKind { Unavailable, UsernamePassword, Laps, GatewayToken, SshKeyFile }

public static class CredentialProfileKindResolver
{
    public static CredentialProfileKind GetKind(CredentialProfile profile, Guid? profileFileId, IEnumerable<ProtectedSecret> secrets)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(secrets);
        if (profile.Laps is not null)
        {
            return CredentialProfileKind.Laps;
        }
        if (profile.Secret is not { } reference || reference.FileId != profileFileId)
        {
            return CredentialProfileKind.Unavailable;
        }
        ProtectedSecret? secret = secrets.FirstOrDefault(item => item.Reference == reference);
        return secret?.Kind switch
        {
            SecretKind.UsernamePassword => CredentialProfileKind.UsernamePassword,
            SecretKind.GatewayToken => CredentialProfileKind.GatewayToken,
            SecretKind.SshKeyFile => CredentialProfileKind.SshKeyFile,
            _ => CredentialProfileKind.Unavailable
        };
    }
}
