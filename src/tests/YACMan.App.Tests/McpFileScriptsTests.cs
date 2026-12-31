using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text;
using Xunit;
using YACMan.App.Mcp;
using YACMan.App.Mcp.Tools;
using YACMan.PowerShell;

namespace YACMan.App.Tests;

public sealed class McpFileScriptsTests
{
    [Fact]
    public async Task ListingRespectsRecursionAndOffset()
    {
        using FileFixture files = new();
        await using PowerShellConnection connection = CreateConnection();
        IReadOnlyList<PSObject> flat = await ListAsync(connection, files.Root, false, 0, 100);
        IReadOnlyList<PSObject> all = await ListAsync(connection, files.Root, true, 0, 100);
        IReadOnlyList<PSObject> page = await ListAsync(connection, files.Root, true, 1, 2);

        Assert.Equal(2, flat.Count);
        Assert.DoesNotContain(flat, item => (string)item.Properties["Name"].Value == "nested.txt");
        Assert.Equal(3, all.Count);
        Assert.Contains(all, item => (string)item.Properties["Name"].Value == "nested.txt");
        Assert.Equal(all.Skip(1).Take(2).Select(item => item.Properties["Path"].Value),
            page.Select(item => item.Properties["Path"].Value));
    }

    [Fact]
    public async Task ReadingReturnsRequestedLinesWithoutTruncation()
    {
        using FileFixture files = new();
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Read,
            new Dictionary<string, object?> { ["Path"] = files.File, ["StartLine"] = 2, ["Limit"] = 2 }, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Output.Count);
        Assert.Equal(2, result.Output[0].Properties["LineNumber"].Value);
        Assert.Equal("second", result.Output[0].Properties["Text"].Value);
        Assert.Equal(false, result.Output[0].Properties["Truncated"].Value);
        Assert.Equal(3, result.Output[1].Properties["LineNumber"].Value);
        Assert.Equal(new string('x', 5000), result.Output[1].Properties["Text"].Value);
        Assert.Equal(false, result.Output[1].Properties["Truncated"].Value);
        Assert.Equal("\n", result.Output[1].Properties["LineEnding"].Value);

