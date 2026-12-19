$ErrorActionPreference = 'Stop'

$exe = 'release\executable\YACMan.exe'
$msi = "release\installer\YACMan-$env:INSTALLER_VERSION-win-x64.msi"
if (-not (Test-Path -LiteralPath $exe -PathType Leaf) -or -not (Test-Path -LiteralPath $msi -PathType Leaf)) {
	throw 'The expected executable or versioned MSI is missing.'
}
$actual = (Get-Item -LiteralPath $exe).VersionInfo
$fileVersion = '{0}.{1}.{2}.{3}' -f $actual.FileMajorPart, $actual.FileMinorPart, $actual.FileBuildPart, $actual.FilePrivatePart
if ($fileVersion -ne "$env:INSTALLER_VERSION.0") {
	throw "Executable file version $fileVersion does not match $env:INSTALLER_VERSION.0."
}
if ($actual.ProductVersion -cne $env:RELEASE_VERSION -and -not $actual.ProductVersion.StartsWith("$env:RELEASE_VERSION+", [StringComparison]::Ordinal)) {
	throw "Executable product version $($actual.ProductVersion) does not match $env:RELEASE_VERSION."
}
$arguments = @($env:RELEASE_TAG, $exe, $msi, '--repo', $env:GITHUB_REPOSITORY, '--verify-tag', '--draft', '--title', $env:RELEASE_TAG)
$notesFile = ".github\release-notes\$env:RELEASE_TAG.md"
if (Test-Path -LiteralPath $notesFile -PathType Leaf) {
	$arguments += @('--notes-file', $notesFile)
}
else {
	$arguments += '--generate-notes'
}
gh release create @arguments
if ($LASTEXITCODE -ne 0) {
	throw 'Could not create the draft release and upload its assets.'
}
