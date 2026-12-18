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
    private readonly List<string> history = [];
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
    private int cursor;
    private int historyIndex = -1;
    private string historyDraft = string.Empty;
    private string promptText = "PS> ";
    private readonly StringBuilder controlSequenceText = new();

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
        connection.SetHostOutput(value => _ = WriteOutputAsync(value));
        connection.SetHostSize(columns, 30);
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
                if ((character == '[' || character == 'O') && !controlSequence)
                {
                    controlSequence = true;
                    controlSequenceText.Clear();
                }
                else if (character is >= '@' and <= '~')
                {
                    HandleControlSequence(character, controlSequenceText.ToString());
                    escapeSequence = false;
                    controlSequence = false;
                    controlSequenceText.Clear();
                }
                else if (controlSequence)
                {
                    controlSequenceText.Append(character);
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
                    cursor = 0;
                    historyIndex = -1;
                    historyDraft = string.Empty;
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
                    cursor = 0;
                    if (command.Length > 0 && (history.Count == 0 || history[^1] != command))
                    {
                        history.Add(command);
                    }
                    historyIndex = -1;
                    historyDraft = string.Empty;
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
                    if (cursor > 0)
                    {
                        line.Remove(--cursor, 1);
                        removed = true;
                    }
                }
                if (removed)
                {
                    _ = WriteOutputAsync(RedrawLine());
                }
                continue;
            }
            if (char.IsControl(character))
            {
                continue;
            }
            lock (stateLock)
            {
                line.Insert(cursor++, character);
                historyIndex = -1;
            }
            _ = WriteOutputAsync(cursor == line.Length ? character.ToString() : RedrawLine());
        }
    }

    public void Resize(int columns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        Volatile.Write(ref this.columns, columns);
        connection.SetHostSize(columns, 30);
    }

    public ValueTask DisposeAsync() => new(DisposeCoreAsync());

    private async Task ProcessCommandsAsync()
    {
        try
        {
            await foreach (string command in commands.Reader.ReadAllAsync(stopping.Token).ConfigureAwait(false))
            {
                string commandText = command.Trim();
                if (string.Equals(commandText, "exit", StringComparison.OrdinalIgnoreCase))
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
                    PowerShellCommandResult result = await connection.InvokeInteractiveAsync(command, linked.Token).ConfigureAwait(false);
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

    private async Task WritePromptAsync()
    {
        string prompt = "PS> ";
        try
        {
            System.Management.Automation.PSCommand command = new();
            command.AddScript("& prompt");
            PowerShellCommandResult result = await connection.InvokeAsync(command, stopping.Token).ConfigureAwait(false);
            string candidate = string.Concat(result.Output.Select(item => item.BaseObject?.ToString() ?? item.ToString())).TrimEnd('\r', '\n');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                prompt = candidate;
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Keep the shell usable if a user-defined prompt fails.
        }
        promptText = prompt;
        await WriteOutputAsync($"\u001b[36m{prompt}\u001b[0m").ConfigureAwait(false);
    }

    private void HandleControlSequence(char final, string parameters)
    {
        string update = string.Empty;
        lock (stateLock)
        {
            switch (final)
            {
                case 'D':
                    if (cursor > 0)
                    {
                        cursor--;
                        update = "\u001b[D";
                    }
                    break;
                case 'C':
                    if (cursor < line.Length)
                    {
                        cursor++;
                        update = "\u001b[C";
                    }
                    break;
                case 'H':
                    if (cursor > 0)
                    {
                        update = $"\u001b[{cursor}D";
                        cursor = 0;
                    }
                    break;
                case 'F':
                    if (cursor < line.Length)
                    {
                        update = $"\u001b[{line.Length - cursor}C";
                        cursor = line.Length;
                    }
                    break;
                case 'A':
                    if (history.Count > 0)
                    {
                        if (historyIndex < 0)
                        {
                            historyDraft = line.ToString();
                            historyIndex = history.Count - 1;
                        }
                        else if (historyIndex > 0)
                        {
                            historyIndex--;
                        }
                        line.Clear().Append(history[historyIndex]);
                        cursor = line.Length;
                        update = RedrawLine();
                    }
                    break;
                case 'B':
                    if (historyIndex >= 0)
                    {
                        if (historyIndex < history.Count - 1)
                        {
                            line.Clear().Append(history[++historyIndex]);
                        }
                        else
                        {
                            line.Clear().Append(historyDraft);
                            historyIndex = -1;
                            historyDraft = string.Empty;
                        }
                        cursor = line.Length;
                        update = RedrawLine();
                    }
                    break;
                case '~' when parameters == "3":
                    if (cursor < line.Length)
                    {
                        line.Remove(cursor, 1);
                        update = RedrawLine();
                    }
                    break;
            }
        }
        if (update.Length > 0)
        {
            _ = WriteOutputAsync(update);
        }
    }

    private string RedrawLine()
    {
        StringBuilder redraw = new();
        redraw.Append("\r\u001b[2K").Append("\u001b[36m").Append(promptText).Append("\u001b[0m").Append(line);
        int distance = line.Length - cursor;
        if (distance > 0)
        {
            redraw.Append("\u001b[").Append(distance).Append('D');
        }
        return redraw.ToString();
    }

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
        connection.SetHostOutput(null);
        await connection.DisposeAsync().ConfigureAwait(false);
        stopping.Dispose();
    }
}
