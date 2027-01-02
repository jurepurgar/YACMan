using Renci.SshNet;
using Renci.SshNet.Sftp;
using System.Runtime.CompilerServices;
using System.Text;
using YACMan.Core.ConnectionSettings.Mcp;

namespace YACMan.Ssh;

public abstract record SftpFileRequest(string Path, int Limit)
{
    internal virtual void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Path);
        if (Path.Contains('\0'))
        {
            throw new ArgumentException("The path cannot contain a NUL character.", nameof(Path));
        }
        if (Limit is < 1 or > 501)
        {
            throw new ArgumentOutOfRangeException(nameof(Limit));
        }
    }
}

public sealed record SftpListRequest(string Path, bool Recursive, int Offset, int Limit) : SftpFileRequest(Path, Limit)
{
    internal override void Validate()
    {
        base.Validate();
        ArgumentOutOfRangeException.ThrowIfNegative(Offset);
    }
}

public sealed record SftpReadRequest(string Path, int StartLine, int Limit, bool ProbeLast = false) : SftpFileRequest(Path, Limit)
{
    internal override void Validate()
    {
        base.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(StartLine);
    }
}

public sealed record SftpEditRequest(string Path, string OldText, string NewText) : SftpFileRequest(Path, 1)
{
    internal override void Validate()
    {
        base.Validate();
        ArgumentException.ThrowIfNullOrEmpty(OldText);
        ArgumentNullException.ThrowIfNull(NewText);
        if (OldText.Contains('\0') || NewText.Contains('\0') || OldText.Length > 16384 || NewText.Length > 16384)
        {
            throw new ArgumentException("Edit inputs cannot contain NUL and must each be at most 16384 characters.");
        }
    }
}

public sealed record SftpCopyRequest(string Path, Stream Destination) : SftpFileRequest(Path, 1)
{
    internal override void Validate()
    {
        base.Validate();
        ArgumentNullException.ThrowIfNull(Destination);
        if (!Destination.CanWrite)
        {
            throw new ArgumentException("The destination stream must be writable.", nameof(Destination));
        }
    }
}

public sealed record SftpUploadRequest(string Path, Stream Source) : SftpFileRequest(Path, 1)
{
    internal override void Validate()
    {
        base.Validate();
        ArgumentNullException.ThrowIfNull(Source);
        if (!Source.CanRead)
        {
            throw new ArgumentException("The source stream must be readable.", nameof(Source));
        }
        if (Path.EndsWith('/'))
        {
            throw new ArgumentException("The destination must include a filename.", nameof(Path));
        }
    }
}

public sealed record SftpFileResult(IReadOnlyList<IReadOnlyDictionary<string, object?>> Items);

internal sealed record SftpDirectoryEntry(string FullName, string Name, bool IsDirectory, bool IsSymbolicLink, long Length);

internal static class SftpFileOperations
{
    private const int MaxScannedEntries = 100_000;
    private const int MaxScannedCharacters = 8 * 1024 * 1024;
    private const int MaxReturnedCharacters = 1024 * 1024;

    public static Task<SftpFileResult> ExecuteAsync(SftpClient client, SftpFileRequest request,
        Func<CancellationToken, Task>? beforeCommit, CancellationToken token) => request switch
        {
            SftpListRequest list => ListAsync((path, ct) => EnumerateAsync(client, path, ct), list, token),
            SftpReadRequest read => ReadFileAsync(client, read, token),
            SftpEditRequest edit => EditFileAsync(client, edit, beforeCommit, token),
            SftpCopyRequest copy => CopyFileAsync(client, copy, token),
            SftpUploadRequest upload => UploadFileAsync(client, upload, beforeCommit, token),
            _ => throw new NotSupportedException("The SFTP file operation is not supported.")
        };

