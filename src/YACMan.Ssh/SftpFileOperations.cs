using Renci.SshNet;
using Renci.SshNet.Sftp;
using System.Runtime.CompilerServices;
using System.Text;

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

public sealed record SftpReadRequest(string Path, int StartLine, int Limit) : SftpFileRequest(Path, Limit)
{
    internal override void Validate()
    {
        base.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(StartLine);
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

public sealed record SftpFileResult(IReadOnlyList<IReadOnlyDictionary<string, object?>> Items);

internal sealed record SftpDirectoryEntry(string FullName, string Name, bool IsDirectory, bool IsSymbolicLink, long Length);

internal static class SftpFileOperations
{
    private const int MaxScannedEntries = 100_000;
    private const int MaxScannedCharacters = 8 * 1024 * 1024;
    private const int MaxLineLength = 4096;

    public static Task<SftpFileResult> ExecuteAsync(SftpClient client, SftpFileRequest request, CancellationToken token) => request switch
    {
        SftpListRequest list => ListAsync((path, ct) => EnumerateAsync(client, path, ct), list, token),
        SftpReadRequest read => ReadFileAsync(client, read, token),
        SftpCopyRequest copy => CopyFileAsync(client, copy, token),
        _ => throw new NotSupportedException("The SFTP file operation is not supported.")
    };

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
        StringBuilder text = new(MaxLineLength);
        char[] buffer = new char[4096];
        int number = 1, scanned = 0;
        bool truncated = false, hasCharacters = false, afterCarriageReturn = false;

        void AddLine()
        {
            if (number >= request.StartLine)
            {
                items.Add(new Dictionary<string, object?> { ["LineNumber"] = number, ["Text"] = text.ToString(), ["Truncated"] = truncated });
            }
            number++;
            text.Clear();
            truncated = false;
            hasCharacters = false;
        }

        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0)
            {
                if (hasCharacters)
                {
                    AddLine();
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
                    if (character == '\n')
                    {
                        continue;
                    }
                }
                if (character is '\r' or '\n')
                {
                    AddLine();
                    if (items.Count == request.Limit)
                    {
                        return new(items);
                    }
                    afterCarriageReturn = character == '\r';
                    continue;
                }
                hasCharacters = true;
                if (number >= request.StartLine)
                {
                    if (text.Length < MaxLineLength)
                    {
                        text.Append(character);
                    }
                    else
                    {
                        truncated = true;
                    }
                }
            }
        }
    }
}
