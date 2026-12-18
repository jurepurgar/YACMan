using System.Collections.Concurrent;
using System.Management.Automation.Runspaces;
using YACMan.PowerShell;
using Xunit;

namespace YACMan.PowerShell.Tests;

public sealed class PowerShellInteractiveSessionTests
{
    private static PowerShellConnection CreateConnection()
    {
        YacManPowerShellHost host = new();
        Runspace runspace = RunspaceFactory.CreateRunspace(host);
        runspace.Open();
        return new(runspace, null, host);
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
        await WaitForAsync(() => CountOccurrences(string.Concat(output), "\u001b[36m") >= 2);
        output.Clear();
        session.Send("$global:Example + 22\r");
        await WaitForAsync(() => string.Concat(output).Contains("42"));

        Assert.Contains("42", string.Concat(output));
        Assert.Contains("\u001b[36m", string.Concat(output));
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
    public async Task ClearHostAndRemotePromptAreRenderedWithoutCallingTheConsoleHost()
    {
        await using PowerShellConnection connection = CreateConnection();
        await using PowerShellInteractiveSession session = new(connection);
        ConcurrentQueue<string> output = [];
        await session.StartAsync(text =>
        {
            output.Enqueue(text);
            return Task.CompletedTask;
        }, error => Assert.Null(error), 100);
        output.Clear();
        session.Send("function prompt { 'REMOTE> ' }\r");
        await WaitForAsync(() => string.Concat(output).Contains("REMOTE>"));
        output.Clear();
        session.Send("cls\r");
        await WaitForAsync(() => string.Concat(output).Contains("\u001b[2J\u001b[H"));
        Assert.DoesNotContain("host program", string.Concat(output), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("REMOTE>", string.Concat(output));
    }

    [Fact]
    public async Task ArrowKeysEditTheCurrentLineAndNavigateHistory()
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
        session.Send("1+1");
        session.Send("\u001b[D");
        session.Send("2\r");
        await WaitForAsync(() => string.Concat(output).Contains("22"));
        output.Clear();
        session.Send("\u001bOA\r");
        await WaitForAsync(() => string.Concat(output).Contains("22"));
        Assert.Contains("1+21", string.Concat(output));
    }

    [Fact]
    public async Task HostProgressAndInformationAreRendered()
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
        session.Send("Write-Progress -Activity Test -Status Working -PercentComplete 40; Write-Information 'info' -InformationAction Continue\r");
        await WaitForAsync(() => string.Concat(output).Contains("Working 40%") && string.Concat(output).Contains("info"));
        Assert.Contains("Test", string.Concat(output));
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
        Assert.Contains("\u001b[36m", string.Concat(output));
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

    private static int CountOccurrences(string text, string value)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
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
