using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Ssh;

namespace YACMan.App.Mcp.Tools;

internal sealed class McpFileTools(McpFileRunner runner)
{
    private const int MaxItems = 500;

    [McpServerTool(Name = McpToolIds.ListFiles, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("List files and folders on one server, optionally recursively. Get fileId and serverId from read_connection_tree.")]
    public Task<McpPowerShellResult> ListFilesAsync(RequestContext<CallToolRequestParams> context,
        [Description("ID of the connection file.")] Guid fileId,
        [Description("ID of the server.")] Guid serverId,
        [Description("Literal directory path on the remote server.")] string path,
        [Description("Include descendants without following directory symbolic links.")] bool recursive = false,
        [Description("Number of entries to skip; directory changes may affect pagination.")] int offset = 0,
        [Description("Maximum entries to return, from 1 to 500.")] int maxItems = 100,
        CancellationToken cancellationToken = default)
    {
        Validate(path, maxItems);
        if (offset < 0)
        {
            throw new McpException("offset must not be negative.");
        }
        return runner.RunAsync(context, McpToolIds.ListFiles, fileId, serverId, McpFileScripts.List, new SftpListRequest(path, recursive, offset, maxItems + 1),
            new Dictionary<string, object?> { ["Operation"] = "list", ["Path"] = path, ["Recursive"] = recursive, ["Offset"] = offset },
            maxItems, cancellationToken);
    }

    [McpServerTool(Name = McpToolIds.ReadFile, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read a range of text lines from one remote file. Lines are numbered from 1. Long lines are truncated.")]
    public Task<McpPowerShellResult> ReadFileAsync(RequestContext<CallToolRequestParams> context,
        [Description("ID of the connection file.")] Guid fileId,
        [Description("ID of the server.")] Guid serverId,
        [Description("Literal file path on the remote server.")] string path,
        [Description("First line to return, starting at 1.")] int startLine = 1,
        [Description("Maximum lines to return, from 1 to 500.")] int maxLines = 100,
        CancellationToken cancellationToken = default)
    {
        Validate(path, maxLines);
        if (startLine < 1)
        {
            throw new McpException("startLine must be at least 1.");
        }
        return runner.RunAsync(context, McpToolIds.ReadFile, fileId, serverId, McpFileScripts.Read, new SftpReadRequest(path, startLine, maxLines + 1),
            new Dictionary<string, object?> { ["Operation"] = "read", ["Path"] = path, ["StartLine"] = startLine },
            maxLines, cancellationToken);
    }

    [McpServerTool(Name = McpToolIds.CopyFileFromServer, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Copy one remote file to an exact local file path on the computer running YACMan. An existing destination is replaced.")]
    public Task<McpFileCopyResult> CopyFileFromServerAsync(RequestContext<CallToolRequestParams> context,
        [Description("ID of the connection file.")] Guid fileId,
        [Description("ID of the server.")] Guid serverId,
        [Description("Literal file path on the remote server.")] string path,
        [Description("Absolute local destination file path, including the filename.")] string destinationPath,
        CancellationToken cancellationToken = default)
    {
        Validate(path, 1);
        return runner.CopyFromServerAsync(context, fileId, serverId, path, destinationPath, cancellationToken);
    }

    [McpServerTool(Name = McpToolIds.CopyFileToServer, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Copy one local file from the computer running YACMan to an exact remote file path. An existing destination is replaced.")]
    public Task<McpFileCopyResult> CopyFileToServerAsync(RequestContext<CallToolRequestParams> context,
        [Description("ID of the connection file.")] Guid fileId,
        [Description("ID of the server.")] Guid serverId,
        [Description("Absolute local source file path on the computer running YACMan.")] string sourcePath,
        [Description("Literal destination file path on the remote server, including the filename.")] string destinationPath,
        CancellationToken cancellationToken = default)
    {
        Validate(destinationPath, 1);
        return runner.CopyToServerAsync(context, fileId, serverId, sourcePath, destinationPath, cancellationToken);
    }

    private static void Validate(string path, int maxItems)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
        {
            throw new McpException("A nonempty literal path without NUL characters is required.");
        }
        if (maxItems is < 1 or > MaxItems)
        {
            throw new McpException($"The maximum number of items must be between 1 and {MaxItems}.");
        }
    }
}
