param(
    [string]$DotnetExe = ""
)

$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$OutDir = Join-Path $RepoRoot "dist"
$StageDir = Join-Path $RepoRoot "publish\self-contained-win-x64"
$PayloadZip = Join-Path $RepoRoot "publish\payload.zip"
$Csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$SetupStub = Join-Path $ScriptDir "SetupStub.cs"
$IconIco = Join-Path $ScriptDir "icon.ico"
$IconPng = Join-Path $RepoRoot "src\VaultClip\Assets\icon-256.png"

if (-not $DotnetExe) {
    $localCandidate = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
    if (Test-Path $localCandidate) { $DotnetExe = $localCandidate } else { $DotnetExe = "dotnet" }
}
if (-not (Test-Path $Csc)) {
    throw "Windows .NET Framework csc.exe not found at $Csc"
}

Write-Host "=== Building VaultClip Self-Contained Installer (.NET 10 LTS) ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
if (Test-Path $PayloadZip) { Remove-Item $PayloadZip -Force }

# 1. Publish VaultClip self-contained for win-x64 (.NET 10 LTS bundled!)
& $DotnetExe publish (Join-Path $RepoRoot "src\VaultClip\VaultClip.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -o $StageDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# 2. Copy icon.ico + build tiny native Uninstall.exe (no payload embedded!)
Copy-Item $IconIco (Join-Path $StageDir "icon.ico") -Force
$UninstallExe = Join-Path $StageDir "Uninstall.exe"
& $Csc /nologo /optimize+ /target:winexe /platform:anycpu `
    /out:$UninstallExe /win32icon:$IconIco `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    $SetupStub
if ($LASTEXITCODE -ne 0) { throw "Failed to compile Uninstall.exe" }

# 3. Compress entire self-contained app + Uninstall.exe optimally
Write-Host "Compressing self-contained payload..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $PayloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 4. Compile single standalone VaultClip-Setup.exe with payload embedded
$SetupExe = Join-Path $OutDir "VaultClip-Setup.exe"
if (Test-Path $SetupExe) { Remove-Item $SetupExe -Force }
& $Csc /nologo /optimize+ /target:winexe /platform:x64 `
    /out:$SetupExe /win32icon:$IconIco `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "/resource:$PayloadZip,VaultClip.Payload.zip" `
    "/resource:$IconPng,VaultClip.Icon.png" `
    $SetupStub
if ($LASTEXITCODE -ne 0) { throw "Failed to compile VaultClip-Setup.exe" }

$mb = [Math]::Round((Get-Item $SetupExe).Length / 1MB, 2)
Write-Host ""
Write-Host "Built standalone installer: $SetupExe ($mb MB)" -ForegroundColor Green
