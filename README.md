# UnderrailPerf v1.0.0 — Performance, SM 3.0 Visuals, Modern Camera & Per-Element UI Scaler

Mod modular de revitalização gráfica, performance, câmera moderna e escala individual da UI para **Underrail** (`.NET Framework 4.0 x86` / Microsoft XNA 4.0 / Direct3D 9), desenvolvido sem modificar o `underrail.exe` original.

Disponível em **duas versões** nos Releases:
- **Standalone (`UnderrailPerf-v1.0.0-Standalone.zip`)**: launcher pronto (`UnderrailPerf.Launcher.exe`) com suporte direto na Steam, DPI Per-Monitor V2 e 4 GB Large Address Aware.
- **Life on Rails Module (`UnderrailPerf-v1.0.0-LifeOnRails-Module.zip`)**: módulo plug-and-play (`UnderrailPerf.Module.dll`) compatível com `UnderrailModLoader.exe`, `UnderrailModFramework`, BepInEx 6 e todos os módulos do **Life on Rails** (incluindo `CompanionHud`).

---

## Principais Recursos

### Performance & Eliminação de Micro-Stutters
- **Upgrade `GraphicsProfile.Reach` → `GraphicsProfile.HiDef`**: libera Shader Model 3.0, RenderTargets acima de 2048px (1440p/4K nativos) e recursos avançados do D3D9.
- **Desbloqueio de FPS + Frame Pacer de Precisão**: remove a trava fixa de 60 FPS com suporte a 60 / 90 / 120 / 144 / 165 / 240 FPS ou ilimitado, usando `timeBeginPeriod(1)` + `Sleep(1)/SpinWait` híbrido para frametimes planos (1% low estável).
- **Trampolins x86 Lock-Free (`NativeDetour`)**: 14 hooks sem `VirtualProtect` nem `FlushInstructionCache` por frame.
- **Otimização do Batcher (`UrGenericSpriteBatchBase`)**: substitui `DrawUserIndexedPrimitives` por `DynamicVertexBuffer` (ring buffer GPU de 32.768 vértices) + `IndexBuffer` + cache de `EffectParameter` e matriz Bayer estática.
- **Cache de Alfa em RAM (1-bit) para `Texture2D.GetData<Color>(1×1)`**: elimina dezenas de milhares de GPU→CPU stalls ao passar o mouse sobre objetos, portas e inimigos (mantendo hit-testing pixel-perfect).
- **GC de Baixa Latência (`SustainedLowLatency`)**: reduz travadas de coleta Gen-2 durante o gameplay e faz limpeza inteligente nas transições de zona.

### Revitalização Visual (Shader Model 3.0)
- **Pós-Processamento Multi-Pass (`Shaders\PostProcess.fx` — aplicado no mundo antes da UI para manter textos 100% nítidos):**
  - **Anti-Aliasing Multi-Modo**: `OFF`, `FXAA FAST`, `FXAA 3.11 HQ` (busca bidirecional de 4 passos + filtro subpixel) e `SMAA-EDGE (ISO)` (luminância + croma RGB calibrado para diagonais isométricas 2:1).
  - **Dual-Scale Volumetric Bloom** (núcleo apertado 1/2 res + halo atmosférico 1/4 res), **CAS Sharpening**, **Local Clarity / Depth**, **ACES Filmic Tone Mapping**, **Split-Tone Grading**, **Poeira/Névoa Luminosa**, **Vignette**, **Film Grain** e **Dithering IGN** anti-banding.
