using Renci.SshNet;
using Renci.SshNet.Common;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using YACMan.Core.ConnectionSettings.Ssh;
using YACMan.Core.ConnectionTree;

namespace YACMan.Ssh;

/// <summary>UTF-8 command output and the server-reported exit status or signal, if supplied.</summary>
public sealed record SshCommandResult(string StandardOutput, string StandardError, int? ExitStatus, string? ExitSignal);

/// <summary>The indicated output stream exceeded its byte limit; partial output is not returned.</summary>
public sealed class SshCommandOutputLimitException(string streamName, int limit)
    : Exception($"SSH {streamName} exceeded the {limit}-byte output limit.")
{
    public string StreamName { get; } = streamName;
    public int Limit { get; } = limit;
}

public sealed class SshCommandService : IAsyncDisposable
{
    public const int MaxCommandsPerEndpoint = 3;
    public const int MaxOutputBytesPerStream = 1024 * 1024;

    private readonly Lock sync = new();
    private readonly Dictionary<(string Host, int Port), EndpointLimit> limits = [];
    private readonly HashSet<Task> running = [];
    private readonly Func<SshConnectionPlan, ResolvedCredentials, string, Func<SshHostKey, SshHostKeyDecision>, Func<CancellationToken, Task>?, CancellationToken, Task<SshCommandResult>> execute;
    private CancellationTokenSource generation = new();
    private Task? disposeTask;
    private bool disposed;

    public SshCommandService() : this(ExecuteConnectionAsync)
    {
    }

    internal SshCommandService(Func<SshConnectionPlan, ResolvedCredentials, string, Func<SshHostKey, SshHostKeyDecision>, Func<CancellationToken, Task>?, CancellationToken, Task<SshCommandResult>> execute)
    {
        this.execute = execute;
    }

    /// <summary>Connects and executes once without a terminal. The optional callback runs after authentication and before execution.</summary>
    /// <remarks>
    /// Each stream's captured output is limited to <see cref="MaxOutputBytesPerStream"/> bytes.
    /// SSH.NET buffers incoming data internally without a configurable bound, so total memory is not strictly bounded.
    /// Cancellation closes the connection but cannot guarantee the remote process stops.
    /// </remarks>
    public Task<SshCommandResult> ExecuteAsync(SshConnectionPlan plan, ResolvedCredentials credentials, string command,
        Func<SshHostKey, SshHostKeyDecision> verifyHostKey, Func<CancellationToken, Task>? beforeExecute = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return RunAsync(plan, credentials, verifyHostKey,
            token => execute(plan, credentials, command, verifyHostKey, beforeExecute, token), cancellationToken);
    }

    public Task<SftpFileResult> ExecuteFileAsync(SshConnectionPlan plan, ResolvedCredentials credentials,
        SftpFileRequest request, Func<SshHostKey, SshHostKeyDecision> verifyHostKey,
        Func<CancellationToken, Task>? beforeExecute = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        return RunAsync(plan, credentials, verifyHostKey, token => ConnectAsync(plan, credentials, verifyHostKey,
            info => new SftpClient(info) { OperationTimeout = GetFileOperationTimeout(request) }, beforeExecute,
            (client, ct) => SftpFileOperations.ExecuteAsync(client, request, beforeExecute, ct), token,
            preserveOperationErrorOnCancellation: request is SftpUploadRequest or SftpEditRequest), cancellationToken);
    }

    internal static TimeSpan GetFileOperationTimeout(SftpFileRequest request) =>
        TimeSpan.FromMinutes(request is SftpCopyRequest or SftpUploadRequest ? 5 : 2);

