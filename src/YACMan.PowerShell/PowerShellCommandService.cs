using System.Security.Cryptography;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;

namespace YACMan.PowerShell;

// Runs scripts on pooled remoting connections. Interactive console sessions do not use this pool.
public sealed class PowerShellCommandService : IAsyncDisposable
{
    public const int MaxCommandsPerServer = 3;
    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(5);

    private readonly Func<PowerShellRemotingPlan, ResolvedCredentials, Task<PowerShellConnection>> connect;
    private readonly TimeSpan idleTimeout;
    private readonly ITimer evictionTimer;
    private readonly Lock sync = new();
    private readonly Dictionary<(string Host, int Port), SemaphoreSlim> limits = [];
    private readonly List<(PoolKey Key, PowerShellConnection Connection, long Since)> idle = [];
    private readonly HashSet<Task> running = [];
    private CancellationTokenSource reset = new();
    private bool disposed;

    public PowerShellCommandService() : this(PowerShellConnection.ConnectAsync, DefaultIdleTimeout)
    {
    }

    internal PowerShellCommandService(Func<PowerShellRemotingPlan, ResolvedCredentials, Task<PowerShellConnection>> connect,
        TimeSpan idleTimeout)
    {
        this.connect = connect;
        this.idleTimeout = idleTimeout;
        TimeSpan period = TimeSpan.FromMinutes(1);
        evictionTimer = TimeProvider.System.CreateTimer(_ => _ = EvictIdleAsync(), null, period, period);
    }

    // beforeExecute runs after waiting for a connection, immediately before the script; throw from it to abort.
    // A script is never retried once it has started.
    public async Task<PowerShellScriptResult> ExecuteAsync(PowerShellRemotingPlan plan, ResolvedCredentials credentials,
        PowerShellScriptDefinition script, IReadOnlyDictionary<string, object?>? parameters = null,
        Func<CancellationToken, Task>? beforeExecute = null, CancellationToken cancellationToken = default,
        bool isolated = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(script);
        PoolKey key = PoolKey.Create(plan, credentials);
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource linked;
        SemaphoreSlim? limit;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!limits.TryGetValue((key.Host, key.Port), out limit))
            {
                limit = new(MaxCommandsPerServer);
                limits.Add((key.Host, key.Port), limit);
            }
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, reset.Token);
            running.Add(completion.Task);
        }

        try
        {
            CancellationToken token = linked.Token;
            await limit.WaitAsync(token).ConfigureAwait(false);
            try
            {
                PowerShellConnection connection = (isolated ? null : TakeIdle(key))
                    ?? await ConnectAsync(plan, credentials, token).ConfigureAwait(false);
                try
                {
                    if (beforeExecute is not null)
                    {
                        await beforeExecute(token).ConfigureAwait(false);
                    }
                    return await PowerShellScriptExecutor.ExecuteAsync(connection, script, parameters, token).ConfigureAwait(false);
                }
                finally
                {
                    if (!isolated && !token.IsCancellationRequested && connection.IsUsable)
                    {
                        lock (sync)
                        {
                            idle.Add((key, connection, TimeProvider.System.GetTimestamp()));
                        }
                    }
                    else
                    {
                        await CloseAsync(connection).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                limit.Release();
            }
        }
        finally
        {
            linked.Dispose();
            lock (sync)
            {
                running.Remove(completion.Task);
            }
            completion.SetResult();
        }
    }

    // Cancels running commands and closes all connections. The service remains usable.
    public async Task ResetAsync()
    {
        CancellationTokenSource previous;
        Task[] pending;
        lock (sync)
        {
            previous = reset;
            reset = new();
            pending = [.. running];
        }
        await previous.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(pending).ConfigureAwait(false);
        previous.Dispose();
        await CloseIdleAsync(_ => true).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
        }
        await evictionTimer.DisposeAsync().ConfigureAwait(false);
        await ResetAsync().ConfigureAwait(false);
    }

    internal Task EvictIdleAsync() => CloseIdleAsync(since => TimeProvider.System.GetElapsedTime(since) >= idleTimeout);

    private PowerShellConnection? TakeIdle(PoolKey key)
    {
        lock (sync)
        {
            for (int index = idle.Count - 1; index >= 0; index--)
            {
                if (idle[index].Key == key)
                {
                    PowerShellConnection connection = idle[index].Connection;
                    idle.RemoveAt(index);
                    if (connection.IsUsable)
                    {
                        return connection;
                    }
                    _ = CloseAsync(connection);
                }
            }
            return null;
        }
    }

    private async Task<PowerShellConnection> ConnectAsync(PowerShellRemotingPlan plan, ResolvedCredentials credentials,
        CancellationToken cancellationToken)
    {
        Task<PowerShellConnection> connecting = connect(plan, credentials);
        try
        {
            return await connecting.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = CloseWhenConnectedAsync(connecting);
            throw;
        }
    }

    private static async Task CloseWhenConnectedAsync(Task<PowerShellConnection> connecting)
    {
        try
        {
            await CloseAsync(await connecting.ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The caller already cancelled, so a failed connection attempt has nobody to report to.
        }
    }

    private Task CloseIdleAsync(Func<long, bool> shouldClose)
    {
        PowerShellConnection[] closing;
        lock (sync)
        {
            closing = [.. idle.Where(item => shouldClose(item.Since)).Select(item => item.Connection)];
            idle.RemoveAll(item => closing.Contains(item.Connection));
        }
        return Task.WhenAll(closing.Select(CloseAsync));
    }

    // Closing a remote runspace blocks, and a failure must not hide the result of a completed command.
    private static Task CloseAsync(PowerShellConnection connection) => Task.Run(async () =>
    {
        try
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The connection is discarded either way.
        }
    });

    private readonly record struct PoolKey(string Host, int Port, bool UseHttps, string Configuration,
        string? Username, string? Domain, string PasswordHash)
    {
        public static PoolKey Create(PowerShellRemotingPlan plan, ResolvedCredentials credentials) => new(
            plan.Host.ToUpperInvariant(), plan.Settings.Port, plan.Settings.UseHttps, plan.Settings.ConfigurationName,
            credentials.Username, credentials.Domain,
            credentials.Password is null ? "" : Convert.ToHexString(SHA256.HashData(credentials.Password.Bytes.Span)));
    }
}
