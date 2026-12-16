using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Ssh;

public sealed class SshConnectionPlan
{
    private SshConnectionPlan(string host, SshConnectionSettings connection)
    {
        Host = host;
        Connection = connection;
    }

    public string Host { get; }
    public SshConnectionSettings Connection { get; }

    public static string FormatUsername(string username, string? domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        return string.IsNullOrWhiteSpace(domain) ? username : $"{username}@{domain}";
    }

    public static SshConnectionPlan Create(ConnectionWorkspace workspace, Guid fileId, Guid entryId)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ConnectionDocument file = workspace.Files.FirstOrDefault(item => item.Id == fileId)
            ?? throw new KeyNotFoundException("The selected connection file is not open.");
        ConnectionEntry entry = file.FindEntry(entryId);
        if (entry.ConnectionType != ConnectionType.Ssh)
        {
            throw new NotSupportedException("The selected connection is not an SSH connection.");
        }

        SshConnectionSettings settings = workspace.ResolveSection(fileId, entryId, SshConnectionSettings.Default).Value;
        return new(entry.Host, settings);
    }
}
