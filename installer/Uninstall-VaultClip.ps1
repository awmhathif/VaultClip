param(
    [switch]$Quiet,
    [switch]$RemoveVaultData
)

$ErrorActionPreference = 'SilentlyContinue'

$InstallDir = Join-Path $env:LOCALAPPDATA "Programs\VaultClip"
$VaultDir = Join-Path $env:LOCALAPPDATA "VaultClip"
$AppExe = Join-Path $InstallDir "VaultClip.exe"

if (-not $Quiet) {
    Write-Host "=== VaultClip Uninstaller ===" -ForegroundColor Cyan
}

# Close running instance cleanly
if (Test-Path $AppExe) {
    Start-Process -FilePath $AppExe -ArgumentList "--quit" -ErrorAction SilentlyContinue | Out-Null
    Start-Sleep -Milliseconds 600
}
Get-Process -Name "VaultClip" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

# Restore Windows built-in Clipboard History setting if VaultClip had disabled it
$ConfigPath = Join-Path $VaultDir "config.json"
if (Test-Path $ConfigPath) {
    try {
        $cfg = Get-Content $ConfigPath -Raw | ConvertFrom-Json
        if ($null -ne $cfg.WasWindowsHistoryOriginallyEnabled) {
            $val = if ($cfg.WasWindowsHistoryOriginallyEnabled) { 1 } else { 0 }
            Set-ItemProperty -Path "HKCU:\Software\Microsoft\Clipboard" -Name "EnableClipboardHistory" -Value $val -Type DWord
        }
    } catch {}
}

# Remove startup & uninstall registry entries
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "VaultClip" -ErrorAction SilentlyContinue
Remove-Item -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\VaultClip" -Recurse -Force -ErrorAction SilentlyContinue

# Remove shortcuts
Remove-Item -Path (Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\VaultClip.lnk") -Force -ErrorAction SilentlyContinue
Remove-Item -Path (Join-Path ([Environment]::GetFolderPath("Desktop")) "VaultClip.lnk") -Force -ErrorAction SilentlyContinue

# Handle encrypted vault data
if ($RemoveVaultData) {
    if (Test-Path $VaultDir) { Remove-Item -Path $VaultDir -Recurse -Force -ErrorAction SilentlyContinue }
} elseif (-not $Quiet -and (Test-Path $VaultDir)) {
    Add-Type -AssemblyName PresentationFramework
    $ans = [System.Windows.MessageBox]::Show(
        "Remove your encrypted VaultClip history folder as well?`n`n$VaultDir`n`nChoose 'No' to keep your encrypted clips safely backed up.",
        "VaultClip Uninstaller",
        [System.Windows.MessageBoxButton]::YesNo,
        [System.Windows.MessageBoxImage]::Question
    )
    if ($ans -eq [System.Windows.MessageBoxResult]::Yes) {
        Remove-Item -Path $VaultDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Schedule removal of install folder (allows removing the script itself cleanly)
$cmd = "timeout /t 1 /nobreak >nul & rmdir /s /q `"$InstallDir`""
Start-Process -FilePath "cmd.exe" -ArgumentList "/c $cmd" -WindowStyle Hidden

if (-not $Quiet) {
    Write-Host "VaultClip has been uninstalled." -ForegroundColor Green
}
