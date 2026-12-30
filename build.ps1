# UnderrailPerf Build Script (.NET Framework 4.0 x86 + HLSL SM 3.0)
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Dist = Join-Path $Root "dist"
$Obj  = Join-Path $Root "obj"

$Csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if (!(Test-Path $Csc)) { throw "csc.exe (.NET Framework 4.0 x86) not found at $Csc" }

# Locate XNA 4.0 assemblies in 32-bit GAC
$XnaBase = (Get-ChildItem "C:\Windows\Microsoft.NET\assembly\GAC_32\Microsoft.Xna.Framework" -Recurse -Filter "Microsoft.Xna.Framework.dll" | Select-Object -First 1).FullName
$XnaGame = (Get-ChildItem "C:\Windows\Microsoft.NET\assembly\GAC_32\Microsoft.Xna.Framework.Game" -Recurse -Filter "Microsoft.Xna.Framework.Game.dll" | Select-Object -First 1).FullName
$XnaGfx  = (Get-ChildItem "C:\Windows\Microsoft.NET\assembly\GAC_32\Microsoft.Xna.Framework.Graphics" -Recurse -Filter "Microsoft.Xna.Framework.Graphics.dll" | Select-Object -First 1).FullName

if (!$XnaBase -or !$XnaGame -or !$XnaGfx) {
    throw "Microsoft XNA Framework 4.0 x86 GAC assemblies not found. Ensure XNA 4.0 Redistributable is installed."
}

# Locate fxc.exe (optional precompilation of PostProcess.fxb)
$Fxc = (Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter "fxc.exe" -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -like "*\x86\fxc.exe" } |
        Select-Object -First 1).FullName

New-Item -ItemType Directory -Force -Path $Dist, $Obj, (Join-Path $Dist "Shaders"), (Join-Path $Dist "Mods\Textures"), (Join-Path $Dist "Mods\Shaders") | Out-Null

Write-Host "[1/4] Compiling UnderrailPerf.Core.dll (x86 / .NET 4.0)..." -ForegroundColor Cyan
$CoreSources = Get-ChildItem (Join-Path $Root "src\UnderrailPerf.Core") -Filter "*.cs" | ForEach-Object { $_.FullName }
$CoreDll = Join-Path $Dist "UnderrailPerf.Core.dll"
& $Csc /nologo /target:library /platform:x86 /optimize+ /out:$CoreDll `
    /reference:$XnaBase /reference:$XnaGame /reference:$XnaGfx `
    /reference:System.dll /reference:System.Core.dll `
    $CoreSources
if ($LASTEXITCODE -ne 0) { throw "Failed compiling UnderrailPerf.Core.dll" }

Write-Host "[2/5] Compiling UnderrailPerf.Launcher.exe + UnderrailPerf.TexTool.exe (x86 / .NET 4.0 + Per-Monitor V2 DPI + LAA 4GB)..." -ForegroundColor Cyan
$LauncherSrc = Join-Path $Root "src\UnderrailPerf.Launcher\Program.cs"
$LauncherManifest = Join-Path $Root "src\UnderrailPerf.Launcher\app.manifest"
$LauncherExe = Join-Path $Dist "UnderrailPerf.Launcher.exe"
& $Csc /nologo /target:winexe /platform:x86 /optimize+ /win32manifest:$LauncherManifest /out:$LauncherExe `
    /reference:$CoreDll /reference:$XnaBase /reference:$XnaGame /reference:$XnaGfx `
    /reference:System.dll /reference:System.Core.dll /reference:System.Windows.Forms.dll `
    $LauncherSrc
if ($LASTEXITCODE -ne 0) { throw "Failed compiling UnderrailPerf.Launcher.exe" }

$TexToolSrc = Join-Path $Root "src\UnderrailPerf.TexTool\Program.cs"
$TexToolExe = Join-Path $Dist "UnderrailPerf.TexTool.exe"
& $Csc /nologo /target:exe /platform:x86 /optimize+ /out:$TexToolExe `
    /reference:$XnaBase /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll `
    $TexToolSrc
if ($LASTEXITCODE -ne 0) { throw "Failed compiling UnderrailPerf.TexTool.exe" }

