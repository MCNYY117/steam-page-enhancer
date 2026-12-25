[CmdletBinding()]
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\SteamCompanion\SteamCompanion.csproj'
$distRoot = Join-Path $root 'dist'
$dist = Join-Path $distRoot 'SteamCompanion'

if (-not (Test-Path -LiteralPath $project)) {
    throw "Project not found: $project"
}

$resolvedDistRoot = [System.IO.Path]::GetFullPath($distRoot)
$resolvedDist = [System.IO.Path]::GetFullPath($dist)
if (-not $resolvedDist.StartsWith($resolvedDistRoot + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to use an unexpected dist path: $resolvedDist"
}

if (Test-Path -LiteralPath $dist) {
    Remove-Item -LiteralPath $dist -Recurse -Force
}

dotnet publish $project -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -o $dist
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

foreach ($file in @('README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'CHANGELOG.md')) {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination (Join-Path $dist $file) -Force
}
foreach ($installerFile in @('Install.ps1', 'Uninstall.ps1', 'Install.cmd', 'Uninstall.cmd')) {
    Copy-Item -LiteralPath (Join-Path $root 'installer' $installerFile) -Destination (Join-Path $dist $installerFile) -Force
}
$docs = Join-Path $root 'docs'
if (Test-Path -LiteralPath $docs) {
    Copy-Item -LiteralPath $docs -Destination $dist -Recurse -Force
}
Get-ChildItem -LiteralPath $dist -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force

$zip = Join-Path $distRoot 'SteamCompanion-win-x64.zip'
if (Test-Path -LiteralPath $zip) {
    Remove-Item -LiteralPath $zip -Force
}
Compress-Archive -Path (Join-Path $dist '*') -DestinationPath $zip -CompressionLevel Optimal

Write-Output "Published: $dist"
Write-Output "Archive:   $zip"
Get-ChildItem -LiteralPath $dist | Select-Object Name, Length
