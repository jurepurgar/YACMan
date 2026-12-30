using YACMan.PowerShell;

namespace YACMan.App.Mcp.Tools;

internal static class McpFileScripts
{
    internal static readonly PowerShellScriptDefinition List = new("List files", """
        param([string] $Path, [bool] $Recursive, [int] $Offset, [int] $Limit)
        $ErrorActionPreference = 'Stop'
        $directory = Get-Item -LiteralPath $Path -Force
        if ($directory -isnot [System.IO.DirectoryInfo]) { throw 'The specified path is not a filesystem directory.' }
        Get-ChildItem -LiteralPath $directory.FullName -Force -Recurse:$Recursive | Select-Object -Skip $Offset -First $Limit | ForEach-Object {
            $size = $null
            if (-not $_.PSIsContainer) { $size = $_.Length }
            [pscustomobject]@{
                Path = $_.FullName
                Name = $_.Name
                IsDirectory = $_.PSIsContainer
                Size = $size
            }
        }
        """, showsOutput: true);

    internal static readonly PowerShellScriptDefinition ReadChunk = new("Read file chunk", """
        param([string] $Path, [long] $Offset, [int] $ChunkSize)
        $ErrorActionPreference = 'Stop'
        $file = Get-Item -LiteralPath $Path -Force
        if ($file -isnot [System.IO.FileInfo]) { throw 'The specified path is not a filesystem file.' }
        $stream = [System.IO.File]::Open($file.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
        try {
            [void] $stream.Seek($Offset, [System.IO.SeekOrigin]::Begin)
            $bytes = [byte[]]::new($ChunkSize)
            $count = 0
            while ($count -lt $bytes.Length) {
                $read = $stream.Read($bytes, $count, $bytes.Length - $count)
                if ($read -eq 0) { break }
                $count += $read
            }
            [Convert]::ToBase64String($bytes, 0, $count)
        }
        finally { $stream.Dispose() }
        """, showsOutput: true);

    internal static readonly PowerShellScriptDefinition Read = new("Read file", """
        param([string] $Path, [int] $StartLine, [int] $Limit)
        $ErrorActionPreference = 'Stop'
        $file = Get-Item -LiteralPath $Path -Force
        if ($file -isnot [System.IO.FileInfo]) { throw 'The specified path is not a filesystem file.' }
        $stream = [System.IO.File]::Open($file.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
        $reader = $null
        try {
            $reader = [System.IO.StreamReader]::new($stream, [System.Text.UTF8Encoding]::new($false, $true), $true)
            $number = 0
            $returned = 0
            while (($line = $reader.ReadLine()) -ne $null) {
                $number++
                if ($number -lt $StartLine) { continue }
                $truncated = $line.Length -gt 4096
                if ($truncated) { $line = $line.Substring(0, 4096) }
                [pscustomobject]@{ LineNumber = $number; Text = $line; Truncated = $truncated }
                $returned++
                if ($returned -ge $Limit) { break }
            }
        }
        finally {
            if ($null -ne $reader) { $reader.Dispose() }
            $stream.Dispose()
        }
        """, showsOutput: true);
}