# Set IMAGE_FILE_LARGE_ADDRESS_AWARE (0x0020) in PE COFF Characteristics so 32-bit Underrail & TexTool get 4GB RAM
foreach ($binPath in @($LauncherExe, $TexToolExe)) {
    $exeBytes = [System.IO.File]::ReadAllBytes($binPath)
    $peOff = [System.BitConverter]::ToInt32($exeBytes, 0x3C)
    $charOff = $peOff + 4 + 18
    $chars = [System.BitConverter]::ToUInt16($exeBytes, $charOff)
    $chars = [uint16]($chars -bor 0x0020)
    $charBytes = [System.BitConverter]::GetBytes($chars)
    $exeBytes[$charOff] = $charBytes[0]
    $exeBytes[$charOff + 1] = $charBytes[1]
    [System.IO.File]::WriteAllBytes($binPath, $exeBytes)
    Write-Host ("  Enabled LARGE_ADDRESS_AWARE (Characteristics=0x{0:X4}) on {1}" -f $chars, (Split-Path -Leaf $binPath)) -ForegroundColor Green
}

Write-Host "[3/5] Compiling Shaders (PostProcess + LocaleOmni + Nightvision + ElectronicCamera, SM 3.0)..." -ForegroundColor Cyan
$FxSrc = Join-Path $Root "shaders\PostProcess.fx"
$FxDst = Join-Path $Dist "Shaders\PostProcess.fx"
$FxbDst = Join-Path $Dist "Shaders\PostProcess.fxb"
$OmniSrc = Join-Path $Root "shaders\LocaleOmniShader.fx"
$NvgSrc  = Join-Path $Root "shaders\LocaleNightvisionShader.fx"
$CamSrc  = Join-Path $Root "shaders\ElectronicCameraShader.fx"
Copy-Item $FxSrc $FxDst -Force
Copy-Item $OmniSrc (Join-Path $Dist "Mods\Shaders\LocaleOmniShader.fx") -Force
Copy-Item $NvgSrc  (Join-Path $Dist "Mods\Shaders\LocaleNightvisionShader.fx") -Force
Copy-Item $CamSrc  (Join-Path $Dist "Mods\Shaders\ElectronicCameraShader.fx") -Force
Copy-Item (Join-Path $Root "config\UnderrailPerf.ini") (Join-Path $Dist "UnderrailPerf.ini") -Force

if ($Fxc) {
    & $Fxc /nologo /T fx_2_0 /O3 /Gec /Fo $FxbDst $FxSrc
    if ($LASTEXITCODE -ne 0) { throw "fxc.exe failed compiling PostProcess.fx" }
    & $Fxc /nologo /T fx_2_0 /O3 /Gec /Fo (Join-Path $Dist "Mods\Shaders\LocaleOmniShader.fxb") $OmniSrc
    if ($LASTEXITCODE -ne 0) { throw "fxc.exe failed compiling LocaleOmniShader.fx" }
    & $Fxc /nologo /T fx_2_0 /O3 /Gec /Fo (Join-Path $Dist "Mods\Shaders\LocaleNightvisionShader.fxb") $NvgSrc
    if ($LASTEXITCODE -ne 0) { throw "fxc.exe failed compiling LocaleNightvisionShader.fx" }
    & $Fxc /nologo /T fx_2_0 /O3 /Gec /Fo (Join-Path $Dist "Mods\Shaders\ElectronicCameraShader.fxb") $CamSrc
    if ($LASTEXITCODE -ne 0) { throw "fxc.exe failed compiling ElectronicCameraShader.fx" }
    Write-Host "  Compiled all 4 SM 3.0 shaders via fxc.exe" -ForegroundColor Green
} else {
    Write-Host "  fxc.exe not found; runtime D3DCompile will compile .fx shaders on startup." -ForegroundColor Yellow
}

