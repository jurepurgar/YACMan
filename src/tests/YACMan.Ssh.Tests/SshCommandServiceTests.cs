using Renci.SshNet.Common;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.Ssh.Tests;

public sealed class SshCommandServiceTests
{
    [Fact]
    public async Task LimitsEndpointConcurrencyAndKeepsEndpointsIndependent()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        await using SshCommandService service = new(async (plan, credentials, command, verify, before, token) =>
        {
            Interlocked.Increment(ref started);
            await release.Task.WaitAsync(token);
            return new(command, "error", 7, null);
        });
        using ResolvedCredentials credentials = Credentials();
        SshConnectionPlan first = Plan("server", 22);
        SshConnectionPlan same = Plan("SERVER", 22);
        SshConnectionPlan other = Plan("server", 23);
        Task<SshCommandResult>[] active = [.. Enumerable.Range(0, 3).Select(i => service.ExecuteAsync(first, credentials, $"{i}", Verify))];
        Task<SshCommandResult> queued = service.ExecuteAsync(same, credentials, "queued", Verify, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(3, started);
        Task<SshCommandResult> independent = service.ExecuteAsync(other, credentials, "other", Verify, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(4, started);
        Assert.False(queued.IsCompleted);
        release.SetResult();
        SshCommandResult[] results = await Task.WhenAll(active.Append(queued).Append(independent));
        Assert.Equal(5, started);
        Assert.Equal(new SshCommandResult("queued", "error", 7, null), results[3]);
    }

    [Fact]
    public async Task ResetCancelsActiveAndQueuedOperationsWaitsAndAllowsReuse()
    {
        TaskCompletionSource cancelling = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        await using SshCommandService service = new(async (plan, credentials, command, verify, before, token) =>
        {
            Interlocked.Increment(ref started);
            if (command == "after")
            {
                return new("ok", "", 0, null);
            }
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            catch (OperationCanceledException)
            {
                cancelling.TrySetResult();
                await finish.Task;
                throw;
            }
            throw new InvalidOperationException();
        });
        using ResolvedCredentials credentials = Credentials();
        SshConnectionPlan plan = Plan("server", 22);
        Task<SshCommandResult>[] calls = [.. Enumerable.Range(0, 4).Select(_ => service.ExecuteAsync(plan, credentials, "wait", Verify))];
        Task reset = service.ResetAsync();
        await cancelling.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(reset.IsCompleted);
        finish.SetResult();
        await reset.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        foreach (Task<SshCommandResult> call in calls)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        }
        Assert.Equal(3, started);
        Assert.Equal("ok", (await service.ExecuteAsync(plan, credentials, "after", Verify, cancellationToken: TestContext.Current.CancellationToken)).StandardOutput);
    }

    [Fact]
    public async Task FailedOperationIsNotRetried()
    {
        int started = 0;
        await using SshCommandService service = new((plan, credentials, command, verify, before, token) =>
        {
            Interlocked.Increment(ref started);
            return Task.FromException<SshCommandResult>(new IOException("connection lost"));
        });
        using ResolvedCredentials credentials = Credentials();
        IOException error = await Assert.ThrowsAsync<IOException>(() => service.ExecuteAsync(Plan("server", 22), credentials, "cmd", Verify,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("connection lost", error.Message);
        Assert.Equal(1, started);
    }

    [Fact]
    public async Task DisposingCancelsAndWaitsForOperationsAndRejectsFutureWork()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SshCommandService service = new(async (plan, credentials, command, verify, before, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });
        using ResolvedCredentials credentials = Credentials();
        SshConnectionPlan plan = Plan("server", 22);
        Task<SshCommandResult> call = service.ExecuteAsync(plan, credentials, "cmd", Verify, cancellationToken: TestContext.Current.CancellationToken);
        await entered.Task;
        Task disposal = service.DisposeAsync().AsTask();
        await disposal.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.ExecuteAsync(plan, credentials, "cmd", Verify, cancellationToken: TestContext.Current.CancellationToken));
        await service.DisposeAsync();
    }