        PowerShellScriptResult pastEnd = await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Read,
            new Dictionary<string, object?> { ["Path"] = files.File, ["StartLine"] = 20, ["Limit"] = 2 }, TestContext.Current.CancellationToken);
        Assert.Empty(pastEnd.Output);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public async Task ReadingProbesNextLineWithoutReadingIt(string ending)
    {
        using FileFixture files = new();
        await System.IO.File.WriteAllTextAsync(files.File, "first" + ending + new string('x', 1024 * 1024 + 1), TestContext.Current.CancellationToken);
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Read,
            new Dictionary<string, object?> { ["Path"] = files.File, ["StartLine"] = 1, ["Limit"] = 2, ["ProbeLast"] = true }, TestContext.Current.CancellationToken);
        Assert.Equal(2, result.Output.Count);
        Assert.Equal("first", result.Output[0].Properties["Text"].Value);
        Assert.Equal(ending, result.Output[0].Properties["LineEnding"].Value);
        Assert.Equal(2, result.Output[1].Properties["LineNumber"].Value);
    }

    [Fact]
    public async Task ReadingSucceedsWhileFileIsOpenForWriting()
    {
        using FileFixture files = new();
        using FileStream writer = new(files.File, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Read,
            new Dictionary<string, object?> { ["Path"] = files.File, ["StartLine"] = 1, ["Limit"] = 2 }, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Output.Count);
        Assert.Equal("first", result.Output[0].Properties["Text"].Value);
        Assert.Equal("second", result.Output[1].Properties["Text"].Value);
        writer.Seek(0, SeekOrigin.End);
        writer.WriteByte((byte)'!');
        writer.Flush();
    }

    [Fact]
    public async Task ReadingFailsWhenExistingHandleDeniesSharing()
    {
        using FileFixture files = new();
        using FileStream exclusive = new(files.File, FileMode.Open, FileAccess.Write, FileShare.None);
        await using PowerShellConnection connection = CreateConnection();

        await Assert.ThrowsAnyAsync<RuntimeException>(() => PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Read,
            new Dictionary<string, object?> { ["Path"] = files.File, ["StartLine"] = 1, ["Limit"] = 1 }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BinaryChunksPreserveContentsAndReturnEmptyAtEnd()
    {
        using FileFixture files = new();
        byte[] content = [0, 1, 128, 255, 7];
        System.IO.File.WriteAllBytes(files.File, content);
        await using PowerShellConnection connection = CreateConnection();
        List<byte> actual = [];
        foreach (long offset in new long[] { 0, 2, 4, 5 })
        {
            PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.ReadChunk,
                new Dictionary<string, object?> { ["Path"] = files.File, ["Offset"] = offset, ["ChunkSize"] = 2 }, TestContext.Current.CancellationToken);
            string encoded = Assert.IsType<string>(Assert.Single(result.Output).BaseObject);
            byte[] chunk = Convert.FromBase64String(encoded);
            if (offset == 5)
            {
                Assert.Empty(chunk);
            }
            actual.AddRange(chunk);
        }
        Assert.Equal(content, actual);
    }

    [Fact]
    public async Task CopiesMultipleBinaryChunksThroughPowerShellAndStaging()
    {
        using FileFixture files = new();
        byte[] content = Enumerable.Range(0, 1000).Select(value => (byte)(value % 256)).ToArray();
        await System.IO.File.WriteAllBytesAsync(files.File, content, TestContext.Current.CancellationToken);
        string destination = Path.Combine(files.Root, "destination.bin");
        try
        {
            await using PowerShellConnection connection = CreateConnection();
            long copied = await McpFileCopy.WriteAsync(destination, (stream, token) =>
                McpPowerShellRunner.CopyChunksAsync(stream, 128, (offset, ct) =>
                    PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.ReadChunk,
                        new Dictionary<string, object?> { ["Path"] = files.File, ["Offset"] = offset, ["ChunkSize"] = 128 }, ct), token), TestContext.Current.CancellationToken);
            Assert.Equal(content.Length, copied);
            Assert.Equal(content, await System.IO.File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        }
        finally
        {
            System.IO.File.Delete(destination);
        }
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8bom")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    [InlineData("utf32le")]
    [InlineData("utf32be")]
    public async Task EditPreservesEncodingAndLineEndings(string name)
    {
        using FileFixture files = new();
        Encoding encoding = name switch
        {
            "utf8" => new UTF8Encoding(false, true),
            "utf8bom" => new UTF8Encoding(true, true),
            "utf16le" => new UnicodeEncoding(false, true, true),
            "utf16be" => new UnicodeEncoding(true, true, true),
            "utf32le" => new UTF32Encoding(false, true, true),
            _ => new UTF32Encoding(true, true, true)
        };
        byte[] source = [.. encoding.GetPreamble(), .. encoding.GetBytes("first\r\nsetting=old\nlast\r")];
        await System.IO.File.WriteAllBytesAsync(files.File, source, TestContext.Current.CancellationToken);
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Edit,
            new Dictionary<string, object?> { ["Path"] = files.File, ["OldText"] = "setting=old", ["NewText"] = "setting=new" }, TestContext.Current.CancellationToken);
        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes("first\r\nsetting=new\nlast\r")];
        Assert.Equal(expected, await System.IO.File.ReadAllBytesAsync(files.File, TestContext.Current.CancellationToken));
        Assert.Equal(expected.Length, Assert.Single(result.Output).BaseObject);
    }

    [Fact]
    public async Task EditRejectsMultipleMatchesWithoutChangingFile()
    {
        using FileFixture files = new();
        await System.IO.File.WriteAllTextAsync(files.File, "old old", TestContext.Current.CancellationToken);
        await using PowerShellConnection connection = CreateConnection();
        Exception error = await Assert.ThrowsAnyAsync<Exception>(() => PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Edit,
            new Dictionary<string, object?> { ["Path"] = files.File, ["OldText"] = "old", ["NewText"] = "new" }, TestContext.Current.CancellationToken));
        Assert.Contains("more than once", error.Message);
        Assert.Equal("old old", await System.IO.File.ReadAllTextAsync(files.File, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(256)]
    [InlineData(513)]
    public async Task UploadStagesBinaryChunksAndReplacesOnlyOnCommit(int length)
    {
        using FileFixture files = new();
        await using PowerShellConnection connection = CreateConnection();
        string temporary = files.File + ".upload-test";
        byte[] content = Enumerable.Range(0, length).Select(value => (byte)(value % 256)).ToArray();
        byte[] original = await System.IO.File.ReadAllBytesAsync(files.File, TestContext.Current.CancellationToken);
        Dictionary<string, object?> paths = new() { ["Path"] = files.File, ["Temporary"] = temporary };
        try
        {
            await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.CreateUpload, paths, TestContext.Current.CancellationToken);
            for (int offset = 0; offset < content.Length; offset += 256)
            {
                int count = Math.Min(256, content.Length - offset);
                await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.WriteUploadChunk,
                    new Dictionary<string, object?> { ["Temporary"] = temporary, ["Offset"] = (long)offset, ["Data"] = Convert.ToBase64String(content, offset, count) }, TestContext.Current.CancellationToken);
            }
            Assert.Equal(original, await System.IO.File.ReadAllBytesAsync(files.File, TestContext.Current.CancellationToken));
            await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.CommitUpload, paths, TestContext.Current.CancellationToken);
            Assert.Equal(content, await System.IO.File.ReadAllBytesAsync(files.File, TestContext.Current.CancellationToken));
            Assert.False(System.IO.File.Exists(temporary));
        }
        finally
        {
            System.IO.File.Delete(temporary);
        }
    }

    [Fact]
    public async Task UploadRejectsWrongOffsetWithoutChangingDestination()
    {
        using FileFixture files = new();
        await using PowerShellConnection connection = CreateConnection();
        string temporary = files.File + ".upload-test";
        byte[] original = await System.IO.File.ReadAllBytesAsync(files.File, TestContext.Current.CancellationToken);
        Dictionary<string, object?> paths = new() { ["Path"] = files.File, ["Temporary"] = temporary };
        try
        {
            await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.CreateUpload, paths, TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<RuntimeException>(() => PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.WriteUploadChunk,
                new Dictionary<string, object?> { ["Temporary"] = temporary, ["Offset"] = 1L, ["Data"] = "AA==" }, TestContext.Current.CancellationToken));
            Assert.Equal(original, await System.IO.File.ReadAllBytesAsync(files.File, TestContext.Current.CancellationToken));
            await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.RemoveUpload,
                new Dictionary<string, object?> { ["Temporary"] = temporary }, TestContext.Current.CancellationToken);
            Assert.False(System.IO.File.Exists(temporary));
        }
        finally
        {
            System.IO.File.Delete(temporary);
        }
    }

    [Fact]
    public async Task MissingPathsAndNonDirectoryListingsFail()
    {
        using FileFixture files = new();
        await using PowerShellConnection connection = CreateConnection();
        RuntimeException nonDirectory = await Assert.ThrowsAnyAsync<RuntimeException>(() => ListAsync(connection, files.File, false, 0, 10));
        Assert.Contains("not a filesystem directory", nonDirectory.Message);
        await Assert.ThrowsAnyAsync<RuntimeException>(() => PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.Read,
            new Dictionary<string, object?> { ["Path"] = Path.Combine(files.Root, "missing"), ["StartLine"] = 1, ["Limit"] = 1 }, TestContext.Current.CancellationToken));
    }

    private static async Task<IReadOnlyList<PSObject>> ListAsync(PowerShellConnection connection, string path, bool recursive, int offset, int limit)
    {
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, McpFileScripts.List,
            new Dictionary<string, object?> { ["Path"] = path, ["Recursive"] = recursive, ["Offset"] = offset, ["Limit"] = limit }, TestContext.Current.CancellationToken);
        return result.Output;
    }

    private static PowerShellConnection CreateConnection()
    {
        Runspace runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        return new(runspace);
    }

    private sealed class FileFixture : IDisposable
    {
        public FileFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), $"yacman-file-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            Nested = Path.Combine(Root, "nested");
            Directory.CreateDirectory(Nested);
            File = Path.Combine(Root, "literal[1]'file.txt");
            System.IO.File.WriteAllText(File, $"first\nsecond\n{new string('x', 5000)}\nfourth");
            System.IO.File.WriteAllText(Path.Combine(Nested, "nested.txt"), "nested");
        }

        public string Root { get; }
        public string Nested { get; }
        public string File { get; }

        public void Dispose()
        {
            System.IO.File.Delete(File);
            System.IO.File.Delete(Path.Combine(Nested, "nested.txt"));
            Directory.Delete(Nested);
            Directory.Delete(Root);
        }
    }
}