    private static async Task<SftpFileResult> EditFileAsync(SftpClient client, SftpEditRequest request,
        Func<CancellationToken, Task>? beforeCommit, CancellationToken token)
    {
        Stream stream = await Task.Run(() => client.Open(request.Path, FileMode.Open, FileAccess.ReadWrite), token).ConfigureAwait(false);
        Exception? failure = null;
        try
        {
            return await EditAsync(stream, request, beforeCommit, token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try
            {
                stream.Dispose();
            }
            catch (Exception closeError)
            {
                throw new IOException("Closing the edited file failed; the remote file may be partially changed if writing began.",
                    failure is null ? closeError : new AggregateException(failure, closeError));
            }
        }
    }

    internal static async Task<SftpFileResult> EditAsync(Stream stream, SftpEditRequest request,
        Func<CancellationToken, Task>? beforeCommit, CancellationToken token)
    {
        byte[] original = await McpTextFile.ReadAsync(stream, token).ConfigureAwait(false);
        byte[] edited = McpTextFile.Decode(original).Replace(request.OldText, request.NewText);
        if (beforeCommit is not null)
        {
            await beforeCommit(token).ConfigureAwait(false);
        }
        stream.Position = 0;
        byte[] current = await McpTextFile.ReadAsync(stream, token).ConfigureAwait(false);
        if (!original.AsSpan().SequenceEqual(current))
        {
            throw new InvalidOperationException("The file changed during editing; no replacement was made.");
        }
        token.ThrowIfCancellationRequested();
        try
        {
            stream.Position = 0;
            await stream.WriteAsync(edited, token).ConfigureAwait(false);
            stream.SetLength(edited.Length);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            throw new IOException("The in-place edit failed; the remote file may be partially changed.", error);
        }
        return new([new Dictionary<string, object?> { ["BytesWritten"] = edited.Length }]);
    }

    private static Task<SftpFileResult> UploadFileAsync(SftpClient client, SftpUploadRequest request,
        Func<CancellationToken, Task>? beforeCommit, CancellationToken token)
    {
        string temporary = request.Path + $".yacman-{Guid.NewGuid():N}.tmp";
        return UploadAsync(request.Source, temporary,
            ct => Task.Run<Stream>(() => client.Open(temporary, FileMode.CreateNew, FileAccess.Write), ct),
            ct => Task.Run(() => client.RenameFile(temporary, request.Path, isPosix: true), ct),
            () => client.DeleteFile(temporary), beforeCommit, token);
    }

    internal static async Task<SftpFileResult> UploadAsync(Stream source, string temporary,
        Func<CancellationToken, Task<Stream>> open, Func<CancellationToken, Task> commit, Action cleanup,
        Func<CancellationToken, Task>? beforeCommit, CancellationToken token)
    {
        bool created = false;
        bool committing = false;
        try
        {
            using (Stream destination = await open(token).ConfigureAwait(false))
            {
                created = true;
                await source.CopyToAsync(destination, token).ConfigureAwait(false);
                await destination.FlushAsync(token).ConfigureAwait(false);
            }
            if (beforeCommit is not null)
            {
                await beforeCommit(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            committing = true;
            await commit(token).ConfigureAwait(false);
            created = false;
            return new([]);
        }
        catch (Exception error) when (created)
        {
            try
            {
                cleanup();
            }
            catch (Exception cleanupError)
            {
                throw new IOException($"Upload failed and temporary remote file '{temporary}' could not be removed; the destination may have been replaced if the connection failed during rename.", new AggregateException(error, cleanupError));
            }
            if (committing)
            {
                throw new IOException("Upload failed during commit; the remote destination may have been replaced.", error);
            }
            throw;
        }
        catch (Exception error)
        {
            throw new IOException($"Upload staging failed; a temporary remote file may remain at '{temporary}'.", error);
        }
    }

    private static async Task<SftpFileResult> CopyFileAsync(SftpClient client, SftpCopyRequest request, CancellationToken token)
    {
        using Stream source = await Task.Run(() => client.OpenRead(request.Path), token).ConfigureAwait(false);
        await source.CopyToAsync(request.Destination, token).ConfigureAwait(false);
        return new([]);
    }

    private static async IAsyncEnumerable<SftpDirectoryEntry> EnumerateAsync(SftpClient client, string path,
        [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (ISftpFile entry in client.ListDirectoryAsync(path, token).ConfigureAwait(false))
        {
            yield return new(entry.FullName, entry.Name, entry.IsDirectory, entry.IsSymbolicLink, entry.Length);
        }
    }

    internal static async Task<SftpFileResult> ListAsync(Func<string, CancellationToken, IAsyncEnumerable<SftpDirectoryEntry>> enumerate,
        SftpListRequest request, CancellationToken token)
    {
        List<IReadOnlyDictionary<string, object?>> items = [];
        Stack<string> pending = new();
        pending.Push(request.Path);
        int scanned = 0;
        while (pending.TryPop(out string? directory))
        {
            await foreach (SftpDirectoryEntry entry in enumerate(directory, token).WithCancellation(token).ConfigureAwait(false))
            {
                if (entry.Name is "." or "..")
                {
                    continue;
                }
                if (entry.Name.Contains('/') || entry.Name.Contains('\0'))
                {
                    throw new InvalidOperationException("The SFTP server returned an invalid directory entry name.");
                }
                if (++scanned > MaxScannedEntries)
                {
                    throw new InvalidOperationException($"SFTP directory listing exceeded the scan limit of {MaxScannedEntries} entries.");
                }
                if (request.Recursive && entry.IsDirectory && !entry.IsSymbolicLink)
                {
                    pending.Push(entry.FullName);
                }
                if (scanned <= request.Offset)
                {
                    continue;
                }
                items.Add(new Dictionary<string, object?>
                {
                    ["Path"] = entry.FullName,
                    ["Name"] = entry.Name,
                    ["IsDirectory"] = entry.IsDirectory,
                    ["Size"] = entry.IsDirectory ? null : entry.Length
                });
                if (items.Count == request.Limit)
                {
                    return new(items);
                }
            }
        }
        return new(items);
    }

    private static async Task<SftpFileResult> ReadFileAsync(SftpClient client, SftpReadRequest request, CancellationToken token)
    {
        // Opening an SFTP stream is synchronous; the service closes the client on cancellation.
        try
        {
            using Stream stream = await Task.Run(() => client.OpenRead(request.Path), token).ConfigureAwait(false);
            return await ReadAsync(stream, request, token).ConfigureAwait(false);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    internal static async Task<SftpFileResult> ReadAsync(Stream stream, SftpReadRequest request, CancellationToken token)
    {
        using StreamReader reader = new(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        List<IReadOnlyDictionary<string, object?>> items = [];
        StringBuilder text = new();
        char[] buffer = new char[4096];
        int number = 1, scanned = 0, returned = 0;
        bool hasCharacters = false, afterCarriageReturn = false;

        void AddLine(string ending)
        {
            if (number >= request.StartLine)
            {
                returned += ending.Length;
                if (returned > MaxReturnedCharacters)
                {
                    throw new InvalidOperationException($"File read exceeded the {MaxReturnedCharacters}-character response limit; request a smaller range.");
                }
                items.Add(new Dictionary<string, object?> { ["LineNumber"] = number, ["Text"] = text.ToString(), ["LineEnding"] = ending, ["Truncated"] = false });
            }
            number++;
            text.Clear();
            hasCharacters = false;
        }

        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0)
            {
                if (afterCarriageReturn)
                {
                    AddLine("\r");
                }
                else if (hasCharacters)
                {
                    AddLine("");
                }
                return new(items);
            }
            foreach (char character in buffer.AsSpan(0, count))
            {
                token.ThrowIfCancellationRequested();
                if (++scanned > MaxScannedCharacters)
                {
                    throw new InvalidOperationException($"SFTP file read exceeded the scan limit of {MaxScannedCharacters} characters.");
                }
                if (afterCarriageReturn)
                {
                    afterCarriageReturn = false;
                    AddLine(character == '\n' ? "\r\n" : "\r");
                    if (items.Count == request.Limit)
                    {
                        return new(items);
                    }
                    if (character == '\n')
                    {
                        continue;
                    }
                }
                if (request.ProbeLast && number >= request.StartLine && items.Count == request.Limit - 1)
                {
                    items.Add(new Dictionary<string, object?> { ["LineNumber"] = number });
                    return new(items);
                }
                if (character == '\r')
                {
                    afterCarriageReturn = true;
                    continue;
                }
                if (character == '\n')
                {
                    AddLine("\n");
                    if (items.Count == request.Limit)
                    {
                        return new(items);
                    }
                    continue;
                }
                hasCharacters = true;
                if (number >= request.StartLine)
                {
                    if (++returned > MaxReturnedCharacters)
                    {
                        throw new InvalidOperationException($"File read exceeded the {MaxReturnedCharacters}-character response limit; request a smaller range.");
                    }
                    text.Append(character);
                }
            }
        }
    }
}
