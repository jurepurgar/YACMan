using System.Text;
using System.Threading.Channels;

namespace YACMan.PowerShell;

public sealed class PowerShellInteractiveSession : IAsyncDisposable
{
    private readonly PowerShellConnection connection;
    private readonly Channel<string> commands = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = true
    });
    private readonly StringBuilder line = new();
    private readonly Lock stateLock = new();
    private readonly CancellationTokenSource stopping = new();
    private Task? processor;
    private Task outputQueue = Task.CompletedTask;
    private Func<string, Task>? output;
    private Action<Exception?>? exited;
    private CancellationTokenSource? commandCancellation;
    private int columns;
    private int started;
    private int exitedOnce;
    private bool disposed;
    private bool escapeSequence;
    private bool controlSequence;
    private bool lastWasCarriageReturn;

    public PowerShellInteractiveSession(PowerShellConnection connection)
    {
        this.connection = connection;
    }

    public bool IsRunning => Volatile.Read(ref started) != 0 && processor is { IsCompleted: false };

    public async Task StartAsync(Func<string, Task> onOutput, Action<Exception?> onExit, int columns)
    {
        ArgumentNullException.ThrowIfNull(onOutput);
        ArgumentNullException.ThrowIfNull(onExit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        if (Interlocked.Exchange(ref started, 1) != 0)
        {
            throw new InvalidOperationException("The PowerShell session has already been started.");
        }
        output = onOutput;
        exited = onExit;
        this.columns = columns;
        processor = Task.Run(ProcessCommandsAsync);
        await WritePromptAsync().ConfigureAwait(false);
    }

    public void Send(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (stateLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
        }
        foreach (char character in data)
        {
            if (character == '\u001b')
            {
                escapeSequence = true;
                continue;
            }
            if (escapeSequence)
            {
                if (character == '[' && !controlSequence)
                {
                    controlSequence = true;
                }
                else if (character is >= '@' and <= '~')
                {
                    escapeSequence = false;
                    controlSequence = false;
                }
                continue;
            }
            if (character == '\u0003')
            {
                bool running;
                lock (stateLock)
                {
                    running = commandCancellation is not null;
                    commandCancellation?.Cancel();
                    line.Clear();
                }
                Task outputTask = WriteOutputAsync("^C\r\n");
                if (!running)
                {
                    _ = outputTask.ContinueWith(_ => WritePromptAsync(), TaskScheduler.Default);
                }
                continue;
            }
            if (character == '\n' && lastWasCarriageReturn)
            {
                lastWasCarriageReturn = false;
                continue;
            }
            lastWasCarriageReturn = character == '\r';
            if (character is '\r' or '\n')
            {
                string command;
                lock (stateLock)
                {
                    command = line.ToString();
                    line.Clear();
                }
                _ = WriteOutputAsync("\r\n");
                if (command.Length > 0)
                {
                    if (!commands.Writer.TryWrite(command))
                    {
                        NotifyExit(new InvalidOperationException("The PowerShell input queue is closed."));
                    }
                }
                else
                {
                    _ = WritePromptAsync();
                }
                continue;
            }
            if (character is '\b' or '\u007f')
            {
                bool removed = false;
                lock (stateLock)
                {
                    if (line.Length > 0)
                    {
                        line.Length--;
                        removed = true;
                    }
                }
                if (removed)
                {
                    _ = WriteOutputAsync("\b \b");
                }
                continue;
            }
            if (char.IsControl(character))
            {
                continue;
            }
            lock (stateLock)
            {
                line.Append(character);
            }
            _ = WriteOutputAsync(character.ToString());
        }
    }

    public void Resize(int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        Volatile.Write(ref this.columns, columns);
    }

    public ValueTask DisposeAsync() => new(DisposeCoreAsync());

    private async Task ProcessCommandsAsync()
    {
        try
        {
            await foreach (string command in commands.Reader.ReadAllAsync(stopping.Token).ConfigureAwait(false))
            {
                if (string.Equals(command.Trim(), "exit", StringComparison.OrdinalIgnoreCase))
                {
                    NotifyExit(null);
                    break;
                }
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                lock (stateLock)
                {
                    commandCancellation = linked;
                }
                try
                {
                    System.Management.Automation.PSCommand invocation = new();
                    invocation.AddScript(command).AddCommand("Out-String").AddParameter("Width", Math.Max(40, Volatile.Read(ref columns)));
                    PowerShellCommandResult result = await connection.InvokeAsync(invocation, linked.Token).ConfigureAwait(false);
                    foreach (var item in result.Output)
                    {
                        await WriteOutputAsync(item.BaseObject?.ToString() ?? item.ToString()).ConfigureAwait(false);
                    }
                    foreach (var error in result.Errors)
                    {
                        await WriteOutputAsync($"\u001b[31m{error}\u001b[0m\r\n").ConfigureAwait(false);
                    }
                    foreach (var warning in result.Warnings)
                    {
                        await WriteOutputAsync($"\u001b[33mWARNING: {warning.Message}\u001b[0m\r\n").ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (linked.IsCancellationRequested && !stopping.IsCancellationRequested)
                {
                    await WriteOutputAsync("\u001b[33mCommand cancelled.\u001b[0m\r\n").ConfigureAwait(false);
                }
                finally
                {
                    lock (stateLock)
                    {
                        commandCancellation = null;
                    }
                }
                await WritePromptAsync().ConfigureAwait(false);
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

    private async Task WritePromptAsync() => await WriteOutputAsync("\u001b[36mPS> \u001b[0m").ConfigureAwait(false);

    private Task WriteOutputAsync(string text)
    {
        lock (stateLock)
        {
            Task task = WriteOutputCoreAsync(outputQueue, text);
            outputQueue = task;
            return task;
        }
    }

    private async Task WriteOutputCoreAsync(Task previous, string text)
    {
        try
        {
            await previous.ConfigureAwait(false);
            if (output is { } callback)
            {
                await callback(text).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            NotifyExit(ex);
        }
    }

    private void NotifyExit(Exception? error)
    {
        if (Interlocked.Exchange(ref exitedOnce, 1) == 0)
        {
            exited?.Invoke(error);
        }
    }

    private async Task DisposeCoreAsync()
    {
        lock (stateLock)
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            commandCancellation?.Cancel();
        }
        stopping.Cancel();
        commands.Writer.TryComplete();
        if (processor is not null)
        {
            try
            {
                await processor.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        await outputQueue.ConfigureAwait(false);
        await connection.DisposeAsync().ConfigureAwait(false);
        stopping.Dispose();
    }
}
