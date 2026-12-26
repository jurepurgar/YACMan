using System.Management.Automation;
using System.Management.Automation.Runspaces;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;
using YACMan.PowerShell;
using Xunit;

namespace YACMan.PowerShell.Tests;

public sealed class PowerShellConnectionTests
{
    private static PowerShellConnection CreateConnection()
    {
        Runspace runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        return new(runspace);
    }

    [Theory]
    [InlineData(false, 5985, "http")]
    [InlineData(true, 5986, "https")]
    public void UsesConfiguredRemotingEndpoint(bool https, int port, string scheme)
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        PowerShellRemotingSettings settings = new(https, port, "Custom.Endpoint");
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server.example", new([settings]));
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])])]);
        PowerShellRemotingPlan plan = PowerShellRemotingPlan.Create(workspace, fileId, entryId);

        WSManConnectionInfo info = PowerShellConnection.CreateConnectionInfo(plan, null);
        Assert.Equal(scheme, info.ConnectionUri.Scheme);
        Assert.Equal("server.example", info.ConnectionUri.Host);
        Assert.Equal(port, info.ConnectionUri.Port);
        Assert.Equal("/wsman", info.ConnectionUri.AbsolutePath);
        Assert.Equal("http://schemas.microsoft.com/powershell/Custom.Endpoint", info.ShellUri);
        Assert.Null(info.Credential);
        Assert.False(info.SkipCACheck);
        Assert.False(info.SkipCNCheck);
        Assert.False(info.SkipRevocationCheck);
    }

    [Fact]
    public async Task RejectsIncompleteExplicitCredentialsBeforeConnecting()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server.example");
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])])]);
        PowerShellRemotingPlan plan = PowerShellRemotingPlan.Create(workspace, fileId, entryId);
        using ResolvedCredentials noPassword = new("user", "domain", null);
        using ResolvedCredentials noUsername = new(null, "domain", null);
        await Assert.ThrowsAsync<ArgumentException>(() => PowerShellConnection.ConnectAsync(plan, noPassword));
        await Assert.ThrowsAsync<ArgumentException>(() => PowerShellConnection.ConnectAsync(plan, noUsername));
    }

    [Fact]
    public async Task CommandsShareRunspaceStateAndReturnErrors()
    {
        await using PowerShellConnection connection = CreateConnection();
        PSCommand set = new();
        set.AddScript("$global:YacManTestValue = 41");
        PowerShellCommandResult first = await connection.InvokeAsync(set, TestContext.Current.CancellationToken);
        Assert.Empty(first.Errors);

        PSCommand get = new();
        get.AddScript("$global:YacManTestValue + 1; Write-Error 'expected error'; Write-Warning 'expected warning'");
        PowerShellCommandResult result = await connection.InvokeAsync(get, TestContext.Current.CancellationToken);
        Assert.Equal(42, result.Output.Single().BaseObject);
        Assert.Contains("expected error", result.Errors.Single().ToString());
        Assert.Contains("expected warning", result.Warnings.Single().Message);
    }

    [Fact]
    public async Task CommandsAcceptParametersWithoutTreatingThemAsScript()
    {
        await using PowerShellConnection connection = CreateConnection();
        PSCommand command = new();
        command.AddCommand("Write-Output").AddParameter("InputObject", "$(throw 'must not execute')");
        PowerShellCommandResult result = await connection.InvokeAsync(command, TestContext.Current.CancellationToken);
        Assert.Equal("$(throw 'must not execute')", result.Output.Single().BaseObject);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task CancellingRunningCommandStopsItAndLeavesRunspaceUsable()
    {
        await using PowerShellConnection connection = CreateConnection();
        using ManualResetEventSlim started = new();
        using CancellationTokenSource cancellation = new();
        PSCommand command = new();
        command.AddScript("param($signal) $signal.Set(); Start-Sleep -Seconds 30").AddParameter("signal", started);
        Task<PowerShellCommandResult> running = connection.InvokeAsync(command, cancellation.Token);
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "The command did not start.");
        }
        finally
        {
            cancellation.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        PSCommand next = new();
        next.AddScript("42");
        Assert.Equal(42, (await connection.InvokeAsync(next, TestContext.Current.CancellationToken)).Output.Single().BaseObject);
    }

    [Fact]
    public async Task CancelledAndDisposedConnectionsRejectInvocation()
    {
        PowerShellConnection connection = CreateConnection();
        PSCommand command = new();
        command.AddCommand("Get-Date");
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.InvokeAsync(command, cancellation.Token));
        await connection.DisposeAsync();
        await connection.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.InvokeAsync(command, TestContext.Current.CancellationToken));
    }
}
