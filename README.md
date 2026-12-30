# UnderrailPerf v1.2.0 — Performance, SM 3.0 Visuals, Modern Camera & Per-Element UI Scaler

A modular performance, graphics revitalization, modern high-FPS camera, draggable windows, and per-element UI scaling mod for **Underrail** (`.NET Framework 4.0 x86` / Microsoft XNA 4.0 / Direct3D 9), engineered with **zero modifications to `underrail.exe`**.

Available in **three editions** on the [Releases](https://github.com/Alexhcx/UnderrailPerf/releases) page:
- **Standalone (`UnderrailPerf-v1.2.0-Standalone.zip`)**: Ready-to-use launcher (`UnderrailPerf.Launcher.exe`) with Steam Launch Options support, Per-Monitor V2 DPI awareness, and 4 GB Large Address Aware enabled.
- **BepInEx 6 Plugin (`UnderrailPerf-v1.2.0-BepInEx-Plugin.zip`)**: Native BepInEx 6 plugin (`UnderrailPerf.BepInEx.dll`) built for full compatibility with **White Grey's Flippy Switchy Underrail Plugin** (including *SurviveTheUnderrail* & *Softcore*) when launched via `BepInEx.NET.Framework.Launcher.exe`.
- **Life on Rails Module (`UnderrailPerf-v1.2.0-LifeOnRails-Module.zip`)**: Plug-and-play module (`UnderrailPerf.Module.dll`) compatible with `UnderrailModLoader.exe`, `UnderrailModFramework`, BepInEx 6 coexistence, and all **Life on Rails** modules (including `CompanionHud`).

---

## Key Features

### Performance & Micro-Stutter Elimination
- **`GraphicsProfile.Reach` → `GraphicsProfile.HiDef` Upgrade**: Unlocks Shader Model 3.0, RenderTargets above 2048px (native 1440p/4K), and full Direct3D 9 capabilities.
- **Unlocked FPS + Precision Frame Pacer**: Removes XNA's hardcoded 60 FPS cap (supports 60 / 90 / 120 / 144 / 165 / 240 FPS or Unlimited) with Windows 1 ms timer resolution (`timeBeginPeriod(1)`) and a hybrid `Sleep(1)/SpinWait` frame pacer for flat frametimes and rock-solid 1% lows.
- **Lock-Free x86 Trampolines (`NativeDetour`)**: 15 runtime hooks using executable `VirtualAlloc` trampolines — zero `VirtualProtect` or `FlushInstructionCache` syscalls per frame.
- **Custom Sprite Batcher Optimization (`UrGenericSpriteBatchBase`)**: Replaces CPU-bound `DrawUserIndexedPrimitives` with a 32,768-vertex GPU `DynamicVertexBuffer` ring buffer + persistent `IndexBuffer`, cached `EffectParameter` handles, and a static Bayer matrix.
- **1-Bit RAM Alpha-Mask Cache for `Texture2D.GetData<Color>(1×1)`**: Eliminates tens of thousands of GPU→CPU pipeline stalls when hovering over doors, containers, props, and NPCs while preserving pixel-perfect hit-testing.
- **Low-Latency GC (`SustainedLowLatency`)**: Suppresses blocking Gen-2 garbage collection pauses during active gameplay and performs clean collections on zone transitions.

### Visual Revitalization (Shader Model 3.0)
- **Multi-Pass World-Only Post-Processing (`Shaders\PostProcess.fx` — composited before UI so HUD & dialog text stay 100% razor-sharp):**
  - **Multi-Mode Anti-Aliasing**: `OFF`, `FXAA FAST`, `FXAA 3.11 HQ` (3×3 orientation + subpixel shimmer filter + 4-step bidirectional edge walk), and `SMAA-EDGE (ISO)` (Luma + RGB Chroma edge detection tuned for Underrail's 2:1 isometric geometry).
  - **Dual-Scale Volumetric Bloom** (half-res tight core + quarter-res atmospheric halo), **Screen-Space 2D Micro-SSAO / Contact Shadows** (cavity-only isometric contact occlusion grounding walls, crates, and characters without darkening lights or Fog-of-War), **Organic Lamp Flicker** (subtle spatially-varying glow modulation on warm light pools), **CAS Sharpening**, **Local Clarity / Depth**, **ACES Filmic Tone Mapping**, **Split-Tone Grading**, **Animated Light-Catching Dust/Haze**, **Vignette**, **Film Grain**, and **Interleaved Gradient Noise (IGN) Dithering** to eliminate dark-cave color banding.
- **SM 3.0 World & Optics Shaders (`Mods\Shaders\`):**
  - `LocaleOmniShader.fx`: Procedural 2D micro-relief normal mapping (`ddx`/`ddy`) lit by Underrail's real-time per-vertex lights, crevice micro-AO, dynamic light-tinted specular sheen, smooth Fog-of-War (eliminates vanilla 26-step `floor()` posterization), and filmic IGN cutaway dissolve.
  - `LocaleNightvisionShader.fx`: Tactical **Gen-3 Green** and **White Phosphor** nightvision with 2D relief, highlight compression, tube vignette, and subtle perimeter optical lens dispersion.
  - `ElectronicCameraShader.fx`: Surveillance camera overhaul in **Green CCTV**, **Security Cyan**, and **Amber CRT** modes with edge lens chromatic aberration and refresh-bar sync shift.
- **2×/4× HD Texture Pipeline (`PerfContentManager` + `UnderrailPerf.TexTool.exe`)**: Load upscaled PNG/DDS overrides from `Mods\Textures\` with automatic UV/size scaling, 0.75-texel anti-bleed atlas inset, and fixed hover outline alignment on doors/containers.

### High-FPS Modern Camera & Per-Element UI Scaler
- **Modern Camera (`CameraController`)**: 60 Hz delta-time normalized edge/keyboard scrolling, frame-rate-independent exponential camera inertia, pixel-exact 1:1 Middle-Mouse-Button (MMB) Grab-and-Drag via 2×2 Jacobian inverse, and smooth continuous zoom (`0.85×–3.00×`, `Ctrl+Wheel` or Free Wheel, `Ctrl+MMB` to reset) synced with Underrail's native HUD zoom control.
- **Independent Per-Element GPU UI Scaling (`UiScaler`)**: Independently resize **Portraits** (including `CompanionHud`), **Action Bar**, **Combat Log**, **System Menu** (including Flippy Switchy's *SurviveTheUnderrail* HUD tiles beneath the Map button), **Combat Controls**, **Modal Windows**, **NPC Dialogs** (`50%–180%`), and **Hover Tooltips** (`50%–200%`, with automatic viewport-edge shifting so enlarged tooltips never clip off-screen) live from the in-game menu with exact inverse-transformed mouse hit-testing and clamped scissor clipping.
- **Draggable Side & Corner Windows**: Drag **Inventory / Equipment**, **Containers / Loot / Companion Packs**, **Vehicle Cargo**, **Trade**, **Crafting**, **Notes**, **Psi**, **Oddities**, **Combat Stats**, and Flippy Switchy's **Survival Window** smoothly by their title bars (excludes `[X]` close button and item grids, brings dragged window to front, clamps safely on-screen at any UI scale).

---

## Visual Presets
- **Revitalized** *(default)*: Balanced SM 3.0 micro-relief, FXAA 3.11 HQ, soft dual-scale bloom, and revitalized underground lighting.
- **Ultra Realistic**: Photorealistic subterranean look with deep micro-relief, crevice micro-AO, `LocalClarity`, FXAA 3.11 HQ, grounded industrial saturation, physically restrained lens bloom, and White Phosphor NVG.
- **Metro Noir**: High-contrast cinematic look with cool cavern shadows, warm industrial highlights, and richer atmospheric haze.
- **Neon Psi**: Accentuated Psi/terminal emissives, stronger specular sheen, and Security Cyan cameras.
- **Crisp HD**: Maximum pixel clarity using `SMAA-EDGE (ISO)` + high CAS sharpening and no vignette.
- **Vanilla**: Keeps all performance, camera, and UI scaling upgrades active with post-processing and custom shaders disabled.

---

## In-Game Hotkeys
| Key | Action |
| :--- | :--- |
| **`Insert`** | Toggle interactive Settings Menu (`↑`/`↓` navigate, `←`/`→` adjust live, **`S`** saves to `.ini`) |
| **`Home`** | Toggle Post-Processing ON/OFF (instant Before/After comparison) |
| **`End`** | Toggle Performance HUD (FPS, frame time, 1% Low, active trampolines, GPU stalls saved, zoom) |
| **`F11`** | Hot-reload and recompile all `.fx` shaders live without restarting |
| **`Ctrl + MMB`** | Reset camera zoom to `1.00×` |

---

## Installation

### Option A — Standalone
1. Download `UnderrailPerf-v1.2.0-Standalone.zip` from [Releases](https://github.com/Alexhcx/UnderrailPerf/releases).
2. Extract the contents directly into your Underrail game folder (`...\steamapps\common\Underrail\`).
3. Launch via `UnderrailPerf.Launcher.exe`, or integrate with Steam (*Properties → Launch Options*):
   ```
   "D:\SteamLibrary\steamapps\common\Underrail\UnderrailPerf.Launcher.exe" %command%
   ```

### Option B — BepInEx 6 / Flippy Switchy (`BepInEx.NET.Framework.Launcher.exe`)
1. Install **White Grey's Flippy Switchy Underrail Plugin** (with BepInEx 6) into your Underrail folder as usual.
2. Download `UnderrailPerf-v1.2.0-BepInEx-Plugin.zip` from [Releases](https://github.com/Alexhcx/UnderrailPerf/releases).
3. Extract into the root of your Underrail game folder (`...\steamapps\common\Underrail\`) so the plugin is located at:
   ```
   BepInEx\plugins\UnderrailPerf\UnderrailPerf.BepInEx.dll
   ```
4. Launch the game normally via `BepInEx.NET.Framework.Launcher.exe` — UnderrailPerf loads automatically alongside Flippy Switchy (and Softcore), scales its Survival HUD buttons with System Menu, and makes `SurvivalWindow` draggable.

### Option C — Life on Rails Module (`UnderrailModLoader.exe`)
1. Download `UnderrailPerf-v1.2.0-LifeOnRails-Module.zip` from [Releases](https://github.com/Alexhcx/UnderrailPerf/releases).
2. Extract into the root of your Underrail game folder (`...\steamapps\common\Underrail\`) so the module is located at:
   ```
   UnderrailMods\Modules\UnderrailPerf\UnderrailPerf.Module.dll
   ```
3. Launch the game normally via `UnderrailModLoader.exe` — the module is auto-discovered alongside all other Life on Rails modules (and safely skips duplicate initialization if the BepInEx plugin is also present).

---

## Building from Source
Requirements: Windows with **.NET Framework 4.0** (`csc.exe`), **Microsoft XNA Framework 4.0 Redistributable (x86)**, and optionally Windows SDK (`fxc.exe`).
```powershell
.\build.ps1
```
This compiles `UnderrailPerf.Core.dll`, `UnderrailPerf.Launcher.exe`, `UnderrailPerf.TexTool.exe`, `UnderrailPerf.Module.dll`, `UnderrailPerf.BepInEx.dll`, all 4 SM 3.0 shaders, and runs the full 15-test suite (`SelfTest.exe`).

---

## License
This project is licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE) for details.
