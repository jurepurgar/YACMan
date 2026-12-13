using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Rdp;

public enum RdpGatewayUsage { Never, Always, Detect }
public enum RdpGatewayCredentials { Connection, SmartCard, Profile }

public sealed record RdpGatewaySettings : SettingsSection
{
    public static RdpGatewaySettings Default { get; } = new(RdpGatewayUsage.Never);

    public RdpGatewaySettings(RdpGatewayUsage usage, string? hostname = null,
        RdpGatewayCredentials credentials = RdpGatewayCredentials.Connection, ProfileReference? profile = null)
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
        if ((credentials == RdpGatewayCredentials.Profile) != (profile is not null))
        {
            throw new ArgumentException("A gateway profile is required only when profile credentials are selected.", nameof(profile));
        }
        Usage = usage;
        Hostname = hostname;
        Credentials = credentials;
        Profile = profile;
    }

    public RdpGatewayUsage Usage { get; }
    public string? Hostname { get; }
    public RdpGatewayCredentials Credentials { get; }
    public ProfileReference? Profile { get; }
    public override IEnumerable<ProfileReference> ProfileReferences => Profile is { } profile ? [profile] : [];
}
