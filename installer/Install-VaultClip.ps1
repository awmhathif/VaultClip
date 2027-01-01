param(
    [switch]$CreateDesktopShortcut,
    [switch]$NoAutoStart,
    [switch]$NoLaunch,
    [switch]$StartMinimized
)

$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$SourceDir = Join-Path $RepoRoot "src\VaultClip\bin\Release\net10.0-windows"
$PublishDir = Join-Path $RepoRoot "publish\self-contained-win-x64"
$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\VaultClip"
$VaultDir = Join-Path $env:LOCALAPPDATA "VaultClip"
$AppExe = Join-Path $InstallDir "VaultClip.exe"

Write-Host "=== VaultClip Installer v1.1.1 ===" -ForegroundColor Cyan

# Use published output if available, otherwise fall back to Release build output
$PayloadSource = if (Test-Path (Join-Path $PublishDir "VaultClip.exe")) { $PublishDir } else { $SourceDir }
if (-not (Test-Path (Join-Path $PayloadSource "VaultClip.exe"))) {
    throw "VaultClip.exe not found in $PayloadSource. Build the Release project first."
}

# Stop existing VaultClip instance cleanly
$running = Get-Process -Name "VaultClip" -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running VaultClip instance..." -ForegroundColor Yellow
    try {
        Start-Process -FilePath $AppExe -ArgumentList "--quit" -ErrorAction SilentlyContinue | Out-Null
        Start-Sleep -Milliseconds 600
    } catch {}
    Get-Process -Name "VaultClip" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}

# Create installation & encrypted vault directories automatically
Write-Host "Installing binaries to: $InstallDir"
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
New-Item -ItemType Directory -Force -Path $VaultDir, (Join-Path $VaultDir "data"), (Join-Path $VaultDir "blobs"), (Join-Path $VaultDir "thumbs"), (Join-Path $VaultDir "logs") | Out-Null

# Copy application files
Copy-Item -Path (Join-Path $PayloadSource "*") -Destination $InstallDir -Recurse -Force
if (Test-Path (Join-Path $ScriptDir "icon.ico")) {
    Copy-Item -Path (Join-Path $ScriptDir "icon.ico") -Destination (Join-Path $InstallDir "icon.ico") -Force
}
Copy-Item -Path (Join-Path $ScriptDir "Uninstall-VaultClip.ps1") -Destination (Join-Path $InstallDir "Uninstall-VaultClip.ps1") -Force

# Calculate installed size (KB)
$totalBytes = (Get-ChildItem -Path $InstallDir -Recurse -File | Measure-Object -Property Length -Sum).Sum
$sizeKb = [int][Math]::Ceiling($totalBytes / 1024.0)

# Create Start Menu shortcut
$WshShell = New-Object -ComObject WScript.Shell
$StartMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$StartMenuLink = Join-Path $StartMenuDir "VaultClip.lnk"
$sc = $WshShell.CreateShortcut($StartMenuLink)
$sc.TargetPath = $AppExe
$sc.Arguments = "--full"
$sc.WorkingDirectory = $InstallDir
$sc.IconLocation = "$(Join-Path $InstallDir 'icon.ico'),0"
$sc.Description = "VaultClip — Encrypted Clipboard Manager (Win+V)"
$sc.Save()
Write-Host "Created Start Menu shortcut."

if ($CreateDesktopShortcut) {
    $DesktopLink = Join-Path ([Environment]::GetFolderPath("Desktop")) "VaultClip.lnk"
    $dsc = $WshShell.CreateShortcut($DesktopLink)
    $dsc.TargetPath = $AppExe
    $dsc.Arguments = "--full"
    $dsc.WorkingDirectory = $InstallDir
    $dsc.IconLocation = "$(Join-Path $InstallDir 'icon.ico'),0"
    $dsc.Description = "VaultClip — Encrypted Clipboard Manager (Win+V)"
    $dsc.Save()
    Write-Host "Created Desktop shortcut."
}

# Register in Windows Settings -> Apps -> Installed Apps (HKCU, no admin needed)
$UninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\VaultClip"
New-Item -Path $UninstallKey -Force | Out-Null
Set-ItemProperty -Path $UninstallKey -Name "DisplayName" -Value "VaultClip"
Set-ItemProperty -Path $UninstallKey -Name "DisplayVersion" -Value "1.1.1"
Set-ItemProperty -Path $UninstallKey -Name "Publisher" -Value "VaultClip"
Set-ItemProperty -Path $UninstallKey -Name "DisplayIcon" -Value (Join-Path $InstallDir "icon.ico")
Set-ItemProperty -Path $UninstallKey -Name "InstallLocation" -Value $InstallDir
Set-ItemProperty -Path $UninstallKey -Name "InstallDate" -Value (Get-Date -Format "yyyyMMdd")
Set-ItemProperty -Path $UninstallKey -Name "EstimatedSize" -Value $sizeKb -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "NoModify" -Value 1 -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "NoRepair" -Value 1 -Type DWord
Set-ItemProperty -Path $UninstallKey -Name "UninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $InstallDir 'Uninstall-VaultClip.ps1')`""
Set-ItemProperty -Path $UninstallKey -Name "QuietUninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $InstallDir 'Uninstall-VaultClip.ps1')`" -Quiet"
Write-Host "Registered in Windows Installed Apps."

# Register auto-start with Windows
$RunKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (-not $NoAutoStart) {
    Set-ItemProperty -Path $RunKey -Name "VaultClip" -Value "`"$AppExe`" --minimized"
    Write-Host "Enabled automatic startup with Windows."
} else {
    Remove-ItemProperty -Path $RunKey -Name "VaultClip" -ErrorAction SilentlyContinue
}

# Launch VaultClip
if (-not $NoLaunch) {
    $launchArgs = if ($StartMinimized) { "--minimized" } else { "" }
    if ($launchArgs) {
        Start-Process -FilePath $AppExe -ArgumentList $launchArgs -WorkingDirectory $InstallDir
    } else {
        Start-Process -FilePath $AppExe -WorkingDirectory $InstallDir
    }
    Write-Host "VaultClip launched! Press Win+V anytime." -ForegroundColor Green
}

Write-Host ""
Write-Host "Install complete!" -ForegroundColor Green
Write-Host "  App Folder  : $InstallDir ($sizeKb KB)"
Write-Host "  Vault Folder: $VaultDir (AES-256-GCM encrypted)"
