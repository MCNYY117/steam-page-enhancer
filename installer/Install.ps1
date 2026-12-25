[CmdletBinding()]
param(
    [string]$SourceDir = '',
    [switch]$StartHidden
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'SteamCompanion.exe')) {
        $SourceDir = $PSScriptRoot
    }
    else {
        $SourceDir = Join-Path $PSScriptRoot '..\dist\SteamCompanion'
    }
}

$appName = 'SteamCompanion'
$displayName = 'Steam 网页增强'
$version = '2.1.0'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\SteamCompanion'
$exe = Join-Path $dest 'SteamCompanion.exe'
$resolvedSource = [System.IO.Path]::GetFullPath($SourceDir)
$resolvedDest = [System.IO.Path]::GetFullPath($dest)
$sourceExe = Join-Path $resolvedSource 'SteamCompanion.exe'

if (-not (Test-Path -LiteralPath $sourceExe)) {
    throw "找不到发布文件：$sourceExe。请先运行 scripts\publish.ps1。"
}

$expectedPrograms = [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs'))
if (-not $resolvedDest.StartsWith($expectedPrograms + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "安装目录不符合预期：$dest"
}

Get-Process -Name $appName -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $exe } |
    Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 700

New-Item -ItemType Directory -Force -Path $dest | Out-Null
if ($resolvedSource -ne $resolvedDest) {
    Get-ChildItem -LiteralPath $resolvedSource -File |
        Where-Object { $_.Extension -ne '.cmd' } |
        Copy-Item -Destination $dest -Force
    $sourceDocs = Join-Path $resolvedSource 'docs'
    if (Test-Path -LiteralPath $sourceDocs) {
        Copy-Item -LiteralPath $sourceDocs -Destination $dest -Recurse -Force
    }
}

# Enable Steam's built-in CEF debugging endpoint. It only listens on loopback.
$steamDir = $null
try {
    $steamPath = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Valve\Steam' -ErrorAction Stop).SteamPath
    if ($steamPath) {
        $candidate = $steamPath.Replace('/', '\')
        if (Test-Path -LiteralPath (Join-Path $candidate 'steam.exe')) {
            $steamDir = $candidate
        }
    }
}
catch {
    # Fall through to standard installation paths.
}
if (-not $steamDir) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Steam'),
        (Join-Path $env:ProgramFiles 'Steam')
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path -LiteralPath (Join-Path $candidate 'steam.exe'))) {
            $steamDir = $candidate
            break
        }
    }
}
if (-not $steamDir) {
    throw '无法找到 Steam 安装目录，未能启用 Steam 网页调试入口。'
}

$markerPath = Join-Path $steamDir '.cef-enable-remote-debugging'
$ownedFlag = Join-Path $dest 'cef-marker-owned.flag'
$markerCreated = $false
if (-not (Test-Path -LiteralPath $markerPath)) {
    [System.IO.File]::WriteAllText($markerPath, '')
    [System.IO.File]::WriteAllText($ownedFlag, $markerPath, [System.Text.Encoding]::ASCII)
    $markerCreated = $true
}

# Per-user login auto-start.
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (-not (Test-Path -LiteralPath $runKey)) {
    New-Item -Path $runKey -Force | Out-Null
}
Set-ItemProperty -LiteralPath $runKey -Name $appName -Value ('"{0}" --autostart' -f $exe) -Type String

# Add/Remove Programs (current user).
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appName"
New-Item -Path $uninstallKey -Force | Out-Null
Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayName' -Value $displayName
Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayVersion' -Value $version
Set-ItemProperty -LiteralPath $uninstallKey -Name 'Publisher' -Value '独立本地工具'
Set-ItemProperty -LiteralPath $uninstallKey -Name 'InstallLocation' -Value $dest
Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayIcon' -Value "$exe,0"
Set-ItemProperty -LiteralPath $uninstallKey -Name 'UninstallString' -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "{0}"' -f (Join-Path $dest 'Uninstall.ps1'))
Set-ItemProperty -LiteralPath $uninstallKey -Name 'NoModify' -Value 1 -Type DWord
Set-ItemProperty -LiteralPath $uninstallKey -Name 'NoRepair' -Value 1 -Type DWord

$shell = New-Object -ComObject WScript.Shell
$shortcutPaths = @(
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Steam 网页增强.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Steam 网页增强.lnk')
)
foreach ($shortcutPath in $shortcutPaths) {
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $dest
    $shortcut.IconLocation = "$exe,0"
    $shortcut.Description = 'Steam 网页增强：在 Steam 内置浏览器里修复工坊大图并显示历史最低价'
    $shortcut.Save()
}

if ($StartHidden -and -not (Get-Process -Name $appName -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
    Start-Process -FilePath $exe -ArgumentList '--autostart' -WorkingDirectory $dest
}

Write-Output '安装完成。'
Write-Output "程序：$exe"
Write-Output "开机自启：HKCU\Software\Microsoft\Windows\CurrentVersion\Run\$appName = `"$exe`" --autostart"
Write-Output "Steam 调试入口：$markerPath"
if ($markerCreated) {
    Write-Output '已创建 Steam 调试入口。若 Steam 当前正在运行，请打开程序控制面板并点击“重启 Steam”。'
}
elseif (Test-Path -LiteralPath $ownedFlag) {
    Write-Output 'Steam 调试入口已存在，由本程序管理，卸载时会清理。'
}
else {
    Write-Output 'Steam 调试入口此前已存在，本程序未将其标记为自有文件，卸载时会保留。'
}
Write-Output "快捷方式：$($shortcutPaths -join '；')"
Write-Output '卸载：Windows“已安装的应用”中的 Steam 网页增强，或运行安装目录中的 Uninstall.ps1。'
