using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.PowerShell;

public sealed class PowerShellRemotingPlan
{
    private PowerShellRemotingPlan(string host, PowerShellRemotingSettings settings)
    {
        Host = host;
        Settings = settings;
    }

    public string Host { get; }
    public PowerShellRemotingSettings Settings { get; }

    public static PowerShellRemotingPlan Create(ConnectionWorkspace workspace, Guid fileId, Guid entryId)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ConnectionDocument file = workspace.Files.FirstOrDefault(item => item.Id == fileId)
            ?? throw new KeyNotFoundException("The selected connection file is not open.");
        ConnectionEntry entry = file.FindEntry(entryId);
        if (entry.ConnectionType != ConnectionType.Rdp)
        {
            throw new NotSupportedException("PowerShell remoting is available for RDP servers only.");
        }
        PowerShellRemotingSettings settings = workspace.ResolveSection(fileId, entryId, PowerShellRemotingSettings.Default).Value;
        return new(entry.Host, settings);
    }
}
