[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

if ($env:OS -ne 'Windows_NT') {
	throw 'Publishing YACMan requires Windows and Visual Studio MSBuild.'
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repositoryRoot 'src\YACMan.App\YACMan.App.csproj'
$outputDirectory = Join-Path $repositoryRoot 'artifacts\publish\win-x64'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'

if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
	throw 'Visual Studio Installer was not found. Install Visual Studio or Visual Studio Build Tools with MSBuild and the .NET desktop build tools.'
}

$msbuild = @(& $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe')
if ($LASTEXITCODE -ne 0 -or $msbuild.Count -ne 1 -or -not (Test-Path -LiteralPath $msbuild[0] -PathType Leaf)) {
	throw 'Visual Studio MSBuild was not found. Install Visual Studio or Visual Studio Build Tools with MSBuild and the .NET desktop build tools.'
}

New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$stagingDirectory = Join-Path $outputDirectory ('.staging-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stagingDirectory | Out-Null

try {
	& $msbuild[0] $project /restore /target:Publish /nologo `
		/property:Configuration=Release `
		/property:RuntimeIdentifier=win-x64 `
		/property:SelfContained=true `
		/property:PublishSingleFile=true `
		/property:IncludeAllContentForSelfExtract=true `
		/property:PublishTrimmed=false `
		/property:PublishReadyToRun=false `
		/property:DebugType=embedded `
		"/property:PublishDir=$stagingDirectory\."
	if ($LASTEXITCODE -ne 0) {
		throw "Publish failed with MSBuild exit code $LASTEXITCODE."
	}

	$skiaSymbols = Join-Path $stagingDirectory 'libSkiaSharp.pdb'
	if (Test-Path -LiteralPath $skiaSymbols -PathType Leaf) {
		Remove-Item -LiteralPath $skiaSymbols -Force
	}
	$files = @(Get-ChildItem -LiteralPath $stagingDirectory -File -Recurse)
	if ($files.Count -ne 1 -or $files[0].Name -ne 'YACMan.exe' -or $files[0].DirectoryName -ne $stagingDirectory) {
		throw 'Publish did not produce exactly one YACMan.exe; the existing distribution has not been replaced.'
	}

	$output = Join-Path $outputDirectory 'YACMan.exe'
	Copy-Item -LiteralPath $files[0].FullName -Destination $output -Force
	Write-Host "Published self-contained application: $output"
}
finally {
	Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}
