[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

if ($env:OS -ne 'Windows_NT') {
	throw 'Building the MSI requires Windows.'
}

$repositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$publishedExe = Join-Path $repositoryRoot 'artifacts\publish\win-x64\YACMan.exe'
$licenseFile = Join-Path $repositoryRoot 'LICENSE'
$project = Join-Path $PSScriptRoot 'YACMan.wixproj'
$outputDirectory = Join-Path $repositoryRoot 'artifacts\installers\msi\win-x64'

if (-not (Test-Path -LiteralPath $publishedExe -PathType Leaf)) {
	throw "Published application not found: $publishedExe. Run scripts\publish.ps1 before building the MSI."
}

$fileVersion = (Get-Item -LiteralPath $publishedExe).VersionInfo
if ($fileVersion.FileMajorPart -gt 255 -or $fileVersion.FileMinorPart -gt 255 -or
	$fileVersion.FileBuildPart -gt 65535 -or $fileVersion.FilePrivatePart -ne 0 -or
	[string]::IsNullOrWhiteSpace($fileVersion.FileVersion)) {
	throw 'The published executable must have a Windows Installer version in the form major.minor.build.0 (maximum 255.255.65535.0).'
}
$Version = '{0}.{1}.{2}' -f $fileVersion.FileMajorPart, $fileVersion.FileMinorPart, $fileVersion.FileBuildPart

New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$stagingDirectory = Join-Path $outputDirectory ('.staging-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stagingDirectory | Out-Null

try {
	$licenseText = Get-Content -LiteralPath $licenseFile -Raw
	if ($licenseText -match '[^\x00-\x7F]') {
		throw 'The installer license contains non-ASCII text that cannot be represented by the RTF generator.'
	}
	$licenseRtf = Join-Path $stagingDirectory 'License.rtf'
	$escapedLicense = $licenseText.Replace('\', '\\').Replace('{', '\{').Replace('}', '\}').Replace("`r`n", "`n").Replace("`n", "\par`n")
	[IO.File]::WriteAllText($licenseRtf, ('{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs20 ' + $escapedLicense + '}'), [Text.Encoding]::ASCII)

	& dotnet build $project --configuration Release --output $stagingDirectory --no-incremental `
		"-p:YACManVersion=$Version" `
		"-p:PublishedExe=$publishedExe" `
		"-p:LicenseFile=$licenseFile" `
		"-p:LicenseRtf=$licenseRtf" `
		--nologo
	if ($LASTEXITCODE -ne 0) {
		throw "MSI build failed with exit code $LASTEXITCODE."
	}

	$msi = Join-Path $stagingDirectory 'YACMan.msi'
	if (-not (Test-Path -LiteralPath $msi -PathType Leaf)) {
		throw 'WiX did not produce YACMan.msi; the existing installer has not been replaced.'
	}

	$output = Join-Path $outputDirectory "YACMan-$Version-win-x64.msi"
	Copy-Item -LiteralPath $msi -Destination $output -Force
	Write-Host "Built MSI: $output"
}
finally {
	Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}