Write-Host "[4/6] Packaging Life on Rails Module (UnderrailPerf.Module.dll)..." -ForegroundColor Cyan
$LorFramework = Join-Path $Root "libs\UnderrailModFramework.dll"
$LorHarmony   = Join-Path $Root "libs\0Harmony.dll"
$ModSrc       = Join-Path $Root "src\UnderrailPerf.Module\UnderrailPerfModule.cs"
if ((Test-Path $LorFramework) -and (Test-Path $LorHarmony) -and (Test-Path $ModSrc)) {
    $LorOut = Join-Path $Dist "LifeOnRailsModule\UnderrailPerf"
    New-Item -ItemType Directory -Force -Path $LorOut, (Join-Path $LorOut "Shaders"), (Join-Path $LorOut "Mods\Shaders"), (Join-Path $LorOut "Mods\Textures") | Out-Null
    $ModDll = Join-Path $LorOut "UnderrailPerf.Module.dll"
    & $Csc /nologo /target:library /platform:x86 /optimize+ /out:$ModDll `
        /reference:$CoreDll /reference:$LorFramework /reference:$LorHarmony `
        /reference:$XnaBase /reference:$XnaGame /reference:$XnaGfx `
        /reference:System.dll /reference:System.Core.dll `
        $ModSrc
    if ($LASTEXITCODE -ne 0) { throw "Failed compiling UnderrailPerf.Module.dll" }

    Copy-Item $CoreDll $LorOut -Force
    Copy-Item (Join-Path $Dist "UnderrailPerf.ini") $LorOut -Force
    Copy-Item (Join-Path $Dist "Shaders\*") (Join-Path $LorOut "Shaders") -Force
    Copy-Item (Join-Path $Dist "Mods\Shaders\*") (Join-Path $LorOut "Mods\Shaders") -Force
    Write-Host "  Built Life on Rails module at: $LorOut" -ForegroundColor Green
} else {
    Write-Host "  Skipping UnderrailPerf.Module.dll (libs\UnderrailModFramework.dll or 0Harmony.dll not found)." -ForegroundColor Yellow
}

Write-Host "[5/6] Packaging BepInEx 6 Plugin (UnderrailPerf.BepInEx.dll — Flippy Switchy compatible)..." -ForegroundColor Cyan
$BepCore    = Join-Path $Root "libs\bepinex\BepInEx.Core.dll"
$BepNet     = Join-Path $Root "libs\bepinex\BepInEx.NET.Common.dll"
$BepHarmony = Join-Path $Root "libs\bepinex\0Harmony.dll"
$BepSrc     = Join-Path $Root "src\UnderrailPerf.BepInEx\UnderrailPerfBepInExPlugin.cs"
if ((Test-Path $BepCore) -and (Test-Path $BepNet) -and (Test-Path $BepHarmony) -and (Test-Path $BepSrc)) {
    $BepOut = Join-Path $Dist "BepInExPlugin\BepInEx\plugins\UnderrailPerf"
    New-Item -ItemType Directory -Force -Path $BepOut, (Join-Path $BepOut "Shaders"), (Join-Path $BepOut "Mods\Shaders"), (Join-Path $BepOut "Mods\Textures") | Out-Null
    $BepDll = Join-Path $BepOut "UnderrailPerf.BepInEx.dll"
    & $Csc /nologo /target:library /platform:x86 /optimize+ /out:$BepDll `
        /reference:$CoreDll /reference:$BepCore /reference:$BepNet /reference:$BepHarmony `
        /reference:$XnaBase /reference:$XnaGame /reference:$XnaGfx `
        /reference:System.dll /reference:System.Core.dll `
        $BepSrc
    if ($LASTEXITCODE -ne 0) { throw "Failed compiling UnderrailPerf.BepInEx.dll" }

    Copy-Item $CoreDll $BepOut -Force
    Copy-Item (Join-Path $Dist "UnderrailPerf.ini") $BepOut -Force
    Copy-Item (Join-Path $Dist "Shaders\*") (Join-Path $BepOut "Shaders") -Force
    Copy-Item (Join-Path $Dist "Mods\Shaders\*") (Join-Path $BepOut "Mods\Shaders") -Force
    Write-Host "  Built BepInEx 6 plugin at: $BepOut" -ForegroundColor Green
} else {
    Write-Host "  Skipping UnderrailPerf.BepInEx.dll (libs\bepinex\*.dll not found)." -ForegroundColor Yellow
}

Write-Host "[6/6] Building & running x86 .NET 4.0 SelfTest..." -ForegroundColor Cyan
$TestSrc = Join-Path $Root "src\UnderrailPerf.Tests\SelfTest.cs"
$TestExe = Join-Path $Obj "SelfTest.exe"
Copy-Item $CoreDll (Join-Path $Obj "UnderrailPerf.Core.dll") -Force
& $Csc /nologo /target:exe /platform:x86 /optimize+ /out:$TestExe `
    /reference:$CoreDll /reference:$XnaBase /reference:$XnaGame /reference:$XnaGfx `
    /reference:System.dll /reference:System.Core.dll `
    $TestSrc
if ($LASTEXITCODE -ne 0) { throw "Failed compiling SelfTest.exe" }

& $TestExe $FxSrc $OmniSrc $NvgSrc $CamSrc
if ($LASTEXITCODE -ne 0) { throw "SelfTest failed with exit code $LASTEXITCODE" }

Write-Host "`nBuild succeeded! Ready-to-use files are in: $Dist" -ForegroundColor Green
