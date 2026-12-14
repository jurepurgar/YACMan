using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Rdp;

public sealed class RdpConnectionPlan
{
    private RdpConnectionPlan(string host, RdpConnectionSettings connection, RdpSecuritySettings? security, RdpLocalResourcesSettings? resources)
    {
        Host = host;
        Connection = connection;
        Security = security;
        Resources = resources;
    }

    public string Host { get; }
    public RdpConnectionSettings Connection { get; }
    public RdpSecuritySettings? Security { get; }
    public RdpLocalResourcesSettings? Resources { get; }

    public static RdpConnectionPlan Create(ConnectionWorkspace workspace, Guid fileId, Guid entryId)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ConnectionDocument file = workspace.Files.FirstOrDefault(item => item.Id == fileId)
            ?? throw new KeyNotFoundException("The selected connection file is not open.");
        ConnectionEntry entry = file.Groups.SelectMany(group => group.Entries).FirstOrDefault(item => item.Id == entryId)
            ?? throw new KeyNotFoundException("The selected server is no longer available.");
        if (entry.ConnectionType != ConnectionType.Rdp)
        {
            throw new NotSupportedException("Only RDP connections are supported.");
        }

        RdpConnectionSettings connection = workspace.ResolveSection(fileId, entryId, RdpConnectionSettings.Default).Value;
        RdpGatewaySettings gateway = workspace.ResolveSection(fileId, entryId, RdpGatewaySettings.Default).Value;
        RdpLocalResourcesSettings? resources = workspace.ResolveSection<RdpLocalResourcesSettings>(fileId, entryId)?.Value;
        RdpSecuritySettings? security = workspace.ResolveSection<RdpSecuritySettings>(fileId, entryId)?.Value;
        if (gateway.Usage != RdpGatewayUsage.Never)
        {
            throw new NotSupportedException("RDP gateway connections are not yet supported.");
        }

        if (resources is { WebAuthn: true })
        {
            throw new NotSupportedException("WebAuthn redirection cannot be enabled by the embedded RDP client.");
        }

        if (resources is { Drives: RdpDriveRedirection.Selected, SelectedDrives.Count: 0 })
        {
            throw new ArgumentException("Specify at least one drive for selected drive redirection.");
        }

        if (security is { UseWebAccount: true } or { CredentialProtection: not RdpCredentialProtection.None })
        {
            throw new NotSupportedException("Web account sign-in and credential protection modes are not yet supported.");
        }

        return new(entry.Host, connection, security, resources);
    }
}
