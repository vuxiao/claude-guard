# tools/Build-Installer.ps1
# 一键生成自包含零依赖单文件安装程序 dist\installer\ClaudeGuard-Setup-4.0.0.exe
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $root "dist\publish"

Write-Host "[1/3] Running unit tests..." -ForegroundColor Cyan
dotnet test (Join-Path $root "ClaudeGuard.sln") -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

Write-Host "[2/3] Publishing self-contained win-x64 binaries..." -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish (Join-Path $root "src\ClaudeGuard.App\ClaudeGuard.App.csproj") -c Release -r win-x64 --self-contained true -p:Version=4.0.0 -p:DebugType=None -p:DebugSymbols=false -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "App publish failed." }
dotnet publish (Join-Path $root "src\ClaudeGuard.Elevator\ClaudeGuard.Elevator.csproj") -c Release -r win-x64 --self-contained true -p:Version=4.0.0 -p:DebugType=None -p:DebugSymbols=false -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "Elevator publish failed." }

Write-Host "[3/3] Compiling Inno Setup installer..." -ForegroundColor Cyan
$iscc = @(
    "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) { throw "ISCC.exe (Inno Setup) not found." }
& $iscc (Join-Path $root "installer\ClaudeGuard.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed." }

$outExe = Get-ChildItem (Join-Path $root "dist\installer\*.exe") | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$hash = (Get-FileHash $outExe.FullName -Algorithm SHA256).Hash
Write-Host "DONE: $($outExe.FullName) ($([Math]::Round($outExe.Length / 1MB, 2)) MB)" -ForegroundColor Green
Write-Host "SHA-256: $hash" -ForegroundColor Green
