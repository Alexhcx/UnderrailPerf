param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Underrail",
    [switch]$CopyHdTextures
)
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcPlugin = Join-Path $Root "dist\BepInExPlugin\BepInEx\plugins\UnderrailPerf"

if (!(Test-Path (Join-Path $SrcPlugin "UnderrailPerf.BepInEx.dll"))) {
    throw "Build the project first with .\build.ps1"
}

$DestPlugin = Join-Path $GameDir "BepInEx\plugins\UnderrailPerf"
Write-Host "Deploying UnderrailPerf BepInEx 6 plugin (Flippy Switchy compatible) -> $DestPlugin" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $DestPlugin, (Join-Path $DestPlugin "Shaders"), (Join-Path $DestPlugin "Mods\Shaders"), (Join-Path $DestPlugin "Mods\Textures") | Out-Null

Copy-Item (Join-Path $SrcPlugin "UnderrailPerf.BepInEx.dll") $DestPlugin -Force
Copy-Item (Join-Path $SrcPlugin "UnderrailPerf.Core.dll") $DestPlugin -Force
Copy-Item (Join-Path $Root "dist\UnderrailPerf.TexTool.exe") $DestPlugin -Force
Copy-Item (Join-Path $SrcPlugin "Shaders\*") (Join-Path $DestPlugin "Shaders") -Force
Copy-Item (Join-Path $SrcPlugin "Mods\Shaders\*") (Join-Path $DestPlugin "Mods\Shaders") -Force

$DestIni = Join-Path $DestPlugin "UnderrailPerf.ini"
if (!(Test-Path $DestIni)) {
    Copy-Item (Join-Path $SrcPlugin "UnderrailPerf.ini") $DestIni
    Write-Host "  Created default UnderrailPerf.ini" -ForegroundColor Green
} else {
    Write-Host "  Preserved existing UnderrailPerf.ini" -ForegroundColor Yellow
}

if ($CopyHdTextures) {
    $srcTex = Join-Path $Root "dist\Mods\Textures"
    if (Test-Path $srcTex) {
        Write-Host "  Copying HD textures from dist\Mods\Textures..." -ForegroundColor Cyan
        Copy-Item (Join-Path $srcTex "*") (Join-Path $DestPlugin "Mods\Textures") -Recurse -Force
    }
}

Write-Host "`nDone! Launch Underrail via BepInEx.NET.Framework.Launcher.exe (works alongside FlippySwitchy & Softcore!)." -ForegroundColor Green
Write-Host "Tip: HD textures placed in either BepInEx\plugins\UnderrailPerf\Mods\Textures OR <GameDir>\Mods\Textures are loaded automatically!" -ForegroundColor DarkCyan
