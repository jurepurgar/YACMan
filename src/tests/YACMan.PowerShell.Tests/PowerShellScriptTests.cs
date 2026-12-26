using System.Management.Automation;
using System.Management.Automation.Runspaces;
using YACMan.PowerShell;
using Xunit;

namespace YACMan.PowerShell.Tests;

public sealed class PowerShellScriptTests
{
    private static PowerShellConnection CreateConnection()
    {
        Runspace runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        return new(runspace);
    }

    [Fact]
    public async Task ScriptDefinitionControlsOutputAndPassesParametersSafely()
    {
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptDefinition definition = new("Echo", "param([string] $Value) Write-Output $Value", showsOutput: false);
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, definition, new Dictionary<string, object?> { ["Value"] = "$(throw 'must not execute')" }, TestContext.Current.CancellationToken);
        Assert.False(result.Definition.ShowsOutput);
        Assert.Equal("$(throw 'must not execute')", result.Output.Single().BaseObject);
    }

    [Fact]
    public async Task NonTerminatingErrorsFailScriptExecution()
    {
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptDefinition definition = new("Fail", "Write-Output 42; Write-Error 'expected failure'", showsOutput: false);
        PowerShellScriptException error = await Assert.ThrowsAsync<PowerShellScriptException>(() =>
            PowerShellScriptExecutor.ExecuteAsync(connection, definition, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("Fail", error.ScriptName);
        Assert.Contains("expected failure", error.Message);
        Assert.Equal(42, error.Result.Output.Single().BaseObject);
    }

    [Fact]
    public async Task OutputlessDefinitionStillReturnsStructuredExecutionResult()
    {
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptDefinition definition = new("Silent", "param([int] $SessionId) $global:LoggedOff = $SessionId", showsOutput: false);
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, definition, new Dictionary<string, object?> { ["SessionId"] = 42 }, TestContext.Current.CancellationToken);
        Assert.False(result.Definition.ShowsOutput);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task ScriptPreservesOutputAndDiagnosticsForTheCallerToDisplay()
    {
        await using PowerShellConnection connection = CreateConnection();
        PowerShellScriptDefinition definition = new("Display", "'first'; 'second'; Write-Warning 'expected warning'", showsOutput: true);
        PowerShellScriptResult result = await PowerShellScriptExecutor.ExecuteAsync(connection, definition, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Definition.ShowsOutput);
        Assert.Equal(["first", "second"], result.Output.Select(item => item.BaseObject));
        Assert.Equal("expected warning", result.Warnings.Single().Message);
    }
}
