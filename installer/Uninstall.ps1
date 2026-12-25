[CmdletBinding()]
param(
    [switch]$RemoveLogs
)

$ErrorActionPreference = 'Continue'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\SteamCompanion'
$exe = Join-Path $dest 'SteamCompanion.exe'
$ownedFlag = Join-Path $dest 'cef-marker-owned.flag'
$ownedMarker = $null
if (Test-Path -LiteralPath $ownedFlag) {
    $ownedMarker = (Get-Content -LiteralPath $ownedFlag -Raw -ErrorAction SilentlyContinue)
    if ($ownedMarker) { $ownedMarker = $ownedMarker.Trim() }
}

Get-Process -Name 'SteamCompanion' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $exe } |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 700

Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'SteamCompanion' -ErrorAction SilentlyContinue
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamCompanion' -Recurse -Force -ErrorAction SilentlyContinue

$shortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Steam 网页增强.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Steam 网页增强.lnk')
)
foreach ($shortcut in $shortcuts) {
    Remove-Item -LiteralPath $shortcut -Force -ErrorAction SilentlyContinue
}

$expectedPrograms = [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs'))
$resolvedDest = [System.IO.Path]::GetFullPath($dest)
if ($resolvedDest.StartsWith($expectedPrograms + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $dest)) {
    Remove-Item -LiteralPath $dest -Recurse -Force -ErrorAction SilentlyContinue
}

# Remove only the debug marker that this installation created.
if ($ownedMarker -and (Test-Path -LiteralPath $ownedMarker)) {
    $resolvedMarker = [System.IO.Path]::GetFullPath($ownedMarker)
    $markerName = Split-Path -Path $resolvedMarker -Leaf
    $markerParent = Split-Path -Path $resolvedMarker -Parent
    if ($markerName -eq '.cef-enable-remote-debugging' -and (Test-Path -LiteralPath (Join-Path $markerParent 'steam.exe'))) {
        Remove-Item -LiteralPath $resolvedMarker -Force -ErrorAction SilentlyContinue
        Write-Output '已移除本程序创建的 Steam 网页调试入口标记。'
    }
}

if ($RemoveLogs) {
    $logDir = Join-Path $env:LOCALAPPDATA 'SteamCompanion'
    if (Test-Path -LiteralPath $logDir) {
        Remove-Item -LiteralPath $logDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Output 'Steam 网页增强已卸载：已移除开机自启、快捷方式和程序目录。'
if (-not $RemoveLogs) {
    Write-Output '日志保留在 %LOCALAPPDATA%\SteamCompanion\Logs；彻底清理可加 -RemoveLogs。'
}
