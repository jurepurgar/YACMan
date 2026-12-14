using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Rdp;

public enum RdpServerAuthentication { AlwaysConnect, Warn, DoNotConnect }
public enum RdpCredentialProtection { None, RestrictedAdmin, RemoteCredentialGuard }

public sealed record RdpSecuritySettings : SettingsSection
{
    public static RdpSecuritySettings Default { get; } = new(
        RdpServerAuthentication.Warn, true, false, RdpCredentialProtection.None);

    public RdpSecuritySettings(RdpServerAuthentication serverAuthentication, bool enableCredSsp,
        bool useWebAccount, RdpCredentialProtection credentialProtection)
    {
        if (!Enum.IsDefined(serverAuthentication))
        {
            throw new ArgumentOutOfRangeException(nameof(serverAuthentication));
        }

        if (!Enum.IsDefined(credentialProtection))
        {
            throw new ArgumentOutOfRangeException(nameof(credentialProtection));
        }

        ServerAuthentication = serverAuthentication;
        EnableCredSsp = enableCredSsp;
        UseWebAccount = useWebAccount;
        CredentialProtection = credentialProtection;
    }

    public RdpServerAuthentication ServerAuthentication { get; }
    public bool EnableCredSsp { get; }
    public bool UseWebAccount { get; }
    public RdpCredentialProtection CredentialProtection { get; }
}
