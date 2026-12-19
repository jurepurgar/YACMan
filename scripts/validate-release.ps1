$ErrorActionPreference = 'Stop'

[xml]$project = Get-Content .\src\YACMan.App\YACMan.App.csproj -Raw
$versions = @($project.SelectNodes('/Project/PropertyGroup/Version'))
$fileVersions = @($project.SelectNodes('/Project/PropertyGroup/FileVersion'))
if ($versions.Count -ne 1 -or $fileVersions.Count -ne 1) {
	throw 'The application project must define exactly one Version and FileVersion element.'
}
$version = $versions[0].InnerText.Trim()
$fileVersion = $fileVersions[0].InnerText.Trim()
$response = gh api --paginate --slurp "repos/$env:GITHUB_REPOSITORY/releases?per_page=100"
if ($LASTEXITCODE -ne 0) {
	throw 'Could not retrieve existing releases from GitHub.'
}
$pages = $response | ConvertFrom-Json
$previousTags = @()
$previousInstallerVersions = @()
foreach ($page in $pages) {
	foreach ($release in $page) {
		if ([string]::IsNullOrWhiteSpace($release.tag_name)) {
			throw 'An existing release has no tag name.'
		}
		$installers = @($release.assets | Where-Object { $_.name -cmatch '^YACMan-(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-win-x64\.msi$' })
		if ($installers.Count -ne 1) {
			throw "Release $($release.tag_name) must have exactly one versioned MSI asset; resolve incomplete drafts before releasing."
		}
		$previousTags += $release.tag_name
		$previousInstallerVersions += $installers[0].name.Substring(7, $installers[0].name.Length - 19)
	}
}
& "$PSScriptRoot\check-release-version.ps1" -Tag $env:RELEASE_TAG -Version $version -FileVersion $fileVersion -PreviousReleaseTags $previousTags -PreviousInstallerVersions $previousInstallerVersions
"version=$version" >> $env:GITHUB_OUTPUT
"installer_version=$($fileVersion.Substring(0, $fileVersion.Length - 2))" >> $env:GITHUB_OUTPUT
