using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Core.ConnectionSettings.Rdp;

public enum RdpGatewayUsage { Never, Always, Detect }
public enum RdpGatewayCredentials { Connection, SmartCard, Profile, AccessToken, DirectPassword, DirectToken }

public sealed record RdpGatewaySettings : SettingsSection
{
    public static RdpGatewaySettings Default { get; } = new(RdpGatewayUsage.Never);

    public RdpGatewaySettings(RdpGatewayUsage usage, string? hostname = null,
        RdpGatewayCredentials credentials = RdpGatewayCredentials.Connection, ProfileReference? profile = null,
        SecretReference? directSecret = null)
    {
        if (!Enum.IsDefined(usage))
        {
            throw new ArgumentOutOfRangeException(nameof(usage));
        }
        if (!Enum.IsDefined(credentials))
        {
            throw new ArgumentOutOfRangeException(nameof(credentials));
        }
        if (usage == RdpGatewayUsage.Always && string.IsNullOrWhiteSpace(hostname))
        {
            throw new ArgumentException("A gateway hostname is required when the gateway is always used.", nameof(hostname));
        }
        if ((credentials is RdpGatewayCredentials.Profile or RdpGatewayCredentials.AccessToken) != (profile is not null))
        {
            throw new ArgumentException("A gateway profile is required only for profile or access-token credentials.", nameof(profile));
        }
        if ((credentials is RdpGatewayCredentials.DirectPassword or RdpGatewayCredentials.DirectToken) != (directSecret is not null))
        {
            throw new ArgumentException("A direct gateway secret is required only for direct credentials.", nameof(directSecret));
        }
        Usage = usage;
        Hostname = hostname;
        Credentials = credentials;
        Profile = profile;
        DirectSecret = directSecret;
    }

    public RdpGatewayUsage Usage { get; }
    public string? Hostname { get; }
    public RdpGatewayCredentials Credentials { get; }
    public ProfileReference? Profile { get; }
    public SecretReference? DirectSecret { get; }
    public override IEnumerable<ProfileReference> ProfileReferences => Profile is { } profile ? [profile] : [];
}
