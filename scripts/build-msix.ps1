[CmdletBinding()]
param(
	[switch]$Store
)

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
$fileVersions = @($app.SelectNodes('/Project/PropertyGroup/FileVersion'))
if ($versions.Count -ne 1 -or $fileVersions.Count -ne 1) {
	throw 'The application project must define exactly one Version and FileVersion element.'
}
$version = $versions[0].InnerText.Trim()
$fileVersion = $fileVersions[0].InnerText.Trim()
& "$PSScriptRoot\check-release-version.ps1" -Tag "v$version" -Version $version -FileVersion $fileVersion
[xml]$package = Get-Content -LiteralPath $manifest -Raw
if ($package.Package.Identity.Version -ne $fileVersion) {
	throw "The MSIX manifest version must match the application file version $fileVersion."
}

if ($Store) {
	$associationPath = Join-Path $repositoryRoot 'installers\msix\Package.StoreAssociation.xml'
	if (-not (Test-Path -LiteralPath $associationPath -PathType Leaf)) {
		throw 'Store association not found. Associate the packaging project with the reserved app in Partner Center first.'
	}
	[xml]$association = Get-Content -LiteralPath $associationPath -Raw
	if ($package.Package.Identity.Name -ne $association.StoreAssociation.ProductReservedInfo.MainPackageIdentityName -or
		$package.Package.Identity.Publisher -ne $association.StoreAssociation.Publisher -or
		$package.Package.Properties.PublisherDisplayName -ne $association.StoreAssociation.PublisherDisplayName) {
		throw 'The MSIX manifest identity does not match the Store association. Check the reserved app identity in Partner Center.'
	}
	$buildMode = 'StoreUpload'
	$filter = '*.msixupload'
	$outputName = "YACMan-$version-win-x64.msixupload"
}
else {
	$buildMode = 'SideloadOnly'
	$filter = '*.msix'
	$outputName = "YACMan-$version-win-x64-unsigned.msix"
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
		/property:AppxPackageSigningEnabled=false `
		/property:AppxBundle=Never `
		"/property:UapAppxPackageBuildMode=$buildMode" `
		"/property:AppxPackageDir=$stagingDirectory\."
	if ($LASTEXITCODE -ne 0) {
		throw "MSIX build failed with MSBuild exit code $LASTEXITCODE."
	}

	$packages = @(Get-ChildItem -LiteralPath $stagingDirectory -Filter $filter -File -Recurse)
	if ($packages.Count -ne 1) {
		throw "MSIX build did not produce exactly one $filter file; the existing artifact has not been replaced."
	}

	$output = Join-Path $outputDirectory $outputName
	Copy-Item -LiteralPath $packages[0].FullName -Destination $output -Force
	if ($Store) {
		Write-Host "Built Microsoft Store upload package: $output"
	}
	else {
		Write-Host "Built unsigned MSIX: $output"
		Write-Warning 'This package cannot be installed normally until it is signed with a certificate trusted by the target device.'
	}
}
finally {
	Remove-Item -LiteralPath $stagingDirectory -Recurse -Force
}
