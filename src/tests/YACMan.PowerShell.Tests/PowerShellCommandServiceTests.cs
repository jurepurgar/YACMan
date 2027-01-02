using System.Management.Automation.Runspaces;
using Xunit;
using YACMan.Core.ConnectionSettings.PowerShell;
using YACMan.Core.ConnectionTree;
using YACMan.Core.Secrets;

namespace YACMan.PowerShell.Tests;

public sealed class PowerShellCommandServiceTests
{
    private int connections;

    private PowerShellCommandService CreateService(TimeSpan? idleTimeout = null) => new((_, _) =>
    {
        Interlocked.Increment(ref connections);
        Runspace runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        return Task.FromResult(new PowerShellConnection(runspace));
    }, idleTimeout ?? TimeSpan.FromMinutes(5));

    private static PowerShellRemotingPlan CreatePlan()
    {
        Guid fileId = Guid.NewGuid(), entryId = Guid.NewGuid();
        ConnectionEntry entry = new(entryId, "Server", ConnectionType.Rdp, "server.example");
        ConnectionWorkspace workspace = new([new ConnectionDocument(fileId, "File", [new ConnectionGroup(Guid.NewGuid(), "Group", [entry])])]);
        return PowerShellRemotingPlan.Create(workspace, fileId, entryId);
    }

    private static Task<PowerShellScriptResult> RunAsync(PowerShellCommandService service, string script,
        ResolvedCredentials? credentials = null, IReadOnlyDictionary<string, object?>? parameters = null) =>
        service.ExecuteAsync(CreatePlan(), credentials ?? new(null, null, null), new("Test", script, showsOutput: true),
            parameters, cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public async Task ReusesConnectionsOnlyForTheSameCredentialsAndIsolatesVariables()
    {
        await using PowerShellCommandService service = CreateService();
        Assert.Equal(1, (await RunAsync(service, "$value = 1 + $value; $value")).Output.Single().BaseObject);
        Assert.Equal(1, (await RunAsync(service, "$value = 1 + $value; $value")).Output.Single().BaseObject);
        Assert.Equal(1, connections);

        using ResolvedCredentials first = new("user", null, new SecretValue("one"u8));
        using ResolvedCredentials changed = new("user", null, new SecretValue("two"u8));
        await RunAsync(service, "1", first);
        await RunAsync(service, "1", changed);
        Assert.Equal(3, connections);
    }

    [Fact]
    public async Task IsolatedCommandsNeverUseOrContaminateThePool()
    {
        await using PowerShellCommandService service = CreateService();
        await RunAsync(service, "$global:marker = 'pooled'");
        using ResolvedCredentials credentials = new(null, null, null);
        PowerShellScriptResult isolated = await service.ExecuteAsync(CreatePlan(), credentials,
            new("Test", "$global:marker = 'isolated'; $global:marker", true),
            cancellationToken: TestContext.Current.CancellationToken, isolated: true);
        Assert.Equal("isolated", isolated.Output.Single().BaseObject);
        Assert.Equal("pooled", (await RunAsync(service, "$global:marker")).Output.Single().BaseObject);
        Assert.Equal(2, connections);
    }

    [Fact]
    public async Task LimitsParallelCommandsPerServer()
    {
        await using PowerShellCommandService service = CreateService();
        using SemaphoreSlim started = new(0);
        using ManualResetEventSlim release = new();
        Dictionary<string, object?> parameters = new() { ["Started"] = started, ["Release"] = release };
        Task<PowerShellScriptResult>[] commands = [.. Enumerable.Range(0, PowerShellCommandService.MaxCommandsPerServer + 1)
            .Select(_ => RunAsync(service, "param($Started, $Release) $null = $Started.Release(); $null = $Release.Wait(30000)", parameters: parameters))];
        try
        {
            for (int index = 0; index < PowerShellCommandService.MaxCommandsPerServer; index++)
            {
                Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
            }
            Assert.False(await started.WaitAsync(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken));
        }
        finally
        {
            release.Set();
        }
        await Task.WhenAll(commands);
        Assert.Equal(PowerShellCommandService.MaxCommandsPerServer, connections);
    }

    [Fact]
    public async Task ResetCancelsRunningCommandsAndServiceRemainsUsable()
    {
        await using PowerShellCommandService service = CreateService();
        using SemaphoreSlim started = new(0);
        Task<PowerShellScriptResult> running = RunAsync(service, "param($Started) $null = $Started.Release(); Start-Sleep -Seconds 30",
            parameters: new Dictionary<string, object?> { ["Started"] = started });
        Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));

        await service.ResetAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        await RunAsync(service, "1");
        Assert.Equal(2, connections);
    }

    [Fact]
    public async Task IdleConnectionsAreEvicted()
    {
        await using PowerShellCommandService service = CreateService(TimeSpan.Zero);
        await RunAsync(service, "1");
        await service.EvictIdleAsync();
        await RunAsync(service, "1");
        Assert.Equal(2, connections);
    }
}