    [Fact]
    public async Task ReadsBothStreamsThroughCompletionAndPreservesStatus()
    {
        using PipeStream stdout = new();
        using PipeStream stderr = new();
        using ObservedReadStream outputReader = new(stdout);
        using ObservedReadStream errorReader = new(stderr);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool aborted = false;
        Task<SshCommandResult> result = SshCommandService.CollectOutputAsync(outputReader, errorReader, () =>
        {
            started.SetResult();
            return done.Task;
        }, () => aborted = true, () => (42, "signal"), 4, TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        stdout.Write("éab"u8);
        stderr.Write("err"u8);
        await Task.WhenAll(outputReader.ReadStarted.Task, errorReader.ReadStarted.Task)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(result.IsCompleted);
        done.SetResult();
        stdout.Dispose();
        stderr.Dispose();
        Assert.Equal(new SshCommandResult("éab", "err", 42, "signal"), await result);
        Assert.False(aborted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverLimitAbortsEvenWhenCommandAndOtherStreamRemainOpen(bool isStdout)
    {
        using PipeStream stdout = new();
        using PipeStream stderr = new();
        using ObservedReadStream outputReader = new(stdout);
        using ObservedReadStream errorReader = new(stderr);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource command = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int aborted = 0;
        Task<SshCommandResult> result = SshCommandService.CollectOutputAsync(outputReader, errorReader, () =>
        {
            started.SetResult();
            return command.Task;
        }, () =>
        {
            Interlocked.Increment(ref aborted);
            command.TrySetResult();
        }, () => (null, null), 4, TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        PipeStream selected = isStdout ? stdout : stderr;
        selected.Write(Encoding.UTF8.GetBytes("éab"));
        await (isStdout ? outputReader : errorReader).ReadStarted.Task
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(result.IsCompleted);
        selected.WriteByte((byte)'c');
        SshCommandOutputLimitException error = await Assert.ThrowsAsync<SshCommandOutputLimitException>(
            () => result.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(isStdout ? "stdout" : "stderr", error.StreamName);
        Assert.Equal(4, error.Limit);
        Assert.Equal(1, aborted);
    }

    [Fact]
    public async Task CancellationAbortsAndUnblocksBothReaders()
    {
        using PipeStream stdout = new();
        using PipeStream stderr = new();
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource command = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int aborted = 0;
        Task<SshCommandResult> result = SshCommandService.CollectOutputAsync(stdout, stderr, () =>
        {
            started.SetResult();
            return command.Task;
        }, () =>
        {
            Interlocked.Increment(ref aborted);
            command.TrySetResult();
        }, () => (null, null), 4, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(1, aborted);
    }

    [Fact]
    public async Task SynchronousStartFailureAbortsAndUnblocksReaders()
    {
        using PipeStream stdout = new();
        using PipeStream stderr = new();
        int aborted = 0;
        Task<SshCommandResult> result = SshCommandService.CollectOutputAsync(stdout, stderr,
            () => throw new IOException("start failed"), () => Interlocked.Increment(ref aborted),
            () => (null, null), 4, TestContext.Current.CancellationToken);
        IOException error = await Assert.ThrowsAsync<IOException>(() => result.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal("start failed", error.Message);
        Assert.Equal(1, aborted);
    }

    [Fact]
    public async Task CancellationInterruptsSynchronousCommandStartup()
    {
        using PipeStream stdout = new();
        using PipeStream stderr = new();
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource unblocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<SshCommandResult> result = SshCommandService.CollectOutputAsync(stdout, stderr, () =>
        {
            started.SetResult();
            unblocked.Task.GetAwaiter().GetResult();
            return Task.CompletedTask;
        }, () => unblocked.SetResult(), () => (null, null), 4, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReaderFailureAbortsCommandAndOtherReader()
    {
        using Stream stdout = new FailingReadStream();
        using PipeStream stderr = new();
        TaskCompletionSource command = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int aborted = 0;
        Task<SshCommandResult> result = SshCommandService.CollectOutputAsync(stdout, stderr, () => command.Task, () =>
        {
            Interlocked.Increment(ref aborted);
            command.TrySetResult();
        }, () => (null, null), 4, TestContext.Current.CancellationToken);
        IOException error = await Assert.ThrowsAsync<IOException>(() => result.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal("read failed", error.Message);
        Assert.Equal(1, aborted);
    }

    [Fact]
    public async Task CancellationWhileConnectingAndResetLeaveServiceUsable()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using ResolvedCredentials credentials = Credentials();
            await using SshCommandService service = new();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            Task<SshCommandResult> call = service.ExecuteAsync(Plan("127.0.0.1", port), credentials, "cmd", Verify,
                cancellationToken: timeout.Token);
            using TcpClient peer = await listener.AcceptTcpClientAsync(timeout.Token);
            await service.ResetAsync().WaitAsync(timeout.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
            using CancellationTokenSource cancelled = new();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(Plan("127.0.0.1", port), credentials,
                "cmd", Verify, cancellationToken: cancelled.Token));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task MissingPrivateKeyFailsWithoutConnecting()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using ResolvedCredentials credentials = new("user", null, null, privateKeyPath: $"missing-{Guid.NewGuid():N}.key");
            await using SshCommandService service = new();
            await Assert.ThrowsAsync<FileNotFoundException>(() => service.ExecuteAsync(Plan("127.0.0.1", port), credentials, "cmd", Verify, cancellationToken: TestContext.Current.CancellationToken));
            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class ObservedReadStream(Stream inner) : Stream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            if (read > 0)
            {
                ReadStarted.TrySetResult();
            }
            return read;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FailingReadStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("read failed");
    }

    private static SshHostKeyDecision Verify(SshHostKey key) => new(SshHostKeyStatus.Match, null, null);
    private static ResolvedCredentials Credentials() => new("user", null, new SecretValue("password"u8));
    private static SshConnectionPlan Plan(string host, int port)
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group",
            [new ConnectionEntry(entryId, "Server", ConnectionType.Ssh, host, new SettingsOverrides([new SshConnectionSettings(port)]))])])]);
        return SshConnectionPlan.Create(workspace, fileId, entryId);
    }
}
