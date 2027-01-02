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

    internal static readonly PowerShellScriptDefinition CreateUpload = new("Create upload staging file", """
        param([string] $Path, [string] $Temporary)
        $ErrorActionPreference = 'Stop'
        if ($Path.EndsWith('\') -or $Path.EndsWith('/')) { throw 'The destination must include a filename.' }
        $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
        if ([System.IO.Path]::GetFileName($destination).Contains(':')) { throw 'Alternate data streams are not supported as destinations.' }
        $temporaryPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Temporary)
        $stream = [System.IO.File]::Open($temporaryPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        $stream.Dispose()
        """, showsOutput: false);

    internal static readonly PowerShellScriptDefinition WriteUploadChunk = new("Write upload chunk", """
        param([string] $Temporary, [long] $Offset, [string] $Data)
        $ErrorActionPreference = 'Stop'
        $temporaryPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Temporary)
        $bytes = [Convert]::FromBase64String($Data)
        $stream = [System.IO.File]::Open($temporaryPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        try {
            if ($stream.Length -ne $Offset) { throw 'The upload staging file has an unexpected length.' }
            $stream.Position = $Offset
            $stream.Write($bytes, 0, $bytes.Length)
        }
        finally { $stream.Dispose() }
        """, showsOutput: false);

    internal static readonly PowerShellScriptDefinition CommitUpload = new("Commit upload", """
        param([string] $Path, [string] $Temporary)
        $ErrorActionPreference = 'Stop'
        $destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
        $temporaryPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Temporary)
        if ([System.IO.File]::Exists($destination)) {
            [System.IO.File]::Replace($temporaryPath, $destination, [NullString]::Value)
        }
        else {
            [System.IO.File]::Move($temporaryPath, $destination)
        }
        """, showsOutput: false);

    internal static readonly PowerShellScriptDefinition RemoveUpload = new("Remove upload staging file", """
        param([string] $Temporary)
        $ErrorActionPreference = 'Stop'
        $temporaryPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Temporary)
        [System.IO.File]::Delete($temporaryPath)
        """, showsOutput: false);

    internal static readonly PowerShellScriptDefinition Edit = new("Edit file", """
        param([string] $Path, [string] $OldText, [string] $NewText)
        $ErrorActionPreference = 'Stop'
        $file = Get-Item -LiteralPath $Path -Force
        if ($file -isnot [System.IO.FileInfo] -or ($file.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            throw 'The target must be a regular file, not a symbolic link or reparse point.'
        }
        $stream = [System.IO.File]::Open($file.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::Read -bor [System.IO.FileShare]::Delete))
        $temporary = $file.FullName + '.yacman-' + [Guid]::NewGuid().ToString('N') + '.tmp'
        $created = $false
        try {
            $bytes = [byte[]]::new(1048577)
            $length = 0
            while ($length -lt $bytes.Length) {
                $read = $stream.Read($bytes, $length, $bytes.Length - $length)
                if ($read -eq 0) { break }
                $length += $read
            }
            if ($length -gt 1048576) { throw 'The file exceeds the 1048576-byte edit limit.' }
            $prefix = 0
            if ($length -ge 4 -and $bytes[0] -eq 255 -and $bytes[1] -eq 254 -and $bytes[2] -eq 0 -and $bytes[3] -eq 0) {
                $encoding = [System.Text.UTF32Encoding]::new($false, $true, $true); $prefix = 4
            }
            elseif ($length -ge 4 -and $bytes[0] -eq 0 -and $bytes[1] -eq 0 -and $bytes[2] -eq 254 -and $bytes[3] -eq 255) {
                $encoding = [System.Text.UTF32Encoding]::new($true, $true, $true); $prefix = 4
            }
            elseif ($length -ge 2 -and $bytes[0] -eq 255 -and $bytes[1] -eq 254) {
                $encoding = [System.Text.UnicodeEncoding]::new($false, $true, $true); $prefix = 2
            }
            elseif ($length -ge 2 -and $bytes[0] -eq 254 -and $bytes[1] -eq 255) {
                $encoding = [System.Text.UnicodeEncoding]::new($true, $true, $true); $prefix = 2
            }
            else {
                if ($length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) { $prefix = 3 }
                $encoding = [System.Text.UTF8Encoding]::new(($prefix -eq 3), $true)
            }
            $text = $encoding.GetString($bytes, $prefix, $length - $prefix)
            if ($text.Contains([char]0)) { throw 'The file contains NUL characters and cannot be edited as text.' }
            $index = $text.IndexOf($OldText, [StringComparison]::Ordinal)
            if ($index -lt 0) { throw 'The original text was not found. The file was not changed.' }
            if ($text.IndexOf($OldText, $index + 1, [StringComparison]::Ordinal) -ge 0) { throw 'The original text matches more than once. The file was not changed.' }
            $edited = $text.Substring(0, $index) + $NewText + $text.Substring($index + $OldText.Length)
            $data = $encoding.GetBytes($edited)
            if ($data.Length + $prefix -gt 1048576) { throw 'The edited file exceeds the 1048576-byte edit limit.' }
            $output = [System.IO.File]::Open($temporary, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
            $created = $true
            try {
                $output.Write($bytes, 0, $prefix)
                $output.Write($data, 0, $data.Length)
                $output.Flush()
            }
            finally { $output.Dispose() }
            $current = Get-Item -LiteralPath $Path -Force
            if ($current -isnot [System.IO.FileInfo] -or ($current.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { throw 'The target changed during editing.' }
            $check = [System.IO.File]::Open($current.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::Read -bor [System.IO.FileShare]::Delete))
            $hash = [System.Security.Cryptography.SHA256]::Create()
            try {
                $originalHash = $hash.ComputeHash($bytes, 0, $length)
                $currentHash = $hash.ComputeHash($check)
                if ([Convert]::ToBase64String($originalHash) -cne [Convert]::ToBase64String($currentHash)) { throw 'The file changed during editing; no replacement was made.' }
            }
            finally { $hash.Dispose(); $check.Dispose() }
            [System.IO.File]::Replace($temporary, $file.FullName, [NullString]::Value)
            $created = $false
            [int] ($data.Length + $prefix)
        }
        finally {
            $stream.Dispose()
            if ($created) { [System.IO.File]::Delete($temporary) }
        }
        """, showsOutput: true);

    internal static readonly PowerShellScriptDefinition Read = new("Read file", """
        param([string] $Path, [int] $StartLine, [int] $Limit, [bool] $ProbeLast = $false)
        $ErrorActionPreference = 'Stop'
        $file = Get-Item -LiteralPath $Path -Force
        if ($file -isnot [System.IO.FileInfo]) { throw 'The specified path is not a filesystem file.' }
        $stream = [System.IO.File]::Open($file.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
        $reader = $null
        try {
            $reader = [System.IO.StreamReader]::new($stream, [System.Text.UTF8Encoding]::new($false, $true), $true)
            $number = 1
            $returned = 0
            $scanned = 0
            $characters = 0
            $text = [System.Text.StringBuilder]::new()
            $hasCharacters = $false
            while ($true) {
                $value = $reader.Read()
                if ($value -ge 0) {
                    $scanned++
                    if ($scanned -gt 8388608) { throw 'File read exceeded the 8388608-character scan limit.' }
                    if ($ProbeLast -and $number -ge $StartLine -and $returned -eq $Limit - 1) {
                        [pscustomobject]@{ LineNumber = $number }
                        break
                    }
                }
                if ($value -lt 0 -or $value -eq 10 -or $value -eq 13) {
                    $ending = ''
                    if ($value -eq 10) { $ending = "`n" }
                    if ($value -eq 13) {
                        $ending = "`r"
                        if ($reader.Peek() -eq 10) {
                            [void] $reader.Read()
                            $scanned++
                            if ($scanned -gt 8388608) { throw 'File read exceeded the 8388608-character scan limit.' }
                            $ending = "`r`n"
                        }
                    }
                    if ($value -ge 0 -or $hasCharacters) {
                        if ($number -ge $StartLine) {
                            $characters += $ending.Length
                            if ($characters -gt 1048576) { throw 'File read exceeded the 1048576-character response limit; request a smaller range.' }
                            [pscustomobject]@{ LineNumber = $number; Text = $text.ToString(); LineEnding = $ending; Truncated = $false }
                            $returned++
                            if ($returned -ge $Limit) { break }
                        }
                        $number++
                        [void] $text.Clear()
                        $hasCharacters = $false
                    }
                    if ($value -lt 0) { break }
                    continue
                }
                $hasCharacters = $true
                if ($number -ge $StartLine) {
                    $characters++
                    if ($characters -gt 1048576) { throw 'File read exceeded the 1048576-character response limit; request a smaller range.' }
                    [void] $text.Append([char] $value)
                }
            }
        }
        finally {
            if ($null -ne $reader) { $reader.Dispose() }
            $stream.Dispose()
        }
        """, showsOutput: true);
}
