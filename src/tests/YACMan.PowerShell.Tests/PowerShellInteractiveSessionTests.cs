using System.Collections.Concurrent;
using System.Management.Automation.Runspaces;
using YACMan.PowerShell;
using Xunit;

namespace YACMan.PowerShell.Tests;

public sealed class PowerShellInteractiveSessionTests
{
    private static PowerShellConnection CreateConnection()
    {
        Runspace runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        return new(runspace);
    }

    [Fact]
    public async Task ExecutesCommandsAndPreservesRunspaceState()
    {
        await using PowerShellConnection connection = CreateConnection();
        await using PowerShellInteractiveSession session = new(connection);
        ConcurrentQueue<string> output = [];
        await session.StartAsync(text =>
        {
            output.Enqueue(text);
            return Task.CompletedTask;
        }, _ => { }, 100);

        session.Send("$global:Example = 20\r");
        await WaitForAsync(() => string.Concat(output).Split("PS>", StringSplitOptions.None).Length >= 3);
        output.Clear();
        session.Send("$global:Example + 22\r");
        await WaitForAsync(() => string.Concat(output).Contains("42"));

        Assert.Contains("42", string.Concat(output));
        Assert.Contains("PS>", string.Concat(output));
    }

    [Fact]
    public async Task ReportsErrorsAndExitEndsSession()
    {
        await using PowerShellConnection connection = CreateConnection();
        await using PowerShellInteractiveSession session = new(connection);
        ConcurrentQueue<string> output = [];
        TaskCompletionSource<Exception?> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await session.StartAsync(text =>
        {
            output.Enqueue(text);
            return Task.CompletedTask;
        }, error => exited.TrySetResult(error), 100);

        session.Send("Write-Error 'expected interactive error'\r");
        await WaitForAsync(() => string.Concat(output).Contains("expected interactive error"));
        session.Send("exit\r");
        Assert.Null(await exited.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task ControlCStopsACommandAndReturnsToPrompt()
    {
        await using PowerShellConnection connection = CreateConnection();
        await using PowerShellInteractiveSession session = new(connection);
        ConcurrentQueue<string> output = [];
        await session.StartAsync(text =>
        {
            output.Enqueue(text);
            return Task.CompletedTask;
        }, _ => { }, 100);
        output.Clear();
        session.Send("Start-Sleep -Seconds 30\r");
        await WaitForAsync(() => string.Concat(output).Contains("Start-Sleep"));
        session.Send("\u0003");
        await WaitForAsync(() => string.Concat(output).Contains("Command cancelled."));
        Assert.Contains("PS>", string.Concat(output));
    }

    [Fact]
    public async Task ResizeAndInputEditingAreApplied()
    {
        await using PowerShellConnection connection = CreateConnection();
        await using PowerShellInteractiveSession session = new(connection);
        ConcurrentQueue<string> output = [];
        await session.StartAsync(text =>
        {
            output.Enqueue(text);
            return Task.CompletedTask;
        }, _ => { }, 80);
        session.Resize(120);
        session.Send("123\r");
        await WaitForAsync(() => string.Concat(output).Contains("13"));
        Assert.Contains("13", string.Concat(output));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
