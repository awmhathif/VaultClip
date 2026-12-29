@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-VaultClip.ps1" -CreateDesktopShortcut
pause
