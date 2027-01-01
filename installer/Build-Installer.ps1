param(
    [string]$DotnetExe = "",
    [string]$Version = "",
    [string]$IsccExe = "",
    [switch]$RequireInnoSetup
)

$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$CsprojPath = Join-Path $RepoRoot "src\VaultClip\VaultClip.csproj"
$OutDir = Join-Path $RepoRoot "dist"
$StageDir = Join-Path $RepoRoot "publish\self-contained-win-x64"
$IssPath = Join-Path $ScriptDir "VaultClip.iss"

if (-not $DotnetExe) {
    $localCandidate = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
    if (Test-Path $localCandidate) { $DotnetExe = $localCandidate } else { $DotnetExe = "dotnet" }
}

if (-not $Version) {
    [xml]$proj = Get-Content $CsprojPath
    $Version = $proj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $Version) { throw "Could not determine Version from $CsprojPath" }
}

# Locate Inno Setup compiler (ISCC.exe) if available
if (-not $IsccExe) {
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        $IsccExe = $cmd.Source
    } else {
        $candidates = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
            "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        )
        foreach ($c in $candidates) {
            if ($c -and (Test-Path $c)) { $IsccExe = $c; break }
        }
    }
}

Write-Host "=== Packaging VaultClip v$Version (self-contained .NET 10 LTS) ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }

# 1. Publish VaultClip self-contained for win-x64
& $DotnetExe publish $CsprojPath `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false `
    -p:DebugType=none -p:DebugSymbols=false `
    -o $StageDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

Copy-Item (Join-Path $ScriptDir "icon.ico") (Join-Path $StageDir "icon.ico") -Force

# 2. Build clean portable ZIP (no installer stub!)
$PortableZip = Join-Path $OutDir "VaultClip-v$Version-win-x64-portable.zip"
if (Test-Path $PortableZip) { Remove-Item $PortableZip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $PortableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$zipMb = [Math]::Round((Get-Item $PortableZip).Length / 1MB, 2)
Write-Host "Built portable zip: $PortableZip ($zipMb MB)" -ForegroundColor Green

# 3. Build standard Inno Setup installer (replaces custom self-extracting stub)
$Artifacts = @($PortableZip)
$SetupExe = Join-Path $OutDir "VaultClip-v$Version-Setup.exe"
if ($IsccExe -and (Test-Path $IsccExe)) {
    if (Test-Path $SetupExe) { Remove-Item $SetupExe -Force }
    Write-Host "Compiling Inno Setup installer with $IsccExe..." -ForegroundColor Cyan
    & $IsccExe "/DAppVersion=$Version" $IssPath
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }
    $exeMb = [Math]::Round((Get-Item $SetupExe).Length / 1MB, 2)
    Write-Host "Built Inno Setup installer: $SetupExe ($exeMb MB)" -ForegroundColor Green
    $Artifacts += $SetupExe
} else {
    if ($RequireInnoSetup) {
        throw "Inno Setup (ISCC.exe) not found. Install Inno Setup 6 (e.g. winget install JRSoftware.InnoSetup)."
    }
    Write-Warning "Inno Setup (ISCC.exe) not found locally — skipped Setup.exe. Install with: winget install JRSoftware.InnoSetup (or tag v$Version to build on GitHub Actions)."
}

# 4. Write SHA256SUMS.txt
$ChecksumFile = Join-Path $OutDir "SHA256SUMS.txt"
$lines = foreach ($file in ($Artifacts | Sort-Object)) {
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $file)"
}
$lines | Set-Content -Path $ChecksumFile -Encoding ASCII
Write-Host "Wrote checksums: $ChecksumFile" -ForegroundColor Green
$lines | ForEach-Object { Write-Host "  $_" }
