using System.Globalization;
using System.Management.Automation;
using System.Text;
using YACMan.PowerShell;

namespace YACMan.App.Connections;

internal static class PowerShellServerOperations
{
    public static PowerShellScriptDefinition ListSessions { get; } = new("List sessions", """
        $ErrorActionPreference = 'Stop'
        $output = @(& "$env:SystemRoot\System32\quser.exe" 2>&1)
        $exitCode = $LASTEXITCODE
        if ($exitCode -ne 0)
        {
            if (($output -join [Environment]::NewLine) -match 'No User|No user')
            {
                return
            }
            throw "quser.exe failed with exit code $exitCode`: $($output -join '; ')"
        }
        Write-Output $output
        """, showsOutput: true);

    public static PowerShellScriptDefinition LogOffSession { get; } = new("Log off session", """
        param([Parameter(Mandatory)] [string] $UserName)
        $ErrorActionPreference = 'Stop'
        $normalizedUser = ($UserName -split '@')[0]
        $normalizedUser = $normalizedUser.Substring($normalizedUser.LastIndexOf('\') + 1)
        $sessions = @(& "$env:SystemRoot\System32\quser.exe" 2>&1)
        $queryExitCode = $LASTEXITCODE
        if ($queryExitCode -ne 0)
        {
            throw "quser.exe failed with exit code $queryExitCode`: $($sessions -join '; ')"
        }
        $matches = @(
            foreach ($line in @($sessions | Select-Object -Skip 1))
            {
                $tokens = @($line.TrimStart('>', ' ') -split '\s+' | Where-Object { $_.Length -gt 0 })
                $idIndex = -1
                for ($index = 1; $index -lt $tokens.Count - 3; $index++)
                {
                    if ($tokens[$index] -match '^\d+$')
                    {
                        $idIndex = $index
                        break
                    }
                }
                if ($idIndex -ge 1 -and $tokens[0].Equals($normalizedUser, [StringComparison]::OrdinalIgnoreCase) -and
                    $tokens[$idIndex + 1].Equals('Active', [StringComparison]::OrdinalIgnoreCase))
                {
                    [int]$tokens[$idIndex]
                }
            }
        )
        if ($matches.Count -eq 0)
        {
            throw "No active RDP session matched user '$normalizedUser'. Use List sessions to inspect the server sessions."
        }
        if ($matches.Count -gt 1)
        {
            throw "Multiple active RDP sessions matched user '$normalizedUser'. Use List sessions to identify the intended session."
        }
        $output = @(& "$env:SystemRoot\System32\logoff.exe" $matches[0] 2>&1)
        $logoffExitCode = $LASTEXITCODE
        if ($logoffExitCode -ne 0)
        {
            throw "logoff.exe failed with exit code $logoffExitCode`: $($output -join '; ')"
        }
        """, showsOutput: false);

    public static string FormatOutput(PowerShellScriptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        StringBuilder text = new();
        foreach (PSObject item in result.Output)
        {
            if (item.BaseObject is string value)
            {
                text.AppendLine(value);
                continue;
            }
            foreach (PSPropertyInfo property in item.Properties)
            {
                text.Append(property.Name).Append(": ").AppendLine(Convert.ToString(property.Value, CultureInfo.CurrentCulture));
            }
            text.AppendLine();
        }
        foreach (WarningRecord warning in result.Warnings)
        {
            text.Append("WARNING: ").AppendLine(warning.Message);
        }
        return text.ToString().TrimEnd();
    }
}
