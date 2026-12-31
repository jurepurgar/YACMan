using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;
using YACMan.Core.ConnectionSettings.Mcp;
using YACMan.Core.ConnectionTree;
using YACMan.PowerShell;
using YACMan.Ssh;

namespace YACMan.App.Mcp.Tools;

internal sealed record McpCommandResult(string Transport, string StandardOutput, string StandardError,
    int? ExitStatus, string? ExitSignal, bool? PowerShellHadErrors, int? LastNativeExitCode);

internal sealed class McpCommandTools(Func<CancellationToken, Task<McpWorkspaceState>> captureState,
    IMcpPowerShellTargets powerShell, IMcpSshCommandTargets ssh, McpApproval approval)
{
    internal static readonly PowerShellScriptDefinition Script = new("Run command", """
        param([string] $Command)
        $output = [System.Text.StringBuilder]::new()
        $errors = [System.Text.StringBuilder]::new()
        $hadErrors = $false
        $limit = 1048576
        $global:LASTEXITCODE = $null
        & ([scriptblock]::Create($Command)) *>&1 | ForEach-Object {
            $isError = $_ -is [System.Management.Automation.ErrorRecord]
            if ($isError)
            {
                $hadErrors = $true
                $builder = $errors
            }
            else
            {
                $builder = $output
            }
            $text = ($_ | Out-String -Width 4096)
            if ($builder.Length + $text.Length -gt $limit)
            {
                throw 'Command output exceeded the 1048576-character limit for a stream. The remote command may have partially executed.'
            }
            [void] $builder.Append($text)
        }
        [pscustomobject]@{ Output = $output.ToString(); Errors = $errors.ToString(); HadErrors = $hadErrors; LastNativeExitCode = $global:LASTEXITCODE }
        """, showsOutput: true);

    [McpServerTool(Name = McpToolIds.RunCommand, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("Run a noninteractive command on one server. RDP entries use PowerShell remoting; SSH entries use the remote SSH shell. PowerShellHadErrors reports PowerShell error records, not native program exit codes. Commands can change data. Cancellation and timeout do not guarantee the remote process stops.")]
    public async Task<McpCommandResult> RunCommandAsync(RequestContext<CallToolRequestParams> context,
        [Description("ID of the connection file.")] Guid fileId,
        [Description("ID of the server.")] Guid serverId,
        [Description("PowerShell script or SSH shell command, according to the server type.")] string command,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\0'))
        {
            throw new McpException("A nonempty command without NUL characters is required.");
        }
        bool executionAttempted = false;
        try
        {
            McpWorkspaceState state = await captureState(cancellationToken);
            McpToolTarget allowed = McpToolAccess.GetAllowedServer(state.Workspace, fileId, serverId, McpToolIds.RunCommand);
            string formattedCommand = FormatCommandForApproval(command);
            if (allowed.Server.ConnectionType == ConnectionType.Rdp)
            {
                McpServerTarget target = await powerShell.GetTargetAsync(fileId, serverId, McpToolIds.RunCommand, cancellationToken);
                string binding = JsonSerializer.Serialize(new { fileId, serverId, target, command });
                await approval.RequireAsync(context, $"Run this PowerShell command on '{target.Name}' ({target.Host}:{target.Port})?\n\n{formattedCommand}",
                    cancellationToken, binding);
                executionAttempted = true;
                PowerShellScriptResult result = await powerShell.ExecuteAsync(fileId, serverId, McpToolIds.RunCommand, target, Script,
                    new Dictionary<string, object?> { ["Command"] = command }, cancellationToken);
                if (result.Output.Count != 1 || result.Output[0].Properties["Output"]?.Value is not string output ||
                    result.Output[0].Properties["Errors"]?.Value is not string errors ||
                    result.Output[0].Properties["HadErrors"]?.Value is not bool hadErrors ||
                    result.Output[0].Properties["LastNativeExitCode"] is not { } nativeCodeProperty)
                {
                    throw new InvalidOperationException("The PowerShell command did not return a valid result.");
                }
                object? nativeCode = nativeCodeProperty.Value;
                if (nativeCode is not null and not int)
                {
                    throw new InvalidOperationException("The PowerShell command returned an invalid native exit code.");
                }
                return new("PowerShell", output, errors, null, null, hadErrors, (int?)nativeCode);
            }
            if (allowed.Server.ConnectionType == ConnectionType.Ssh)
            {
                McpSshTarget target = await ssh.GetTargetAsync(fileId, serverId, McpToolIds.RunCommand, cancellationToken);
                string binding = JsonSerializer.Serialize(new { fileId, serverId, target, command });
                await approval.RequireAsync(context, $"Run this SSH command on '{target.Name}' ({target.Host}:{target.Port})?\n\n{formattedCommand}",
                    cancellationToken, binding);
                executionAttempted = true;
                SshCommandResult result = await ssh.ExecuteCommandAsync(fileId, serverId, target, command, cancellationToken);
                return new("SSH", result.StandardOutput, result.StandardError, result.ExitStatus, result.ExitSignal, null, null);
            }
            throw new NotSupportedException("This connection type does not support remote command execution.");
        }
        catch (Exception ex) when (ex is not (McpException or InputRequiredException or OperationCanceledException))
        {
            string message = executionAttempted ? $"{ex.Message} The command may have partially executed." : ex.Message;
            throw new McpException(message, ex);
        }
    }

    internal static string FormatCommandForApproval(string command)
    {
        int longestRun = 0;
        int run = 0;
        foreach (char character in command)
        {
            run = character == '`' ? run + 1 : 0;
            longestRun = Math.Max(longestRun, run);
        }
        string fence = new('`', Math.Max(3, longestRun + 1));
        return $"{fence}\n{command}\n{fence}";
    }
}
