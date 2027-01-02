using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace YACMan.Ssh.Tests;

public sealed class SftpFileOperationsTests
{
    [Fact]
    public void CopyUsesFiveMinuteSftpOperationTimeout()
    {
        using MemoryStream destination = new();
        Assert.Equal(TimeSpan.FromMinutes(5), SshCommandService.GetFileOperationTimeout(new SftpCopyRequest("/file", destination)));
        Assert.Equal(TimeSpan.FromMinutes(5), SshCommandService.GetFileOperationTimeout(new SftpUploadRequest("/file", destination)));
        Assert.Equal(TimeSpan.FromMinutes(2), SshCommandService.GetFileOperationTimeout(new SftpReadRequest("/file", 1, 1)));
        Assert.Equal(TimeSpan.FromMinutes(2), SshCommandService.GetFileOperationTimeout(new SftpListRequest("/", false, 0, 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(262145)]
    public async Task UploadStagesBytesAndRechecksBeforeCommit(int length)
    {
        byte[] bytes = Enumerable.Range(0, length).Select(index => (byte)(index % 256)).ToArray();
        using MemoryStream source = new(bytes);
        MemoryStream staging = new();
        bool checkedPolicy = false, committed = false, cleaned = false;
        await SftpFileOperations.UploadAsync(source, "/file.tmp", _ => Task.FromResult<Stream>(staging), _ =>
        {
            Assert.True(checkedPolicy);
            Assert.Equal(bytes, staging.ToArray());
            committed = true;
            return Task.CompletedTask;
        }, () => cleaned = true, _ =>
        {
            checkedPolicy = true;
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);
        Assert.True(committed);
        Assert.False(cleaned);
    }

    [Fact]
    public async Task UploadCleansStagingIfPolicyChangesBeforeCommit()
    {
        using MemoryStream source = new([0, 255]);
        bool committed = false, cleaned = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SftpFileOperations.UploadAsync(source, "/file.tmp",
            _ => Task.FromResult<Stream>(new MemoryStream()), _ => { committed = true; return Task.CompletedTask; },
            () => cleaned = true, _ => throw new UnauthorizedAccessException("permission changed"), TestContext.Current.CancellationToken));
        Assert.True(cleaned);
        Assert.False(committed);
    }

    [Fact]
    public async Task CancelledUploadCleansStagingBeforeCommit()
    {
        using MemoryStream source = new([1, 2]);
        using CancellationTokenSource cancellation = new();
        bool committed = false, cleaned = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SftpFileOperations.UploadAsync(source, "/file.tmp",
            _ => Task.FromResult<Stream>(new MemoryStream()), _ => { committed = true; return Task.CompletedTask; },
            () => cleaned = true, _ => { cancellation.Cancel(); return Task.CompletedTask; }, cancellation.Token));
        Assert.True(cleaned);
        Assert.False(committed);
    }

    [Fact]
    public async Task UploadReportsCleanupFailureAndUncertainCommit()
    {
        using MemoryStream source = new([1]);
        IOException error = await Assert.ThrowsAsync<IOException>(() => SftpFileOperations.UploadAsync(source, "/file.tmp",
            _ => Task.FromResult<Stream>(new MemoryStream()), _ => throw new IOException("connection lost"),
            () => throw new IOException("cleanup failed"), null, TestContext.Current.CancellationToken));
        Assert.Contains("/file.tmp", error.Message);
        Assert.Contains("may have been replaced", error.Message);
        AggregateException failures = Assert.IsType<AggregateException>(error.InnerException);
        Assert.Equal(2, failures.InnerExceptions.Count);
    }

    [Fact]
    public async Task EditWritesExactReplacementInPlace()
    {
        using MemoryStream stream = new();
        await stream.WriteAsync(Encoding.UTF8.GetBytes("first\r\nsetting=old\n"), TestContext.Current.CancellationToken);
        stream.Position = 0;
        SftpFileResult result = await SftpFileOperations.EditAsync(stream, new("/file", "setting=old", "setting=new"),
            _ => Task.CompletedTask, TestContext.Current.CancellationToken);
        Assert.Equal("first\r\nsetting=new\n", Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal((int)stream.Length, result.Items[0]["BytesWritten"]);
    }

    [Fact]
    public async Task EditReportsPartialWriteFailure()
    {
        using PartialWriteStream stream = new(Encoding.UTF8.GetBytes("setting=old"));
        IOException error = await Assert.ThrowsAsync<IOException>(() => SftpFileOperations.EditAsync(stream,
            new("/file", "old", "new"), null, TestContext.Current.CancellationToken));
        Assert.Contains("may be partially changed", error.Message);
        Assert.NotEqual("setting=old", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task EditDetectsConcurrentChangesBeforeWriting()
    {
        using MemoryStream stream = new();
        await stream.WriteAsync(Encoding.UTF8.GetBytes("setting=old"), TestContext.Current.CancellationToken);
        stream.Position = 0;
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => SftpFileOperations.EditAsync(stream,
            new("/file", "old", "new"), async token =>
            {
                stream.Position = 0;
                await stream.WriteAsync(Encoding.UTF8.GetBytes("changed=old"), token);
            }, TestContext.Current.CancellationToken));
        Assert.Contains("changed during editing", error.Message);
        Assert.Equal("changed=old", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task EditDenialLeavesFileUnchanged()
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes("setting=old"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SftpFileOperations.EditAsync(stream,
            new("/file", "old", "new"), _ => throw new UnauthorizedAccessException(), TestContext.Current.CancellationToken));
        Assert.Equal("setting=old", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public async Task DirectoryListingSupportsRecursionPagingAndDoesNotFollowLinks()
    {
        Dictionary<string, SftpDirectoryEntry[]> directories = new()
        {
            ["/root"] = [new("/root/.", ".", true, false, 0), new("/root/..", "..", true, false, 0),
                new("/root/file", "file", false, false, 5), new("/root/folder", "folder", true, false, 0),
                new("/root/link", "link", true, true, 0)],
            ["/root/folder"] = [new("/root/folder/child", "child", false, false, 12)]
        };
        List<string> visited = [];
        async IAsyncEnumerable<SftpDirectoryEntry> Enumerate(string path, [EnumeratorCancellation] CancellationToken token)
        {
            visited.Add(path);
            foreach (SftpDirectoryEntry entry in directories[path])
            {
                token.ThrowIfCancellationRequested();
                yield return entry;
            }
            await Task.CompletedTask;
        }

        SftpFileResult flat = await SftpFileOperations.ListAsync(Enumerate, new("/root", false, 0, 10), TestContext.Current.CancellationToken);
        Assert.Equal(3, flat.Items.Count);
        Assert.Equal(["/root"], visited);
        visited.Clear();
        SftpFileResult all = await SftpFileOperations.ListAsync(Enumerate, new("/root", true, 0, 10), TestContext.Current.CancellationToken);
        SftpFileResult page = await SftpFileOperations.ListAsync(Enumerate, new("/root", true, 1, 2), TestContext.Current.CancellationToken);
        Assert.Equal(["file", "folder", "link", "child"], all.Items.Select(item => item["Name"]));
        Assert.Equal(["folder", "link"], page.Items.Select(item => item["Name"]));
        Assert.Equal(5L, all.Items[0]["Size"]);
        Assert.Null(all.Items[1]["Size"]);
        Assert.DoesNotContain("/root/link", visited);
    }

    [Fact]
    public async Task DirectoryScanLimitAndInvalidRemoteNamesFailExplicitly()
    {
        static async IAsyncEnumerable<SftpDirectoryEntry> Entries(string path, [EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            if (path == "/bad")
            {
                yield return new("/bad/../other", "../other", true, false, 0);
                yield break;
            }
            for (int index = 0; index < 100_001; index++)
            {
                token.ThrowIfCancellationRequested();
                yield return new($"/root/{index}", $"{index}", false, false, 0);
            }
        }
        InvalidOperationException invalid = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SftpFileOperations.ListAsync(Entries, new("/bad", true, 0, 1), TestContext.Current.CancellationToken));
        Assert.Contains("invalid directory entry", invalid.Message);
        InvalidOperationException limit = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SftpFileOperations.ListAsync(Entries, new("/root", false, 100_001, 1), TestContext.Current.CancellationToken));
        Assert.Contains("scan limit", limit.Message);
    }

    [Theory]
    [InlineData("first\nsecond\nthird", 2, 2, "second", "third")]
    [InlineData("first\r\nsecond\r\nthird", 2, 2, "second", "third")]
    [InlineData("first\rsecond\rthird", 2, 2, "second", "third")]
    [InlineData("first\n\nthird\n", 2, 2, "", "third")]
    public async Task ReadsRequestedLinesAndHandlesLineEndings(string content, int start, int limit, string first, string second)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(content));
        SftpFileResult result = await SftpFileOperations.ReadAsync(stream, new("/file", start, limit), TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(start, result.Items[0]["LineNumber"]);
        Assert.Equal(first, result.Items[0]["Text"]);
        Assert.Equal(second, result.Items[1]["Text"]);
    }

    [Fact]
    public async Task LongLinesAreReturnedCompleteWithoutLosingFollowingLine()
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(new string('x', 5000) + "\r\nend"));
        SftpFileResult result = await SftpFileOperations.ReadAsync(stream, new("/file", 1, 2), TestContext.Current.CancellationToken);
        Assert.Equal(new string('x', 5000), result.Items[0]["Text"]);
        Assert.Equal(false, result.Items[0]["Truncated"]);
        Assert.Equal("\r\n", result.Items[0]["LineEnding"]);
        Assert.Equal("end", result.Items[1]["Text"]);
        Assert.Equal("", result.Items[1]["LineEnding"]);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public async Task ProbeDetectsNextLineWithoutReadingIt(string ending)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes("first" + ending + new string('x', 1024 * 1024 + 1)));
        SftpFileResult result = await SftpFileOperations.ReadAsync(stream, new("/file", 1, 2, ProbeLast: true), TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal("first", result.Items[0]["Text"]);
        Assert.Equal(ending, result.Items[0]["LineEnding"]);
        Assert.Equal(2, result.Items[1]["LineNumber"]);
    }

    [Fact]
    public async Task EmptyFilesAndRangesBeyondEndReturnNoLines()
    {
        using MemoryStream empty = new();
        using MemoryStream shortFile = new(Encoding.UTF8.GetBytes("a\nb\n"));
        Assert.Empty((await SftpFileOperations.ReadAsync(empty, new("/file", 1, 10), TestContext.Current.CancellationToken)).Items);
        Assert.Empty((await SftpFileOperations.ReadAsync(shortFile, new("/file", 3, 10), TestContext.Current.CancellationToken)).Items);
    }

    [Fact]
    public async Task InvalidTextAndExcessiveScansAreReported()
    {
        using MemoryStream invalid = new([0x61, 0xff]);
        await Assert.ThrowsAnyAsync<DecoderFallbackException>(() => SftpFileOperations.ReadAsync(invalid, new("/file", 1, 10), TestContext.Current.CancellationToken));
        using MemoryStream large = new(Encoding.UTF8.GetBytes(new string('x', 8 * 1024 * 1024 + 1)));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => SftpFileOperations.ReadAsync(large, new("/file", 2, 10), TestContext.Current.CancellationToken));
        Assert.Contains("scan limit", error.Message);
        using MemoryStream longLine = new(Encoding.UTF8.GetBytes(new string('x', 1024 * 1024 + 1)));
        InvalidOperationException outputError = await Assert.ThrowsAsync<InvalidOperationException>(() => SftpFileOperations.ReadAsync(longLine, new("/file", 1, 1), TestContext.Current.CancellationToken));
        Assert.Contains("response limit", outputError.Message);
    }

    [Fact]
    public void InvalidRequestsAreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SftpListRequest("/root", true, -1, 1).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SftpListRequest("/root", true, 0, 502).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SftpReadRequest("/file", 0, 1).Validate());
        Assert.Throws<ArgumentException>(() => new SftpReadRequest("bad\0path", 1, 1).Validate());
        using MemoryStream source = new();
        Assert.Throws<ArgumentException>(() => new SftpUploadRequest("/directory/", source).Validate());
        Assert.Throws<ArgumentException>(() => new SftpUploadRequest("bad\0path", source).Validate());
    }

    private sealed class PartialWriteStream(byte[] content) : MemoryStream(content)
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteAsync(buffer[..^1], cancellationToken);
            throw new IOException("Connection lost");
        }
    }

    [Fact]
    public async Task EnumerationErrorsAndCancellationAreNotSwallowed()
    {
        static async IAsyncEnumerable<SftpDirectoryEntry> Fail(string path, [EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            yield return new("/root/file", "file", false, false, 1);
            throw new IOException("access denied");
        }
        IOException error = await Assert.ThrowsAsync<IOException>(() => SftpFileOperations.ListAsync(Fail, new("/root", true, 0, 10), TestContext.Current.CancellationToken));
        Assert.Equal("access denied", error.Message);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SftpFileOperations.ListAsync(Fail, new("/root", true, 0, 10), cancellation.Token));
    }
}
