using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Renci.SshNet;
using Renci.SshNet.Common;
using YACMan.Core.ConnectionSettings.Ssh;

namespace YACMan.Ssh;

public sealed class SshHostKeyRejectedException(SshHostKey presented, SshHostKeyDecision decision, Exception innerException)
    : Exception("The SSH server's host key was not trusted.", innerException)
{
    public SshHostKey Presented { get; } = presented;
    public SshHostKeyDecision Decision { get; } = decision;
}

public sealed class SshSession : IAsyncDisposable
{
    private readonly SshClient client;
    private readonly PasswordAuthenticationMethod authentication;
    private readonly ShellStream shell;
    private readonly Channel<Operation> operations = Channel.CreateBounded<Operation>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly CancellationTokenSource stopping = new();
    private readonly object disposeLock = new();
    private Task? reader;
    private Task? writer;
    private Task? disposeTask;
    private Action<Exception?>? onExit;
    private int started;
    private int exiting;
    private int closing;

    private SshSession(SshClient client, PasswordAuthenticationMethod authentication, ShellStream shell)
    {
        this.client = client;
        this.authentication = authentication;
        this.shell = shell;
    }

    public static async Task<SshSession> ConnectAsync(string host, int port, string username, ReadOnlyMemory<byte> password,
        int columns, int rows, Func<SshHostKey, SshHostKeyDecision> verifyHostKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentNullException.ThrowIfNull(verifyHostKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        byte[] passwordBytes = password.ToArray();
        PasswordAuthenticationMethod? authentication = null;
        SshClient? client = null;
        SshHostKey? rejected = null;
        SshHostKeyDecision? rejectedDecision = null;
        try
        {
            authentication = new(username, passwordBytes);
            ConnectionInfo info = new(host, port, username, authentication);
            client = new(info);
            client.HostKeyReceived += (_, e) =>
            {
                e.CanTrust = false;
                SshHostKey presented = new(host, port, e.HostKeyName, e.HostKey);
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
                await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SshConnectionException ex) when (rejected is not null && rejectedDecision is not null)
            {
                throw new SshHostKeyRejectedException(rejected, rejectedDecision, ex);
            }
            ShellStream shell = await Task.Run(() => client.CreateShellStream("xterm-256color", (uint)columns, (uint)rows, 0, 0, 4096), cancellationToken)
                .ConfigureAwait(false);
            SshSession result = new(client, authentication, shell);
            client = null;
            authentication = null;
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            client?.Dispose();
            authentication?.Dispose();
        }
    }

    public void Start(Func<byte[], Task> onOutput, Action<Exception?> onExit)
    {
        ArgumentNullException.ThrowIfNull(onOutput);
        ArgumentNullException.ThrowIfNull(onExit);
        if (Interlocked.Exchange(ref started, 1) != 0)
        {
            throw new InvalidOperationException("The SSH session has already been started.");
        }
        this.onExit = onExit;
        client.ErrorOccurred += Client_ErrorOccurred;
        reader = Task.Run(() => ReadOutputAsync(onOutput));
        writer = Task.Run(WriteOperationsAsync);
    }

    private void Client_ErrorOccurred(object? sender, ExceptionEventArgs e) => NotifyExit(e.Exception);

    public void Send(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Enqueue(new(Encoding.UTF8.GetBytes(data), 0, 0));
    }

    public void Resize(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        Enqueue(new(null, columns, rows));
    }

    private void Enqueue(Operation operation)
    {
        if (Volatile.Read(ref closing) != 0 || !operations.Writer.TryWrite(operation))
        {
            throw new InvalidOperationException("The SSH session is closed or its input queue is full.");
        }
    }

    private async Task ReadOutputAsync(Func<byte[], Task> onOutput)
    {
        try
        {
            byte[] buffer = new byte[8192];
            int count;
            while ((count = shell.Read(buffer, 0, buffer.Length)) != 0)
            {
                await onOutput(buffer.AsSpan(0, count).ToArray()).ConfigureAwait(false);
            }
            NotifyExit(null);
        }
        catch (Exception ex)
        {
            NotifyExit(ex);
        }
    }

    private async Task WriteOperationsAsync()
    {
        try
        {
            await foreach (Operation operation in operations.Reader.ReadAllAsync(stopping.Token).ConfigureAwait(false))
            {
                if (operation.Data is { } data)
                {
                    await shell.WriteAsync(data, stopping.Token).ConfigureAwait(false);
                    await shell.FlushAsync(stopping.Token).ConfigureAwait(false);
                }
                else
                {
                    shell.ChangeWindowSize((uint)operation.Columns, (uint)operation.Rows, 0, 0);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            NotifyExit(ex);
        }
    }

    private void NotifyExit(Exception? error)
    {
        if (Volatile.Read(ref closing) == 0 && Interlocked.Exchange(ref exiting, 1) == 0)
        {
            onExit?.Invoke(error);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (disposeLock)
        {
            return new(disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        Interlocked.Exchange(ref closing, 1);
        operations.Writer.TryComplete();
        stopping.Cancel();
        await Task.Run(() =>
        {
            client.ErrorOccurred -= Client_ErrorOccurred;
            try
            {
                shell.Dispose();
            }
            finally
            {
                try
                {
                    client.Dispose();
                }
                finally
                {
                    authentication.Dispose();
                }
            }
        }).ConfigureAwait(false);
        if (reader is not null && writer is not null)
        {
            await Task.WhenAll(reader, writer).ConfigureAwait(false);
        }
        stopping.Dispose();
    }

    private sealed record Operation(byte[]? Data, int Columns, int Rows);
}
