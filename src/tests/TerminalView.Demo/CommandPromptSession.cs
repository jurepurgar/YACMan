using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;

namespace TerminalView.Demo;

internal sealed class CommandPromptSession : IAsyncDisposable
{
    private readonly FileStream input;
    private readonly FileStream output;
    private readonly SafePseudoConsoleHandle console;
    private readonly SafeProcessHandle process;
    private readonly Channel<byte[]> writes = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task reader;
    private readonly Task writer;
    private readonly Task waiter;
    private readonly object disposeLock = new();
    private Task? disposeTask;
    private int closing;
    private int processExited;

    private CommandPromptSession(FileStream input, FileStream output, SafePseudoConsoleHandle console, SafeProcessHandle process,
        Action<byte[]> onOutput, Action<Exception?> onExit)
    {
        this.input = input;
        this.output = output;
        this.console = console;
        this.process = process;
        reader = Task.Run(() => ReadOutput(onOutput, onExit));
        writer = Task.Run(() => WriteInput(onExit));
        waiter = Task.Run(() => WaitForProcess(onExit));
    }

    internal static CommandPromptSession Start(int columns, int rows, Action<byte[]> onOutput, Action<Exception?> onExit)
    {
        ArgumentNullException.ThrowIfNull(onOutput);
        ArgumentNullException.ThrowIfNull(onExit);
        if (NativeMethods.CreatePipe(out SafeFileHandle inputRead, out SafeFileHandle inputWrite, 0, 0) == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        using (inputRead)
        {
            SafeFileHandle? outputRead = null;
            SafePseudoConsoleHandle? console = null;
            FileStream? input = null;
            FileStream? output = null;
            SafeProcessHandle? process = null;
            try
            {
                if (NativeMethods.CreatePipe(out outputRead, out SafeFileHandle outputWrite, 0, 0) == 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
                using (outputWrite)
                {
                    int result = NativeMethods.CreatePseudoConsole(Size(columns, rows), inputRead, outputWrite, 0, out nint handle);
                    Marshal.ThrowExceptionForHR(result);
                    console = new SafePseudoConsoleHandle(handle);
                    input = new FileStream(inputWrite, FileAccess.Write, 4096, false);
                    output = new FileStream(outputRead, FileAccess.Read, 4096, false);
                    process = StartProcess(console);
                    return new CommandPromptSession(input, output, console, process, onOutput, onExit);
                }
            }
            catch
            {
                output?.Dispose();
                outputRead?.Dispose();
                input?.Dispose();
                inputWrite.Dispose();
                console?.Dispose();
                process?.Dispose();
                throw;
            }
        }
    }

    internal void Send(string text)
    {
        if (Volatile.Read(ref closing) == 0 && !writes.Writer.TryWrite(Encoding.UTF8.GetBytes(text)))
        {
            throw new InvalidOperationException("The command prompt input is no longer available.");
        }
    }

    internal void Resize(int columns, int rows)
    {
        if (Volatile.Read(ref closing) == 0)
        {
            Marshal.ThrowExceptionForHR(NativeMethods.ResizePseudoConsole(console, Size(columns, rows)));
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (disposeLock)
        {
            return new ValueTask(disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        Interlocked.Exchange(ref closing, 1);
        writes.Writer.TryComplete();
        // Close off the UI thread, while the independent output reader keeps draining ConPTY.
        await Task.Run(console.Dispose).ConfigureAwait(false);
        input.Dispose();
        await Task.WhenAll(reader, writer, waiter).ConfigureAwait(false);
        output.Dispose();
        process.Dispose();
    }

    private void WaitForProcess(Action<Exception?> onExit)
    {
        uint result = NativeMethods.WaitForSingleObject(process, uint.MaxValue);
        if (result != 0)
        {
            if (Volatile.Read(ref closing) == 0)
            {
                onExit(new Win32Exception(Marshal.GetLastPInvokeError()));
            }
            return;
        }
        Interlocked.Exchange(ref processExited, 1);
        if (Volatile.Read(ref closing) == 0)
        {
            if (NativeMethods.GetExitCodeProcess(process, out uint exitCode) == 0)
            {
                onExit(new Win32Exception(Marshal.GetLastPInvokeError()));
            }
            else if (exitCode != 0)
            {
                onExit(new InvalidOperationException($"Command Prompt exited with code 0x{exitCode:X8}."));
            }
            else
            {
                onExit(null);
            }
        }
    }

    private void ReadOutput(Action<byte[]> onOutput, Action<Exception?> onExit)
    {
        try
        {
            byte[] buffer = new byte[4096];
            int count;
            while ((count = output.Read(buffer, 0, buffer.Length)) != 0)
            {
                onOutput(buffer.AsSpan(0, count).ToArray());
            }
        }
        catch (IOException ex)
        {
            if (Volatile.Read(ref closing) == 0)
            {
                onExit(ex);
            }
        }
    }

    private async Task WriteInput(Action<Exception?> onExit)
    {
        try
        {
            await foreach (byte[] bytes in writes.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                input.Write(bytes, 0, bytes.Length);
                input.Flush();
            }
        }
        catch (IOException ex)
        {
            if (Volatile.Read(ref closing) == 0 && Volatile.Read(ref processExited) == 0)
            {
                onExit(ex);
            }
        }
    }

    private static NativeMethods.Coord Size(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(columns, short.MaxValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rows, short.MaxValue);
        return new((short)columns, (short)rows);
    }

    private static SafeProcessHandle StartProcess(SafePseudoConsoleHandle console)
    {
        nuint bytes = 0;
        NativeMethods.InitializeProcThreadAttributeList(0, 1, 0, ref bytes);
        if (bytes == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        nint attributes = Marshal.AllocHGlobal(checked((nint)bytes));
        bool initialized = false;
        nint commandLine = 0;
        try
        {
            if (NativeMethods.InitializeProcThreadAttributeList(attributes, 1, 0, ref bytes) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            initialized = true;
            if (NativeMethods.UpdateProcThreadAttribute(attributes, 0, NativeMethods.PseudoConsoleAttribute, console.DangerousGetHandle(), (nuint)IntPtr.Size, 0, 0) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            string executable = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            commandLine = Marshal.StringToHGlobalUni($"\"{executable}\"");
            var startup = new NativeMethods.StartupInfoEx
            {
                StartupInfo = new NativeMethods.StartupInfo { Size = (uint)Marshal.SizeOf<NativeMethods.StartupInfoEx>() },
                AttributeList = attributes
            };
            if (NativeMethods.CreateProcess(executable, commandLine, 0, 0, 0, NativeMethods.ExtendedStartupInfoPresent, 0, 0, ref startup, out var process) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            using var threadHandle = new SafeWaitHandle(process.Thread, true);
            return new SafeProcessHandle(process.Process, true);
        }
        finally
        {
            if (initialized)
            {
                NativeMethods.DeleteProcThreadAttributeList(attributes);
            }
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(commandLine);
        }
    }
}
