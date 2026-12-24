[CmdletBinding()]
param(
	[Parameter(Mandatory)]
	[string]$ProductId,
	[Parameter(Mandatory)]
	[string]$PackagePath
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ProductId)) {
	throw 'The Microsoft Store product ID is required.'
}
if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) {
	throw "The Microsoft Store upload package was not found: $PackagePath"
}

& msstore publish (Resolve-Path -LiteralPath $PackagePath).Path --appId $ProductId --uploadTimeout 600
if ($LASTEXITCODE -ne 0) {
	throw 'Microsoft Store package upload or submission failed. Inspect Partner Center before retrying.'
}
Write-Host 'The Microsoft Store update was submitted for certification. Check Partner Center for its status.'