- **Shaders de Mundo & Óticas SM 3.0 (`Mods\Shaders\`):**
  - `LocaleOmniShader.fx`: micro-relevo 2D procedural (`ddx`/`ddy`) iluminado pelas luzes dinâmicas do jogo, micro-AO em frestas, brilho especular reativo, Fog-of-War suave (sem degraus de 26 níveis) e dissolve de cutaway em IGN.
  - `LocaleNightvisionShader.fx`: visão noturna tática **Gen-3 Green** e **White Phosphor** com relevo, compressão de brilho e vinheta de tubo.
  - `ElectronicCameraShader.fx`: câmeras de vigilância nos modos **Green CCTV**, **Security Cyan** e **Amber CRT**.
- **Pipeline de Texturas HD 2×/4× (`PerfContentManager` + `UnderrailPerf.TexTool.exe`)**: suporta texturas PNG/DDS em `Mods\Textures\`, com ajuste automático de UV, inset anti-bleeding de 0,75 texel e correção dos contornos de hover em portas/containers.

### Câmera Moderna de Alto FPS & Escala Individual da UI
- **Câmera Fluida (`CameraController`)**: velocidade de scroll normalizada para 60 Hz, inércia exponencial suave independente de FPS, arraste 1:1 com botão do meio (MMB) via inversão jacobiana 2×2 e zoom contínuo (`0.85×–3.00×`, `Ctrl+Wheel` ou livre, `Ctrl+MMB` reseta) sincronizado com o botão nativo da HUD.
- **Escala Individual de Elementos da UI (`UiScaler`)**: aumente ou diminua independentemente **Portraits** (inclui `CompanionHud`), **Action Bar**, **Combat Log**, **System Menu**, **Combat Controls** e **Modal Windows** (`50%–200%`) em tempo real com hit-testing de mouse e scissor clipping exatos.

---

## Presets Visuais Incluídos
- **Revitalized** *(padrão)*: equilíbrio entre relevo SM 3.0, FXAA 3.11 HQ, bloom suave e cores revitalizadas.
- **Ultra Realistic**: perfil fotorrealista subterrâneo com micro-relevo profundo, micro-AO, `LocalClarity`, FXAA 3.11 HQ, saturação industrial contida, bloom físico moderado e NVG White Phosphor.
- **Metro Noir**: contraste cinematográfico marcado, sombras frias, destaques quentes e névoa mais densa.
- **Neon Psi**: realce de emissivos Psi/terminais, brilho especular acentuado e câmeras ciano.
- **Crisp HD**: foco em nitidez máxima com `SMAA-EDGE (ISO)` + CAS alto e sem vinheta.
- **Vanilla**: mantém todas as otimizações de performance, câmera e UI com efeitos visuais desligados.

---

## Atalhos dentro do jogo
| Tecla | Ação |
| :--- | :--- |
| **`Insert`** | Abre/fecha o menu de configurações (↑/↓ navega, ←/→ ajusta ao vivo, **`S`** salva no `.ini`) |
| **`Home`** | Liga/desliga o pós-processamento instantaneamente (Antes/Depois) |
| **`End`** | Liga/desliga o HUD de Performance (FPS, ms, 1% Low, Trampolines, Stalls salvos, Zoom) |
| **`F11`** | Recarrega e recompila todos os shaders `.fx` ao vivo sem fechar o jogo |
| **`Ctrl + MMB`** | Reseta o zoom da câmera para `1.00×` |

---

## Instalação

### Opção A — Standalone
1. Baixe `UnderrailPerf-v1.0.0-Standalone.zip` nos Releases.
2. Extraia o conteúdo na pasta do jogo (`...\steamapps\common\Underrail\`).
3. Inicie pelo `UnderrailPerf.Launcher.exe` (ou configure na Steam em *Propriedades → Opções de inicialização*):
   ```
   "D:\SteamLibrary\steamapps\common\Underrail\UnderrailPerf.Launcher.exe" %command%
   ```

### Opção B — Módulo para Life on Rails (`UnderrailModLoader.exe`)
1. Baixe `UnderrailPerf-v1.0.0-LifeOnRails-Module.zip` nos Releases.
2. Extraia na raiz da pasta do jogo (`...\steamapps\common\Underrail\`) de modo que fique em:
   ```
   UnderrailMods\Modules\UnderrailPerf\UnderrailPerf.Module.dll
   ```
3. Inicie normalmente pelo `UnderrailModLoader.exe` — o módulo é descoberto automaticamente junto com os demais módulos do Life on Rails.

---

## Compilação a partir do código-fonte
Requisitos: Windows com **.NET Framework 4.0** (`csc.exe`), **XNA Framework 4.0 Redistributable (x86)** e opcionalmente Windows SDK (`fxc.exe`).
```powershell
.\build.ps1
```
O script compila `UnderrailPerf.Core.dll`, `UnderrailPerf.Launcher.exe`, `UnderrailPerf.TexTool.exe`, `UnderrailPerf.Module.dll`, os 4 shaders SM 3.0 e executa os 12 testes automáticos (`SelfTest.exe`).
