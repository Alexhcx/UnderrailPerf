param(
    [string]$TargetRoot = "D:\SteamLibrary\steamapps\common\Underrail",
    [switch]$AlsoCopyToLifeOnRailsDist,
    [switch]$CopyHdTextures
)
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcMod = Join-Path $Root "dist\LifeOnRailsModule\UnderrailPerf"

if (!(Test-Path (Join-Path $SrcMod "UnderrailPerf.Module.dll"))) {
    throw "Build the project first with .\build.ps1"
}

function Deploy-Module($destRoot) {
    $modDest = Join-Path $destRoot "UnderrailMods\Modules\UnderrailPerf"
    Write-Host "Deploying UnderrailPerf Life on Rails module -> $modDest" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $modDest, (Join-Path $modDest "Shaders"), (Join-Path $modDest "Mods\Shaders"), (Join-Path $modDest "Mods\Textures") | Out-Null

    Copy-Item (Join-Path $SrcMod "UnderrailPerf.Module.dll") $modDest -Force
    Copy-Item (Join-Path $SrcMod "UnderrailPerf.Core.dll") $modDest -Force
    Copy-Item (Join-Path $SrcMod "Shaders\*") (Join-Path $modDest "Shaders") -Force
    Copy-Item (Join-Path $SrcMod "Mods\Shaders\*") (Join-Path $modDest "Mods\Shaders") -Force

    $destIni = Join-Path $modDest "UnderrailPerf.ini"
    if (!(Test-Path $destIni)) {
        Copy-Item (Join-Path $SrcMod "UnderrailPerf.ini") $destIni
        Write-Host "  Created default UnderrailPerf.ini" -ForegroundColor Green
    } else {
        Write-Host "  Preserved existing UnderrailPerf.ini" -ForegroundColor Yellow
    }

    if ($CopyHdTextures) {
        $srcTex = Join-Path $Root "dist\Mods\Textures"
        if (Test-Path $srcTex) {
            Write-Host "  Copying HD textures from dist\Mods\Textures..." -ForegroundColor Cyan
            Copy-Item (Join-Path $srcTex "*") (Join-Path $modDest "Mods\Textures") -Recurse -Force
        }
    }
}

Deploy-Module $TargetRoot

if ($AlsoCopyToLifeOnRailsDist -and (Test-Path "D:\projetos\underrail\dist")) {
    Deploy-Module "D:\projetos\underrail\dist"
}

Write-Host "`nDone! Launch the game via UnderrailModLoader.exe (UnderrailPerf is auto-discovered into modules.json)." -ForegroundColor Green
Write-Host "Tip: HD textures placed in either UnderrailMods\Modules\UnderrailPerf\Mods\Textures OR <GameDir>\Mods\Textures are loaded automatically!" -ForegroundColor DarkCyan
