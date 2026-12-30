using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Mcp;

public sealed record McpConnectionTree(IReadOnlyList<McpConnectionFile> Files);
public sealed record McpConnectionFile(Guid Id, string Name, IReadOnlyList<McpConnectionGroup> Groups);
public sealed record McpConnectionGroup(Guid Id, string Name, IReadOnlyList<McpConnectionGroup> Groups, IReadOnlyList<McpConnectionEntry> Servers);
public sealed record McpConnectionEntry(Guid Id, string Name, string Host, string Type, bool Connected, IReadOnlyList<string> ActiveSessionTypes);
public sealed record McpConnectionState(bool Connected, IReadOnlyList<string> ActiveSessionTypes);

public static class McpConnectionTreeBuilder
{
    public static McpConnectionTree Build(ConnectionWorkspace workspace, Func<Guid, Guid, Guid, McpConnectionState> getState)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(getState);
        List<McpConnectionFile> files = [];
        foreach (ConnectionDocument file in workspace.Files)
        {
            McpConnectionGroup[] groups = [.. file.Groups.Select(group => BuildGroup(file.Id, group)).OfType<McpConnectionGroup>()];
            if (IsVisible(file.Id, null) || groups.Length > 0)
            {
                files.Add(new(file.Id, file.Name, groups));
            }
        }
        return new(files);

        bool IsVisible(Guid fileId, Guid? nodeId) => workspace.ResolveSection(fileId, nodeId, McpAccessSettings.Default).Value.McpVisible;

        McpConnectionGroup? BuildGroup(Guid fileId, ConnectionGroup group)
        {
            McpConnectionGroup[] groups = [.. group.Groups.Select(child => BuildGroup(fileId, child)).OfType<McpConnectionGroup>()];
            List<McpConnectionEntry> servers = [];
            foreach (ConnectionEntry entry in group.Entries)
            {
                if (IsVisible(fileId, entry.Id))
                {
                    McpConnectionState state = getState(fileId, group.Id, entry.Id);
                    servers.Add(new(entry.Id, entry.Name, entry.Host, entry.ConnectionType.ToString(), state.Connected, state.ActiveSessionTypes));
                }
            }
            return IsVisible(fileId, group.Id) || groups.Length > 0 || servers.Count > 0
                ? new(group.Id, group.Name, groups, servers) : null;
        }
    }
}
