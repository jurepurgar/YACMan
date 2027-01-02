using YACMan.Core.ConnectionSettings.Mcp;

namespace YACMan.App.Mcp;

internal sealed record McpFileCopyResult(string DestinationPath, long BytesCopied);

internal static class McpFileCopy
{
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    public static TimeSpan GetOperationTimeout(string toolId) =>
        toolId is McpToolIds.CopyFileFromServer or McpToolIds.CopyFileToServer ? Timeout : TimeSpan.FromMinutes(2);

    public static string ValidateDestination(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (!Path.IsPathFullyQualified(destinationPath) || string.IsNullOrEmpty(Path.GetFileName(destinationPath)))
        {
            throw new ArgumentException("The destination must be an absolute file path, including a filename.", nameof(destinationPath));
        }
        string destination = Path.GetFullPath(destinationPath);
        if (Path.GetFileName(destination).Contains(':'))
        {
            throw new ArgumentException("Alternate data streams are not supported as destinations.", nameof(destinationPath));
        }
        return destination;
    }

    public static string ValidateSource(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        if (!Path.IsPathFullyQualified(sourcePath) || string.IsNullOrEmpty(Path.GetFileName(sourcePath)))
        {
            throw new ArgumentException("The source must be an absolute file path, including a filename.", nameof(sourcePath));
        }
        string source = Path.GetFullPath(sourcePath);
        if (Path.GetFileName(source).Contains(':'))
        {
            throw new ArgumentException("Alternate data streams are not supported as sources.", nameof(sourcePath));
        }
        return source;
    }

    public static async Task<long> WriteAsync(string destination, Func<Stream, CancellationToken, Task> copy, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(destination)!;
        string temporary = Path.Combine(directory, $".yacman-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            long length;
            await using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                created = true;
                await copy(stream, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                length = stream.Length;
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            created = false;
            return length;
        }
        finally
        {
            if (created)
            {
                File.Delete(temporary);
            }
        }
    }
}
