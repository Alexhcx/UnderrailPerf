param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Underrail"
)
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Dist = Join-Path $Root "dist"

if (!(Test-Path (Join-Path $Dist "UnderrailPerf.Launcher.exe"))) {
    throw "Build the project first with .\build.ps1"
}
if (!(Test-Path (Join-Path $GameDir "underrail.exe"))) {
    throw "underrail.exe not found in '$GameDir'. Pass -GameDir <path>."
}

Write-Host "Deploying UnderrailPerf into: $GameDir (underrail.exe is NOT modified)" -ForegroundColor Cyan
Copy-Item (Join-Path $Dist "UnderrailPerf.Core.dll") $GameDir -Force
Copy-Item (Join-Path $Dist "UnderrailPerf.Launcher.exe") $GameDir -Force
Copy-Item (Join-Path $Dist "UnderrailPerf.TexTool.exe") $GameDir -Force
Copy-Item (Join-Path $Dist "Shaders") $GameDir -Recurse -Force
New-Item -ItemType Directory -Force -Path (Join-Path $GameDir "Mods\Textures"), (Join-Path $GameDir "Mods\Shaders") | Out-Null
Copy-Item (Join-Path $Dist "Mods\Shaders\*") (Join-Path $GameDir "Mods\Shaders") -Force

$DestIni = Join-Path $GameDir "UnderrailPerf.ini"
if (!(Test-Path $DestIni)) {
    Copy-Item (Join-Path $Dist "UnderrailPerf.ini") $DestIni
    Write-Host "Created default UnderrailPerf.ini" -ForegroundColor Green
} else {
    Write-Host "Preserved existing UnderrailPerf.ini" -ForegroundColor Yellow
}

Write-Host "`nInstalled! Launch the game via UnderrailPerf.Launcher.exe (or set Steam Launch Options to `"$GameDir\UnderrailPerf.Launcher.exe`" %command%)." -ForegroundColor Green
