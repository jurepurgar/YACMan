using YACMan.Core.ConnectionTree;

namespace YACMan.Core.ConnectionSettings.Mcp;

public static class McpToolIds
{
    public const string ReadConnectionTree = "read_connection_tree";
    public const string ListEventLogs = "list_event_logs";
    public const string ReadEventLog = "read_event_log";
    public const string ListFiles = "list_files";
    public const string ReadFile = "read_file";
    public const string EditFile = "edit_file";
    public const string CopyFileFromServer = "copy_file_from_server";
    public const string CopyFileToServer = "copy_file_to_server";
    public const string RunCommand = "run_command";

    public static IReadOnlyList<string> Actions { get; } = Array.AsReadOnly(new[] { ListEventLogs, ReadEventLog, ListFiles, ReadFile, EditFile, CopyFileFromServer, CopyFileToServer, RunCommand });
    public static IReadOnlyList<string> ReadOnly { get; } = Array.AsReadOnly(new[] { ReadConnectionTree, ListEventLogs, ReadEventLog, ListFiles, ReadFile });
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[] { ReadConnectionTree, ListEventLogs, ReadEventLog, ListFiles, ReadFile, EditFile, CopyFileFromServer, CopyFileToServer, RunCommand });
}

public sealed record McpToolTarget(Guid GroupId, ConnectionEntry Server);

public static class McpToolAccess
{
    public static McpToolTarget GetAllowedServer(ConnectionWorkspace workspace, Guid fileId, Guid serverId, string toolId)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolId);
        ConnectionDocument? file = workspace.Files.FirstOrDefault(item => item.Id == fileId);
        McpToolTarget? target = file is null ? null : Find(file.Groups, serverId);
        if (target is not null)
        {
            McpAccessSettings access = workspace.ResolveSection(fileId, serverId, McpAccessSettings.Default).Value;
            if (access.McpVisible && access.AllowedToolIds.Contains(toolId, StringComparer.Ordinal))
            {
                return target;
            }
        }
        // One message for both cases, so hidden servers cannot be probed.
        throw new UnauthorizedAccessException($"The server was not found, or '{toolId}' is not allowed for it.");
    }

    private static McpToolTarget? Find(IEnumerable<ConnectionGroup> groups, Guid serverId)
    {
        foreach (ConnectionGroup group in groups)
        {
            if (group.Entries.FirstOrDefault(entry => entry.Id == serverId) is { } server)
            {
                return new(group.Id, server);
            }
            if (Find(group.Groups, serverId) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }
}
