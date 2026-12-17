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
