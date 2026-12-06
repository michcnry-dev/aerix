# Builds the AERIX release: a self-contained single-file AERIX.exe in dist\AERIX,
# then the installer in dist\installer (needs Inno Setup 6).
# Usage (from the project folder):  powershell -ExecutionPolicy Bypass -File installer\build.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

# Close a running AERIX and wait until Windows releases its exe before replacing it.
$running = Get-Process AERIX -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force
    $running | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}
if (Test-Path dist\AERIX) { Remove-Item dist\AERIX -Recurse -Force }

Write-Host 'Publishing AERIX.exe...'
dotnet publish src\Aerix.App\Aerix.App.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist\AERIX -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Warning 'Inno Setup 6 was not found, so only dist\AERIX\AERIX.exe was built. Install it with: winget install JRSoftware.InnoSetup'
    return
}

Write-Host 'Building the installer...'
& $iscc /Q installer\aerix.iss
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
Get-ChildItem dist\installer\*.exe | ForEach-Object { Write-Host "Done: $($_.FullName)" }
