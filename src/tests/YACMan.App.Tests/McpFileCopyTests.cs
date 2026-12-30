using Xunit;
using YACMan.App.Mcp;

namespace YACMan.App.Tests;

public sealed class McpFileCopyTests
{
    [Fact]
    public async Task ReplacesDestinationOnlyAfterSuccessfulCopy()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"yacman-copy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, "file.bin");
        try
        {
            await File.WriteAllBytesAsync(destination, [1, 2], TestContext.Current.CancellationToken);
            long copied = await McpFileCopy.WriteAsync(destination, async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 0, 255, 7 }, token);
                Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(destination, token));
            }, TestContext.Current.CancellationToken);
            Assert.Equal(3, copied);
            Assert.Equal(new byte[] { 0, 255, 7 }, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            File.Delete(destination);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task FailedCopyPreservesDestinationAndCleansUp()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"yacman-copy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, "file.bin");
        try
        {
            await File.WriteAllBytesAsync(destination, [1, 2], TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<IOException>(() => McpFileCopy.WriteAsync(destination, async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 3 }, token);
                throw new IOException("copy failed");
            }, TestContext.Current.CancellationToken));
            Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            File.Delete(destination);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task CancellationPreservesDestinationAndCleansUp()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"yacman-copy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, "file.bin");
        try
        {
            await File.WriteAllBytesAsync(destination, [1, 2], TestContext.Current.CancellationToken);
            using CancellationTokenSource cancellation = new();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => McpFileCopy.WriteAsync(destination, async (stream, token) =>
            {
                await stream.WriteAsync(new byte[] { 3 }, token);
                cancellation.Cancel();
            }, cancellation.Token));
            Assert.Equal(new byte[] { 1, 2 }, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally
        {
            File.Delete(destination);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void DestinationRequiresAbsoluteFilePath()
    {
        Assert.Throws<ArgumentException>(() => McpFileCopy.ValidateDestination("relative.txt"));
        Assert.Throws<ArgumentException>(() => McpFileCopy.ValidateDestination(Path.GetTempPath()));
    }
}
