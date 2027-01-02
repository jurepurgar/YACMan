using System.Management.Automation;

namespace YACMan.PowerShell;

public sealed record PowerShellScriptDefinition
{
    public PowerShellScriptDefinition(string name, string script, bool showsOutput)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(script);
        Name = name.Trim();
        Script = script;
        ShowsOutput = showsOutput;
    }

    public string Name { get; }
    public string Script { get; }
    public bool ShowsOutput { get; }
}

public static class PowerShellScriptExecutor
{
    public static async Task<PowerShellScriptResult> ExecuteAsync(PowerShellConnection connection,
        PowerShellScriptDefinition definition, IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(definition);
        PSCommand command = new();
        // A local scope keeps script variables from leaking into later calls on a reused connection.
        command.AddScript(definition.Script, useLocalScope: true);
        if (parameters is not null)
        {
            foreach (KeyValuePair<string, object?> parameter in parameters)
            {
                command.AddParameter(parameter.Key, parameter.Value);
            }
        }

        PowerShellCommandResult result = await connection.InvokeAsync(command, cancellationToken).ConfigureAwait(false);
        if (result.Errors.Count > 0)
        {
            throw new PowerShellScriptException(definition.Name,
                string.Join(Environment.NewLine, result.Errors.Select(FormatError)), result);
        }
        return new(definition, result.Output, result.Warnings, result.Verbose, result.Debug, result.Information);
    }

    private static string FormatError(ErrorRecord error)
    {
        string message = error.Exception?.Message ?? error.ToString();
        return string.IsNullOrWhiteSpace(error.FullyQualifiedErrorId)
            ? message
            : $"{message} [{error.FullyQualifiedErrorId}]";
    }
}

public sealed class PowerShellScriptException(string scriptName, string message, PowerShellCommandResult result) : Exception(message)
{
    public string ScriptName { get; } = scriptName;
    public PowerShellCommandResult Result { get; } = result;
}

public sealed record PowerShellScriptResult(
    PowerShellScriptDefinition Definition,
    IReadOnlyList<PSObject> Output,
    IReadOnlyList<WarningRecord> Warnings,
    IReadOnlyList<VerboseRecord> Verbose,
    IReadOnlyList<DebugRecord> Debug,
    IReadOnlyList<InformationRecord> Information);
