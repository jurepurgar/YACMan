[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

if ($env:OS -ne 'Windows_NT') {
	throw 'Building the MSIX requires Windows and Visual Studio MSBuild.'
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repositoryRoot 'installers\msix\YACMan.Msix.wapproj'
$appProject = Join-Path $repositoryRoot 'src\YACMan.App\YACMan.App.csproj'
$manifest = Join-Path $repositoryRoot 'installers\msix\Package.appxmanifest'
$outputDirectory = Join-Path $repositoryRoot 'artifacts\installers\msix\win-x64'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'

[xml]$app = Get-Content -LiteralPath $appProject -Raw
$versions = @($app.SelectNodes('/Project/PropertyGroup/Version'))
if ($versions.Count -ne 1 -or $versions[0].InnerText -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
	throw 'The application project must define one three-part numeric version.'
}
$version = $versions[0].InnerText
[xml]$package = Get-Content -LiteralPath $manifest -Raw
if ($package.Package.Identity.Version -ne "$version.0") {
	throw "The MSIX manifest version must match the application version as $version.0."
}

if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
	throw 'Visual Studio Installer was not found. Install Visual Studio or Visual Studio Build Tools with MSBuild and MSIX Packaging Tools.'
}
$msbuild = @(& $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe')
if ($LASTEXITCODE -ne 0 -or $msbuild.Count -ne 1 -or -not (Test-Path -LiteralPath $msbuild[0] -PathType Leaf)) {
	throw 'Visual Studio MSBuild was not found. Install Visual Studio or Visual Studio Build Tools with MSBuild and MSIX Packaging Tools.'
}

New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$stagingDirectory = Join-Path $outputDirectory ('.staging-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stagingDirectory | Out-Null

try {
	& $msbuild[0] $project /restore /nologo `
		/property:Configuration=Release `
		/property:Platform=x64 `
		/property:RuntimeIdentifier=win-x64 `
		/property:SelfContained=true `
		/property:PublishSingleFile=false `
		/property:GenerateAppxPackageOnBuild=true `
		/property:UapAppxPackageBuildMode=SideloadOnly `
		"/property:AppxPackageDir=$stagingDirectory\."
	if ($LASTEXITCODE -ne 0) {
		throw "MSIX build failed with MSBuild exit code $LASTEXITCODE."
	}

	$packages = @(Get-ChildItem -LiteralPath $stagingDirectory -Filter '*.msix' -File -Recurse)
	if ($packages.Count -ne 1) {
		throw 'MSIX build did not produce exactly one package; the existing artifact has not been replaced.'
	}

	$output = Join-Path $outputDirectory "YACMan-$version-win-x64-unsigned.msix"
	Copy-Item -LiteralPath $packages[0].FullName -Destination $output -Force
	Write-Host "Built unsigned MSIX: $output"
	Write-Warning 'This package cannot be installed normally until it is signed with a certificate trusted by the target device.'
}
finally {
	Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}
