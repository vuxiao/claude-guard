<#
.SYNOPSIS
    One-click zero-dependency build script for Claude Guard (WPF / .NET Framework 4.8).
    No Visual Studio or external SDK required — compiles directly via Windows built-in csc.exe.
#>
param(
    [switch]$ForceStop
)
$ErrorActionPreference = 'Stop'

$rootDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir    = Join-Path $rootDir 'src-wpf'
$assetsDir = Join-Path $rootDir 'assets'
$outExe    = Join-Path $rootDir 'ClaudeSwitcher.exe'
$icoPath   = Join-Path $assetsDir 'app-icon.ico'

$csc    = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

if (-not (Test-Path $csc)) {
    throw "Could not find .NET Framework 4.8 compiler at $csc"
}

$running = Get-Process -Name 'ClaudeSwitcher' -ErrorAction SilentlyContinue
if ($running) {
    if ($ForceStop) {
        Write-Host "Stopping running ClaudeSwitcher instance (-ForceStop)..." -ForegroundColor Yellow
        $running | Stop-Process -Force -ErrorAction Stop
        Start-Sleep -Milliseconds 350
    } else {
        throw "ClaudeSwitcher.exe is currently running. Please quit it cleanly from the system tray before building (or pass -ForceStop)."
    }
}

$csFiles = Get-ChildItem -Path $srcDir -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }

$compileArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/debug:pdbonly',
    '/warn:4',
    '/codepage:65001',
    "/out:$outExe",
    "/win32icon:$icoPath",
    "/win32manifest:$srcDir\app.manifest",
    "/resource:$srcDir\Theme.xaml,Theme.xaml",
    "/resource:$assetsDir\app-icon.png,app-icon.png",
    "/resource:$assetsDir\hero-bg.jpg,hero-bg.jpg",
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Net.Http.dll',
    '/reference:System.Security.dll',
    '/reference:System.IO.Compression.dll',
    '/reference:System.IO.Compression.FileSystem.dll',
    '/reference:System.Web.Extensions.dll',
    '/reference:System.Xaml.dll',
    "/reference:$wpfDir\WindowsBase.dll",
    "/reference:$wpfDir\PresentationCore.dll",
    "/reference:$wpfDir\PresentationFramework.dll"
) + $csFiles

Write-Host "Building Claude Guard..." -ForegroundColor Cyan
& $csc @compileArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $outExe" -ForegroundColor Green
