$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$destination = Join-Path $root 'artifacts\website'
$assets = Join-Path $destination 'assets'
New-Item -ItemType Directory -Path $destination, $assets -Force | Out-Null

Copy-Item -LiteralPath (Join-Path $root 'website\index.html') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'website\features.html') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'website\about.html') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'website\download.html') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'website\changelog.html') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'website\style.css') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'website\releases.js') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'website\download.js') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $root 'src\YACMan.App\YACMan.ico') -Destination $assets -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\screenshots\main_win.png') -Destination $assets -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\screenshots\main_lx.png') -Destination $assets -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\screenshots\multiple-sessions.png') -Destination $assets -Force
Copy-Item -LiteralPath (Join-Path $root 'docs\screenshots\quick-connect.png') -Destination $assets -Force

Write-Host "Website prepared in $destination"
