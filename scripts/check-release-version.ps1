[CmdletBinding()]
param(
	[Parameter(Mandatory)]
	[string]$Tag,
	[Parameter(Mandatory)]
	[string]$Version,
	[string[]]$PreviousReleaseTags = @()
)

$ErrorActionPreference = 'Stop'
$versionPattern = '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'

if ($Version -cnotmatch $versionPattern) {
	throw "Project version '$Version' must use three numeric components without leading zeros."
}

try {
	$currentVersion = [version]$Version
}
catch [System.Management.Automation.RuntimeException] {
	throw "Project version '$Version' is outside the supported numeric range."
}

if ($currentVersion.Major -gt 255 -or $currentVersion.Minor -gt 255 -or $currentVersion.Build -gt 65535) {
	throw "Project version '$Version' exceeds the Windows Installer limit of 255.255.65535."
}
if ($Tag -cne "v$Version") {
	throw "Release tag '$Tag' must match the project version as v$Version."
}

foreach ($previousTag in $PreviousReleaseTags) {
	if ($previousTag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
		throw "Existing release tag '$previousTag' is not in the expected vMAJOR.MINOR.PATCH format. Resolve it before releasing."
	}
	try {
		$previousVersion = [version]$previousTag.Substring(1)
	}
	catch [System.Management.Automation.RuntimeException] {
		throw "Existing release tag '$previousTag' is outside the supported numeric range."
	}
	if ($currentVersion -le $previousVersion) {
		throw "Version $Version must be greater than existing release $previousTag."
	}
}

Write-Host "Release version $Tag is valid and greater than all existing releases."