    private async Task<T> RunAsync<T>(SshConnectionPlan plan, ResolvedCredentials credentials,
        Func<SshHostKey, SshHostKeyDecision> verifyHostKey, Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(verifyHostKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.Host);
        _ = SshConnectionPlan.FormatUsername(credentials.Username!, credentials.Domain);
        if (credentials.PrivateKeyPath is null && credentials.Password is null)
        {
            throw new ArgumentException("SSH credentials must include a password or private key.", nameof(credentials));
        }
        var key = (plan.Host.ToUpperInvariant(), plan.Connection.Port);
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource linked;
        EndpointLimit limit;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!limits.TryGetValue(key, out limit!))
            {
                limit = new();
                limits.Add(key, limit);
            }
            limit.Users++;
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, generation.Token);
            running.Add(completion.Task);
        }
        try
        {
            await limit.Semaphore.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                return await operation(linked.Token).ConfigureAwait(false);
            }
            finally
            {
                limit.Semaphore.Release();
            }
        }
        finally
        {
            linked.Dispose();
            lock (sync)
            {
                if (--limit.Users == 0)
                {
                    limits.Remove(key);
                    limit.Semaphore.Dispose();
                }
                running.Remove(completion.Task);
                completion.TrySetResult();
            }
        }
    }

    /// <summary>Cancels and waits for existing operations, while allowing new operations to use the service.</summary>
    public Task ResetAsync()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            CancellationTokenSource previous = generation;
            generation = new();
            return CancelAndWaitAsync(previous, [.. running]);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (sync)
        {
            if (disposeTask is null)
            {
                disposed = true;
                disposeTask = CancelAndWaitAsync(generation, [.. running]);
            }
            return new(disposeTask);
        }
    }

    private static async Task CancelAndWaitAsync(CancellationTokenSource source, Task[] pending)
    {
        try
        {
            await source.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            finally
            {
                source.Dispose();
            }
        }
    }

    private static Task<SshCommandResult> ExecuteConnectionAsync(SshConnectionPlan plan, ResolvedCredentials credentials,
        string command, Func<SshHostKey, SshHostKeyDecision> verifyHostKey, Func<CancellationToken, Task>? beforeExecute,
        CancellationToken cancellationToken) => ConnectAsync(plan, credentials, verifyHostKey, info => new SshClient(info),
            beforeExecute, async (client, token) =>
            {
                using SshCommand sshCommand = client.CreateCommand(command);
                return await CollectOutputAsync(sshCommand.OutputStream, sshCommand.ExtendedOutputStream,
                    () => sshCommand.ExecuteAsync(CancellationToken.None), client.Dispose,
                    () => (sshCommand.ExitStatus, sshCommand.ExitSignal), MaxOutputBytesPerStream, token).ConfigureAwait(false);
            }, cancellationToken);

    private static async Task<TResult> ConnectAsync<TClient, TResult>(SshConnectionPlan plan, ResolvedCredentials credentials,
        Func<SshHostKey, SshHostKeyDecision> verifyHostKey, Func<ConnectionInfo, TClient> createClient,
        Func<CancellationToken, Task>? beforeExecute, Func<TClient, CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken, bool preserveOperationErrorOnCancellation = false) where TClient : BaseClient
    {
        string username = SshConnectionPlan.FormatUsername(credentials.Username!, credentials.Domain);
        PrivateKeyFile? keyFile = null;
        AuthenticationMethod? authentication = null;
        byte[]? password = null;
        try
        {
            if (credentials.PrivateKeyPath is { } path)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(path);
                keyFile = credentials.Password is null ? new(path) : new(path, Encoding.UTF8.GetString(credentials.Password.Bytes.Span));
                authentication = new PrivateKeyAuthenticationMethod(username, keyFile);
            }
            else
            {
                password = credentials.Password!.Bytes.ToArray();
                authentication = new PasswordAuthenticationMethod(username, password);
            }
            using TClient client = createClient(new ConnectionInfo(plan.Host, plan.Connection.Port, username, authentication));
            using CancellationTokenRegistration registration = client is SftpClient
                ? cancellationToken.Register(client.Dispose) : default;
            SshHostKey? rejected = null;
            SshHostKeyDecision? rejectedDecision = null;
            client.HostKeyReceived += (_, e) =>
            {
                e.CanTrust = false;
                SshHostKey presented = new(plan.Host, plan.Connection.Port, e.HostKeyName, e.HostKey);
                SshHostKeyDecision decision = verifyHostKey(presented);
                if (e.Certificate is not null)
                {
                    throw new NotSupportedException("SSH host certificates are not supported.");
                }
                if (decision.Status == SshHostKeyStatus.Match)
                {
                    e.CanTrust = true;
                }
                else
                {
                    rejected = presented;
                    rejectedDecision = decision;
                }
            };
            try
            {
                await Task.Run(() => client.ConnectAsync(cancellationToken), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            catch (SshConnectionException ex) when (rejected is not null && rejectedDecision is not null)
            {
                throw new SshHostKeyRejectedException(rejected, rejectedDecision, ex);
            }
            catch (SshException ex) when (client is SftpClient && !cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException($"SFTP connection failed; check that SSH authentication succeeds and SFTP is enabled and permitted: {ex.Message}", ex);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (beforeExecute is not null)
            {
                await beforeExecute(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await operation(client, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested && !preserveOperationErrorOnCancellation)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
        }
        finally
        {
            authentication?.Dispose();
            keyFile?.Dispose();
            if (password is not null)
            {
                CryptographicOperations.ZeroMemory(password);
            }
        }
    }

    internal static async Task<SshCommandResult> CollectOutputAsync(Stream stdout, Stream stderr, Func<Task> execute,
        Action abort, Func<(int? Status, string? Signal)> exit, int limit, CancellationToken cancellationToken)
    {
        TaskCompletionSource<Exception> failed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string> StartReader(Stream stream, string name) => Task.Factory.StartNew(() =>
        {
            try
            {
                return ReadOutput(stream, name, limit, cancellationToken);
            }
            catch (Exception ex)
            {
                failed.TrySetResult(ex);
                throw;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        // PipeStream's asynchronous reads can block a thread, so use one dedicated reader per stream.
        Task<string> output = StartReader(stdout, "stdout");
        Task<string> error = StartReader(stderr, "stderr");
        Task execution = Task.Run(async () =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await execute().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failed.TrySetResult(ex);
                throw;
            }
        }, cancellationToken);
        Task all = Task.WhenAll(execution, output, error);
        try
        {
            Task completed = await Task.WhenAny(all, failed.Task).WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (completed == failed.Task)
            {
                ExceptionDispatchInfo.Capture(await failed.Task.ConfigureAwait(false)).Throw();
            }
            await all.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            (int? status, string? signal) = exit();
            return new(await output.ConfigureAwait(false), await error.ConfigureAwait(false), status, signal);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            if (!all.IsCompletedSuccessfully)
            {
                try
                {
                    abort();
                }
                catch (Exception)
                {
                    // Preserve the original failure while still unblocking readers.
                }
                stdout.Dispose();
                stderr.Dispose();
                try
                {
                    await all.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Observe the remaining tasks without replacing the original failure.
                }
            }
        }
    }

    private static string ReadOutput(Stream stream, string name, int limit, CancellationToken cancellationToken)
    {
        byte[] captured = new byte[limit];
        byte[] buffer = new byte[8192];
        int count = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, Math.Min(buffer.Length, limit - count + 1));
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                return Encoding.UTF8.GetString(captured, 0, count);
            }
            if (read > limit - count)
            {
                throw new SshCommandOutputLimitException(name, limit);
            }
            buffer.AsSpan(0, read).CopyTo(captured.AsSpan(count));
            count += read;
        }
    }

    private sealed class EndpointLimit
    {
        public SemaphoreSlim Semaphore { get; } = new(MaxCommandsPerEndpoint);
        public int Users { get; set; }
    }
}
