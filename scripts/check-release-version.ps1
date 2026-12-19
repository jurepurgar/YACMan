[CmdletBinding()]
param(
	[Parameter(Mandatory)]
	[string]$Tag,
	[Parameter(Mandatory)]
	[string]$Version,
	[Parameter(Mandatory)]
	[string]$FileVersion,
	[string[]]$PreviousReleaseTags = @(),
	[string[]]$PreviousInstallerVersions = @()
)

$ErrorActionPreference = 'Stop'
$versionPattern = '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
$installerPattern = $versionPattern

function ConvertTo-ReleaseVersion([string]$Value) {
	if ($Value -cnotmatch $versionPattern) {
		throw "Release version '$Value' must be MAJOR.MINOR.PATCH without a prerelease suffix."
	}
	try {
		return [System.Management.Automation.SemanticVersion]::Parse($Value)
	}
	catch [System.Management.Automation.RuntimeException] {
		throw "Release version '$Value' is outside the supported numeric range."
	}
}

function ConvertTo-InstallerVersion([string]$Value) {
	if ($Value -cnotmatch $installerPattern) {
		throw "Installer version '$Value' must contain three numeric components."
	}
	try {
		$result = [version]$Value
	}
	catch [System.Management.Automation.RuntimeException] {
		throw "Installer version '$Value' is outside the supported numeric range."
	}
	if ($result.Major -gt 255 -or $result.Minor -gt 255 -or $result.Build -gt 65535) {
		throw "Installer version '$Value' exceeds 255.255.65535."
	}
	return $result
}

$currentVersion = ConvertTo-ReleaseVersion $Version
if ($Tag -cne "v$Version") {
	throw "Release tag '$Tag' must match the project version as v$Version."
}
if (-not $FileVersion.EndsWith('.0')) {
	throw "File version '$FileVersion' must end in .0."
}
$installerVersion = ConvertTo-InstallerVersion $FileVersion.Substring(0, $FileVersion.Length - 2)
if ($FileVersion -cne "$Version.0") {
	throw "File version '$FileVersion' must match release version '$Version' with a fourth component of zero."
}
if ($installerVersion.Major -eq 0) {
	throw 'The major version must be nonzero for Microsoft Store packages.'
}
if ($PreviousReleaseTags.Count -ne $PreviousInstallerVersions.Count) {
	throw 'Each existing release must have exactly one recorded installer version.'
}
for ($i = 0; $i -lt $PreviousReleaseTags.Count; $i++) {
	$previousTag = $PreviousReleaseTags[$i]
	if (-not $previousTag.StartsWith('v', [StringComparison]::Ordinal)) {
		throw "Existing release tag '$previousTag' must start with v."
	}
	$previousVersion = ConvertTo-ReleaseVersion $previousTag.Substring(1)
	if ($currentVersion.CompareTo($previousVersion) -le 0) {
		throw "Version $Version must be greater than existing release $previousTag."
	}
	$previousInstallerVersion = ConvertTo-InstallerVersion $PreviousInstallerVersions[$i]
	if ($installerVersion -le $previousInstallerVersion) {
		throw "Installer version $installerVersion must be greater than $previousInstallerVersion from $previousTag."
	}
}

Write-Host "Release version $Tag and installer version $installerVersion are valid."
