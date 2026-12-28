/*
    Copyright (C) 2026 alexhcx

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <https://www.gnu.org/licenses/>.

    Contact: ale.df.hc@gmail.com
*/
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Self-contained, zero-asset-dependency in-game HUD and interactive configuration overlay.
    /// Uses a procedural 5x7 bitmap font Texture2D so no external .xnb SpriteFont is ever required.
    /// Hotkeys (chosen to never conflict with Underrail F5/F9 or Steam F12):
    ///   Insert = Toggle Interactive Menu (Up/Down select, Left/Right adjust, S = Save INI)
    ///   Home   = Instant Toggle Post-Processing (Before/After)
    ///   F11    = Hot-Reload PostProcess.fx
    ///   End    = Toggle Performance HUD
    /// </summary>
    public sealed class InGameOverlay : IDisposable
    {
        private readonly ModConfig _config;
        private readonly Action _onReloadShaders;
        private readonly Action _onFpsSettingsChanged;

        private GraphicsDevice _gd;
        private SpriteBatch _sb;
        private Texture2D _pixel;
        private Texture2D _fontAtlas;

        private KeyboardState _prevKeys;
        private bool _menuOpen;
        private bool _hudVisible;
        private int _selectedRow;

        public bool IsMenuOpen { get { return _menuOpen; } }

        private string _toastText;
        private float _toastTimer;

        // Frame timing ring buffer
        private readonly Stopwatch _frameTimer = Stopwatch.StartNew();
        private readonly float[] _frameMsRing = new float[120];
        private int _frameRingIdx;
        private int _frameSamples;
        private float _avgFps;
        private float _avgMs;
        private float _p99Ms;
        private double _lastStatsUpdate;

        private const int CharW = 5;
        private const int CharH = 7;
        private const int AtlasCols = 16;
        private const int FirstChar = 32;
        private const int LastChar = 126;

        private sealed class MenuItem
        {
            public string Label;
            public Func<string> GetValue;
            public Action<int> Adjust;
        }

        private readonly List<MenuItem> _items = new List<MenuItem>();

        public InGameOverlay(ModConfig config, Action onReloadShaders, Action onFpsSettingsChanged)
        {
            _config = config;
            _onReloadShaders = onReloadShaders;
            _onFpsSettingsChanged = onFpsSettingsChanged;
            _hudVisible = config.ShowPerfHudOnStart;
            BuildMenuItems();
        }

        public void Initialize(GraphicsDevice gd)
        {
            _gd = gd;
            if (_sb != null) { try { _sb.Dispose(); } catch { } }
            _sb = new SpriteBatch(gd);

            _pixel = new Texture2D(gd, 1, 1);
            _pixel.SetData(new[] { Color.White });

            _fontAtlas = BuildBitmapFontAtlas(gd);

            if (_config.ShowStartupBanner)
                ShowToast("UnderrailPerf active [INS Menu | HOME FX | F11 Reload | END HUD]", 6.0f);
        }

        public void ShowToast(string msg, float seconds = 3.0f)
        {
            _toastText = msg;
            _toastTimer = seconds;
        }

        public void Update(float dtSeconds)
        {
            if (_toastTimer > 0f)
                _toastTimer = Math.Max(0f, _toastTimer - dtSeconds);

            KeyboardState ks = Keyboard.GetState();

            if (WasPressed(ks, Keys.Insert))
                _menuOpen = !_menuOpen;

            if (WasPressed(ks, Keys.Home))
            {
                bool next = !(_config.EnablePostProcessing || _config.EnableWorldShader);
                _config.EnablePostProcessing = next;
                _config.EnableWorldShader = next;
                _config.EnableNightvisionShader = next;
                _config.EnableCameraShader = next;
                ShowToast("Revitalization (PostFX + SM3.0 World/Optics): " + (next ? "ON" : "OFF (Vanilla)"), 2.5f);
            }

            if (WasPressed(ks, Keys.F11) && _onReloadShaders != null)
            {
                _onReloadShaders();
            }

            if (WasPressed(ks, Keys.End))
            {
                _hudVisible = !_hudVisible;
            }

            if (_menuOpen)
            {
                if (WasPressed(ks, Keys.Up))
                    _selectedRow = (_selectedRow - 1 + _items.Count) % _items.Count;
                else if (WasPressed(ks, Keys.Down))
                    _selectedRow = (_selectedRow + 1) % _items.Count;
                else if (WasPressed(ks, Keys.Left))
                    _items[_selectedRow].Adjust(-1);
                else if (WasPressed(ks, Keys.Right) || WasPressed(ks, Keys.Enter))
                    _items[_selectedRow].Adjust(1);
                else if (WasPressed(ks, Keys.S))
                {
                    _config.Save();
                    ShowToast("Saved UnderrailPerf.ini", 2.5f);
                }
            }

            _prevKeys = ks;
        }

        public void RecordFrameEnd()
        {
            double elapsedMs = _frameTimer.Elapsed.TotalMilliseconds;
            _frameTimer.Restart();

            if (elapsedMs > 0.05 && elapsedMs < 5000.0)
            {
                _frameMsRing[_frameRingIdx] = (float)elapsedMs;
                _frameRingIdx = (_frameRingIdx + 1) % _frameMsRing.Length;
                if (_frameSamples < _frameMsRing.Length) _frameSamples++;
            }

            _lastStatsUpdate += elapsedMs;
            if (_lastStatsUpdate >= 250.0 && _frameSamples > 0)
            {
                _lastStatsUpdate = 0;
                float sum = 0f;
                float[] copy = new float[_frameSamples];
                for (int i = 0; i < _frameSamples; i++)
                {
                    float v = _frameMsRing[i];
                    sum += v;
                    copy[i] = v;
                }
                Array.Sort(copy);
                _avgMs = sum / _frameSamples;
                _avgFps = _avgMs > 0.001f ? (1000f / _avgMs) : 0f;
                int p99Idx = Math.Min(_frameSamples - 1, (int)(_frameSamples * 0.99f));
                _p99Ms = copy[p99Idx];
            }
        }

        public void Draw(PerfContentManager contentMgr, PostProcessPipeline postProcess)
        {
            if (_gd == null || _gd.IsDisposed || _sb == null || _fontAtlas == null) return;
            if (!_hudVisible && !_menuOpen && _toastTimer <= 0f) return;

            int scale = Math.Max(1, _config.HudScale);
            int lineH = (CharH + 3) * scale;

            _sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);

            // 1. Compact Performance HUD (Top-Left)
            if (_hudVisible)
            {
                string l1 = string.Format(CultureInfo.InvariantCulture,
                    "UNDERRAILPERF | {0:0.0} FPS ({1:0.0}ms | 1%:{2:0.0}ms) | {3} | TR:{4} STALLS-SAVED:{5}",
                    _avgFps, _avgMs, _p99Ms, _gd.GraphicsProfile,
                    NativeDetour.ActiveTrampolineCount,
                    PerformanceOptimizer.PreventedGpuStalls);
                int hdCount = contentMgr != null ? contentMgr.OverriddenTextureCount : 0;
                int hd2xCount = HdTextureRegistry.ScaledTextureCount;
                string hdTag = hd2xCount > 0
                    ? string.Format(CultureInfo.InvariantCulture, "HD:{0}({1}x2)", hdCount, hd2xCount)
                    : string.Format(CultureInfo.InvariantCulture, "HD:{0}", hdCount);
                string zoomTag = (CameraController.IsActive && Math.Abs(CameraController.CurrentZoom - 1.0f) > 0.01f)
                    ? string.Format(CultureInfo.InvariantCulture, " | Z:{0:0.00}X", CameraController.CurrentZoom)
                    : "";
                string l2 = string.Format(CultureInfo.InvariantCulture,
                    "FX:{0} W3:{1} [{2}] | Batches:{3} Quads:{4} | {5}{6}",
                    _config.EnablePostProcessing ? "ON" : "OFF",
                    (SpriteBatchOptimizer.WorldShaderActive && _config.EnableWorldShader) ? "ON" : "OFF",
                    _config.Preset,
                    SpriteBatchOptimizer.LastFrameDrawCalls,
                    SpriteBatchOptimizer.LastFrameQuads,
                    hdTag,
                    zoomTag);

                int pad = 6 * scale;
                int w = Math.Max(MeasureWidth(l1, scale), MeasureWidth(l2, scale)) + pad * 2;
                int h = lineH * 2 + pad * 2;

                DrawBox(10, 10, w, h, new Color(10, 14, 18, 195), new Color(65, 165, 190, 220));
                DrawText(l1, 10 + pad, 10 + pad, scale, new Color(130, 235, 255));
                DrawText(l2, 10 + pad, 10 + pad + lineH, scale, new Color(210, 225, 230));
            }

            // 2. Interactive Settings Menu (Insert) with automatic viewport scrolling
            if (_menuOpen)
            {
                int pad = 8 * scale;
                int menuW = 350 * scale;
                int x = 10;
                int y = _hudVisible ? (10 + lineH * 2 + 20 * scale) : 10;

                int maxMenuH = Math.Max(lineH * 10, _gd.Viewport.Height - y - 64);
                int maxVisibleRows = Math.Max(6, (maxMenuH - pad * 2) / lineH - 3);
                int visibleCount = Math.Min(_items.Count, maxVisibleRows);
                int scrollOffset = 0;
                if (_items.Count > visibleCount)
                {
                    scrollOffset = _selectedRow - visibleCount / 2;
                    if (scrollOffset < 0) scrollOffset = 0;
                    if (scrollOffset > _items.Count - visibleCount) scrollOffset = _items.Count - visibleCount;
                }

                int menuH = (visibleCount + 3) * lineH + pad * 2;
                DrawBox(x, y, menuW, menuH, new Color(8, 12, 16, 225), new Color(90, 200, 220, 240));
                string hdr = _items.Count > visibleCount
                    ? string.Format(CultureInfo.InvariantCulture, "UNDERRAILPERF [{0}/{1} | UP/DN/LT/RT | S=SAVE | INS=CLOSE]", _selectedRow + 1, _items.Count)
                    : "UNDERRAILPERF SETTINGS [UP/DN/LT/RT | S=SAVE | INS=CLOSE]";
                DrawText(hdr, x + pad, y + pad, scale, new Color(255, 210, 95));

                for (int r = 0; r < visibleCount; r++)
                {
                    int i = scrollOffset + r;
                    int rowY = y + pad + (r + 2) * lineH;
                    bool sel = (i == _selectedRow);
                    if (sel)
                        DrawBox(x + 4, rowY - 2, menuW - 8, lineH, new Color(40, 105, 130, 180), Color.Transparent);

                    string rowText = (sel ? "> " : "  ") + _items[i].Label;
                    string valText = _items[i].GetValue();
                    Color c = sel ? Color.White : new Color(195, 210, 215);
                    DrawText(rowText, x + pad, rowY, scale, c);
                    int valW = MeasureWidth(valText, scale);
                    DrawText(valText, x + menuW - pad - valW, rowY, scale, sel ? new Color(120, 255, 180) : new Color(140, 215, 240));
                }

                string status = (postProcess != null ? postProcess.LastStatusMessage : "")
                    + " | " + (SpriteBatchOptimizer.WorldShaderStatus ?? "World Pending");
                DrawText(status, x + pad, y + menuH - pad - CharH * scale, scale, new Color(150, 170, 180));
            }

            // 3. Toast notification (Bottom-Center)
            if (_toastTimer > 0f && !string.IsNullOrEmpty(_toastText))
            {
                int pad = 6 * scale;
                int tw = MeasureWidth(_toastText, scale) + pad * 2;
                int th = CharH * scale + pad * 2;
                int tx = (_gd.Viewport.Width - tw) / 2;
                int ty = _gd.Viewport.Height - th - 24;
                DrawBox(tx, ty, tw, th, new Color(10, 16, 22, 220), new Color(255, 200, 80, 235));
                DrawText(_toastText, tx + pad, ty + pad, scale, new Color(255, 235, 165));
            }

            _sb.End();
        }

        private void BuildMenuItems()
        {
            _items.Clear();
            _items.Add(new MenuItem
            {
                Label = "Visual Preset",
                GetValue = () => _config.Preset,
                Adjust = dir => { _config.CyclePreset(dir); ShowToast("Preset: " + _config.Preset, 2.0f); }
            });
            _items.Add(new MenuItem
            {
                Label = "Post-Processing (HOME)",
                GetValue = () => _config.EnablePostProcessing ? "ON" : "OFF",
                Adjust = dir => _config.EnablePostProcessing = !_config.EnablePostProcessing
            });
            _items.Add(new MenuItem
            {
                Label = "World Shader SM3.0",
                GetValue = () => SpriteBatchOptimizer.WorldShaderActive
                    ? (_config.EnableWorldShader ? "ON" : "OFF (VANILLA)")
                    : "NOT LOADED",
                Adjust = dir => _config.EnableWorldShader = !_config.EnableWorldShader
            });
            _items.Add(new MenuItem
            {
                Label = "World 2D Micro-Bump",
                GetValue = () => _config.WorldBumpStrength.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.EnableWorldShader = true; _config.WorldBumpStrength += dir * 0.10f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "World Specular Sheen",
                GetValue = () => _config.WorldSpecularStrength.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.EnableWorldShader = true; _config.WorldSpecularStrength += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "World Micro-AO Relief",
                GetValue = () => _config.WorldReliefDepth.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.EnableWorldShader = true; _config.WorldReliefDepth += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "World Light Contrast",
                GetValue = () => _config.WorldLightingContrast.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.EnableWorldShader = true; _config.WorldLightingContrast += dir * 0.04f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Smooth Fog-of-War",
                GetValue = () => _config.SmoothWorldFog ? "ON" : "OFF (26-STEP)",
                Adjust = dir => { _config.EnableWorldShader = true; _config.SmoothWorldFog = !_config.SmoothWorldFog; }
            });
            _items.Add(new MenuItem
            {
                Label = "Filmic Cutaway Dither",
                GetValue = () => _config.SmoothWorldDither ? "IGN" : "BAYER 4X4",
                Adjust = dir => { _config.EnableWorldShader = true; _config.SmoothWorldDither = !_config.SmoothWorldDither; }
            });
            _items.Add(new MenuItem
            {
                Label = "NVG Phosphor Mode",
                GetValue = () => !_config.EnableNightvisionShader
                    ? "OFF (VANILLA)"
                    : (_config.NvgWhitePhosphor ? "WHITE PHOSPHOR" : "GEN-3 GREEN"),
                Adjust = dir =>
                {
                    // Cycle: Gen-3 Green -> White Phosphor -> Vanilla OFF
                    int state = !_config.EnableNightvisionShader ? 2 : (_config.NvgWhitePhosphor ? 1 : 0);
                    state = (state + dir + 3) % 3;
                    _config.EnableNightvisionShader = (state != 2);
                    _config.NvgWhitePhosphor = (state == 1);
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Camera CCTV Mode",
                GetValue = () =>
                {
                    if (!_config.EnableCameraShader) return "OFF (VANILLA)";
                    if (_config.CameraTintMode == 1) return "SECURITY CYAN";
                    if (_config.CameraTintMode == 2) return "AMBER CRT";
                    return "GREEN CCTV";
                },
                Adjust = dir =>
                {
                    int state = !_config.EnableCameraShader ? 3 : _config.CameraTintMode;
                    state = (state + dir + 4) % 4;
                    _config.EnableCameraShader = (state != 3);
                    if (state < 3) _config.CameraTintMode = state;
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Bloom Tight Core",
                GetValue = () => _config.EnableBloom ? _config.BloomIntensity.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir =>
                {
                    if (!_config.EnableBloom) _config.EnableBloom = true;
                    else _config.BloomIntensity += dir * 0.05f;
                    _config.ClampValues();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Bloom Wide Halo",
                GetValue = () => _config.EnableBloom ? _config.BloomWideIntensity.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir =>
                {
                    if (!_config.EnableBloom) _config.EnableBloom = true;
                    else _config.BloomWideIntensity += dir * 0.05f;
                    _config.ClampValues();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Bloom Threshold",
                GetValue = () => _config.BloomThreshold.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.BloomThreshold += dir * 0.04f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Anti-Aliasing Mode",
                GetValue = () =>
                {
                    if (!_config.EnableFxaa || _config.AntiAliasingMode <= 0) return "OFF";
                    if (_config.AntiAliasingMode == 1) return "FXAA FAST";
                    if (_config.AntiAliasingMode == 2) return "FXAA 3.11 HQ";
                    return "SMAA-EDGE (ISO)";
                },
                Adjust = dir =>
                {
                    int cur = (!_config.EnableFxaa || _config.AntiAliasingMode <= 0) ? 0 : _config.AntiAliasingMode;
                    cur = (cur + dir + 4) % 4;
                    _config.AntiAliasingMode = cur;
                    _config.EnableFxaa = (cur != 0);
                    if (_config.EnableFxaa && _config.FxaaStrength < 0.10f)
                        _config.FxaaStrength = 0.65f;
                }
            });
            _items.Add(new MenuItem
            {
                Label = "AA Strength",
                GetValue = () => (_config.EnableFxaa && _config.AntiAliasingMode > 0)
                    ? _config.FxaaStrength.ToString("0.00", CultureInfo.InvariantCulture)
                    : "OFF",
                Adjust = dir =>
                {
                    if (!_config.EnableFxaa || _config.AntiAliasingMode <= 0)
                    {
                        _config.EnableFxaa = true;
                        _config.AntiAliasingMode = 2;
                        _config.FxaaStrength = 0.65f;
                    }
                    else
                    {
                        _config.FxaaStrength += dir * 0.10f;
                        if (_config.FxaaStrength <= 0.01f) { _config.EnableFxaa = false; _config.AntiAliasingMode = 0; }
                    }
                    _config.ClampValues();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "CAS Sharpening",
                GetValue = () => _config.EnableSharpening ? _config.SharpenStrength.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir =>
                {
                    if (!_config.EnableSharpening) { _config.EnableSharpening = true; _config.SharpenStrength = 0.50f; }
                    else { _config.SharpenStrength += dir * 0.05f; if (_config.SharpenStrength <= 0.01f) _config.EnableSharpening = false; }
                    _config.ClampValues();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Local Clarity / Depth",
                GetValue = () => _config.LocalClarity > 0.005f ? _config.LocalClarity.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir => { _config.LocalClarity += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Contact Shadows (AO)",
                GetValue = () => _config.ContactShadowStrength > 0.005f ? _config.ContactShadowStrength.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir => { _config.ContactShadowStrength += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Organic Lamp Flicker",
                GetValue = () => _config.LampFlickerStrength > 0.005f ? _config.LampFlickerStrength.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir => { _config.LampFlickerStrength += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "ACES ToneMap + Grading",
                GetValue = () => _config.EnableToneMapping ? "ON" : "OFF",
                Adjust = dir => _config.EnableToneMapping = !_config.EnableToneMapping
            });
            _items.Add(new MenuItem
            {
                Label = "Contrast",
                GetValue = () => _config.Contrast.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.Contrast += dir * 0.02f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Vibrance",
                GetValue = () => _config.Vibrance.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.Vibrance += dir * 0.04f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Atmosphere Split-Tone",
                GetValue = () => _config.AtmosphereStrength.ToString("0.00", CultureInfo.InvariantCulture),
                Adjust = dir => { _config.AtmosphereStrength += dir * 0.04f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Light Dust / Haze",
                GetValue = () => _config.EnableLightHaze ? _config.LightHazeStrength.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir =>
                {
                    if (!_config.EnableLightHaze) { _config.EnableLightHaze = true; _config.LightHazeStrength = 0.14f; }
                    else { _config.LightHazeStrength += dir * 0.04f; if (_config.LightHazeStrength <= 0.01f) _config.EnableLightHaze = false; }
                    _config.ClampValues();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Vignette",
                GetValue = () => _config.EnableVignette ? _config.VignetteIntensity.ToString("0.00", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir =>
                {
                    if (!_config.EnableVignette) { _config.EnableVignette = true; _config.VignetteIntensity = 0.22f; }
                    else { _config.VignetteIntensity += dir * 0.04f; if (_config.VignetteIntensity <= 0.01f) _config.EnableVignette = false; }
                    _config.ClampValues();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Analog Film Grain",
                GetValue = () => _config.FilmGrainStrength > 0.001f ? _config.FilmGrainStrength.ToString("0.000", CultureInfo.InvariantCulture) : "OFF",
                Adjust = dir => { _config.FilmGrainStrength += dir * 0.008f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Anti-Banding Dither",
                GetValue = () => _config.EnableAntiBandingDither ? "ON" : "OFF",
                Adjust = dir => _config.EnableAntiBandingDither = !_config.EnableAntiBandingDither
            });
            _items.Add(new MenuItem
            {
                Label = "Target FPS (0=Max)",
                GetValue = () => _config.UnlockFps ? (_config.TargetFps == 0 ? "UNLIMITED" : _config.TargetFps.ToString()) : "60 (FIXED)",
                Adjust = dir =>
                {
                    int[] caps = { 60, 90, 120, 144, 165, 240, 0 };
                    _config.UnlockFps = true;
                    int idx = Array.IndexOf(caps, _config.TargetFps);
                    idx = (idx + dir + caps.Length) % caps.Length;
                    _config.TargetFps = caps[idx];
                    if (_onFpsSettingsChanged != null) _onFpsSettingsChanged();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Camera Scroll Speed",
                GetValue = () => _config.NormalizeCameraScroll
                    ? (_config.CameraScrollScale.ToString("0.00", CultureInfo.InvariantCulture) + "X (60HZ NORM)")
                    : "RAW (UNSCALED)",
                Adjust = dir =>
                {
                    _config.NormalizeCameraScroll = true;
                    _config.CameraScrollScale += dir * 0.10f;
                    _config.ClampValues();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Smooth Camera Inertia",
                GetValue = () => _config.SmoothCamera
                    ? string.Format(CultureInfo.InvariantCulture, "ON ({0:0})", _config.CameraSmoothness)
                    : "OFF (LINEAR)",
                Adjust = dir =>
                {
                    if (!_config.SmoothCamera)
                    {
                        _config.SmoothCamera = true;
                        _config.CameraSmoothness = 14.0f;
                    }
                    else
                    {
                        float next = _config.CameraSmoothness + dir * 2.0f;
                        if (next < 5.5f) _config.SmoothCamera = false;
                        else { _config.CameraSmoothness = next; _config.ClampValues(); }
                    }
                }
            });
            _items.Add(new MenuItem
            {
                Label = "1:1 MMB Grab-Drag",
                GetValue = () => _config.ModernMmbDrag
                    ? string.Format(CultureInfo.InvariantCulture, "ON ({0:0.00}X)", _config.MmbDragSpeed)
                    : "OFF (VANILLA)",
                Adjust = dir =>
                {
                    if (!_config.ModernMmbDrag)
                    {
                        _config.ModernMmbDrag = true;
                        _config.MmbDragSpeed = 1.00f;
                    }
                    else
                    {
                        float next = _config.MmbDragSpeed + dir * 0.15f;
                        if (next < 0.40f) _config.ModernMmbDrag = false;
                        else { _config.MmbDragSpeed = next; _config.ClampValues(); }
                    }
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Smooth Mouse Zoom",
                GetValue = () =>
                {
                    if (!_config.EnableSmoothZoom || _config.ZoomWheelMode == 0) return "OFF";
                    return _config.ZoomWheelMode == 2 ? "FREE WHEEL" : "CTRL + WHEEL";
                },
                Adjust = dir =>
                {
                    int state = (!_config.EnableSmoothZoom || _config.ZoomWheelMode == 0) ? 0 : _config.ZoomWheelMode;
                    state = (state + dir + 3) % 3;
                    _config.EnableSmoothZoom = (state != 0);
                    _config.ZoomWheelMode = state;
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Reset Zoom (CTRL+MMB)",
                GetValue = () => string.Format(CultureInfo.InvariantCulture, "{0:0.00}X", CameraController.CurrentZoom),
                Adjust = dir => { CameraController.RequestZoomReset(); ShowToast("Zoom reset -> 1.00x", 1.8f); }
            });
            _items.Add(new MenuItem
            {
                Label = "HD Texture Filter",
                GetValue = () => _config.HdTextureLinearFilter ? "LINEAR (INSET)" : "POINT (SHARP)",
                Adjust = dir => _config.HdTextureLinearFilter = !_config.HdTextureLinearFilter
            });
            _items.Add(new MenuItem
            {
                Label = "Precise Frame Pacer",
                GetValue = () => _config.EnablePreciseFramePacer ? "ON (1MS SPIN)" : "OFF (XNA)",
                Adjust = dir =>
                {
                    _config.EnablePreciseFramePacer = !_config.EnablePreciseFramePacer;
                    if (_onFpsSettingsChanged != null) _onFpsSettingsChanged();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "Low-Latency GC",
                GetValue = () => _config.LowLatencyGc ? "ON (SUSTAINED)" : "OFF",
                Adjust = dir =>
                {
                    _config.LowLatencyGc = !_config.LowLatencyGc;
                    PerformanceOptimizer.ApplyTimerAndGcSettings();
                }
            });
            _items.Add(new MenuItem
            {
                Label = "GPU Hover Stall Cache",
                GetValue = () => _config.CacheTextureReadbacks
                    ? string.Format(CultureInfo.InvariantCulture, "ON ({0})", PerformanceOptimizer.PreventedGpuStalls)
                    : "OFF",
                Adjust = dir => _config.CacheTextureReadbacks = !_config.CacheTextureReadbacks
            });
            _items.Add(new MenuItem
            {
                Label = "Draggable Windows",
                GetValue = () => _config.DraggableInventoryWindows ? "ON (TITLE BAR)" : "OFF",
                Adjust = dir => _config.DraggableInventoryWindows = !_config.DraggableInventoryWindows
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: Portraits",
                GetValue = () => FormatPct(_config.UiScalePortraits),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScalePortraits += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: Action Bar",
                GetValue = () => FormatPct(_config.UiScaleActionBar),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScaleActionBar += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: Combat Log",
                GetValue = () => FormatPct(_config.UiScaleCombatLog),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScaleCombatLog += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: System Menu",
                GetValue = () => FormatPct(_config.UiScaleSystemMenu),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScaleSystemMenu += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: Combat Ctrl",
                GetValue = () => FormatPct(_config.UiScaleCombatControls),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScaleCombatControls += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: Windows",
                GetValue = () => FormatPct(_config.UiScaleWindows),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScaleWindows += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: Dialog",
                GetValue = () => FormatPct(_config.UiScaleDialog),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScaleDialog += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "UI Scale: Tooltips",
                GetValue = () => FormatPct(_config.UiScaleTooltips),
                Adjust = dir => { _config.EnableUiScaling = true; _config.UiScaleTooltips += dir * 0.05f; _config.ClampValues(); }
            });
            _items.Add(new MenuItem
            {
                Label = "Reset All UI Scales",
                GetValue = () => UiScaler.HasAnyCustomUiOrTooltipScale() ? "PRESS RT/ENTER" : "ALL 100%",
                Adjust = dir =>
                {
                    _config.UiScalePortraits = 1.00f;
                    _config.UiScaleActionBar = 1.00f;
                    _config.UiScaleCombatLog = 1.00f;
                    _config.UiScaleSystemMenu = 1.00f;
                    _config.UiScaleCombatControls = 1.00f;
                    _config.UiScaleWindows = 1.00f;
                    _config.UiScaleDialog = 1.00f;
                    _config.UiScaleTooltips = 1.00f;
                    ShowToast("All UI scales reset -> 100%", 2.0f);
                }
            });
        }

        private static string FormatPct(float s)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0}%", s * 100.0f);
        }

        private bool WasPressed(KeyboardState cur, Keys k)
        {
            return cur.IsKeyDown(k) && !_prevKeys.IsKeyDown(k);
        }

        private void DrawBox(int x, int y, int w, int h, Color fill, Color border)
        {
            _sb.Draw(_pixel, new Rectangle(x, y, w, h), fill);
            if (border.A > 0)
            {
                _sb.Draw(_pixel, new Rectangle(x, y, w, 1), border);
                _sb.Draw(_pixel, new Rectangle(x, y + h - 1, w, 1), border);
                _sb.Draw(_pixel, new Rectangle(x, y, 1, h), border);
                _sb.Draw(_pixel, new Rectangle(x + w - 1, y, 1, h), border);
            }
        }

        private static int MeasureWidth(string text, int scale)
        {
            return string.IsNullOrEmpty(text) ? 0 : text.Length * (CharW + 1) * scale;
        }

        private void DrawText(string text, int x, int y, int scale, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            int cx = x;
            int step = (CharW + 1) * scale;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= 'a' && ch <= 'z') ch = (char)(ch - 32); // crisp uppercase bitmap font
                int idx = ch - FirstChar;
                if (idx >= 0 && idx <= (LastChar - FirstChar))
                {
                    int col = idx % AtlasCols;
                    int row = idx / AtlasCols;
                    Rectangle src = new Rectangle(col * (CharW + 1), row * (CharH + 1), CharW, CharH);
                    Rectangle dst = new Rectangle(cx, y, CharW * scale, CharH * scale);
                    _sb.Draw(_fontAtlas, dst, src, color);
                }
                cx += step;
            }
        }

        public static Texture2D BuildBitmapFontAtlas(GraphicsDevice gd)
        {
            int rows = ((LastChar - FirstChar + 1) + AtlasCols - 1) / AtlasCols;
            int w = AtlasCols * (CharW + 1);
            int h = rows * (CharH + 1);
            Color[] pixels = new Color[w * h];

            for (int c = FirstChar; c <= LastChar; c++)
            {
                byte[] glyph = GetGlyph5x7((char)c);
                if (glyph == null) continue;
                int idx = c - FirstChar;
                int ox = (idx % AtlasCols) * (CharW + 1);
                int oy = (idx / AtlasCols) * (CharH + 1);
                for (int gy = 0; gy < CharH; gy++)
                {
                    byte rowBits = glyph[gy];
                    for (int gx = 0; gx < CharW; gx++)
                    {
                        if ((rowBits & (1 << (4 - gx))) != 0)
                            pixels[(oy + gy) * w + (ox + gx)] = Color.White;
                    }
                }
            }

            Texture2D atlas = new Texture2D(gd, w, h);
            atlas.SetData(pixels);
            return atlas;
        }

        // Compact 5x7 uppercase ASCII bitmap font (each byte = 5-bit row)
        public static byte[] GetGlyph5x7(char c)
        {
            switch (c)
            {
                case 'A': return new byte[] { 0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11 };
                case 'B': return new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E };
                case 'C': return new byte[] { 0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E };
                case 'D': return new byte[] { 0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C };
                case 'E': return new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F };
                case 'F': return new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10 };
                case 'G': return new byte[] { 0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0E };
                case 'H': return new byte[] { 0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11 };
                case 'I': return new byte[] { 0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E };
                case 'J': return new byte[] { 0x07, 0x02, 0x02, 0x02, 0x12, 0x12, 0x0C };
                case 'K': return new byte[] { 0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11 };
                case 'L': return new byte[] { 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F };
                case 'M': return new byte[] { 0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11 };
                case 'N': return new byte[] { 0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11 };
                case 'O': return new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E };
                case 'P': return new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10 };
                case 'Q': return new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D };
                case 'R': return new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11 };
                case 'S': return new byte[] { 0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E };
                case 'T': return new byte[] { 0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 };
                case 'U': return new byte[] { 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E };
                case 'V': return new byte[] { 0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04 };
                case 'W': return new byte[] { 0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11 };
                case 'X': return new byte[] { 0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11 };
                case 'Y': return new byte[] { 0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04 };
                case 'Z': return new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F };
                case '0': return new byte[] { 0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E };
                case '1': return new byte[] { 0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E };
                case '2': return new byte[] { 0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F };
                case '3': return new byte[] { 0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E };
                case '4': return new byte[] { 0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02 };
                case '5': return new byte[] { 0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E };
                case '6': return new byte[] { 0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E };
                case '7': return new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08 };
                case '8': return new byte[] { 0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E };
                case '9': return new byte[] { 0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C };
                case '.': return new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C };
                case ',': return new byte[] { 0x00, 0x00, 0x00, 0x00, 0x04, 0x04, 0x08 };
                case ':': return new byte[] { 0x00, 0x0C, 0x0C, 0x00, 0x0C, 0x0C, 0x00 };
                case ';': return new byte[] { 0x00, 0x0C, 0x0C, 0x00, 0x04, 0x04, 0x08 };
                case '-': return new byte[] { 0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00 };
                case '+': return new byte[] { 0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00 };
                case '=': return new byte[] { 0x00, 0x00, 0x1F, 0x00, 0x1F, 0x00, 0x00 };
                case '/': return new byte[] { 0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10 };
                case '|': return new byte[] { 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 };
                case '%': return new byte[] { 0x18, 0x19, 0x02, 0x04, 0x08, 0x13, 0x03 };
                case '(': return new byte[] { 0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02 };
                case ')': return new byte[] { 0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08 };
                case '[': return new byte[] { 0x0E, 0x08, 0x08, 0x08, 0x08, 0x08, 0x0E };
                case ']': return new byte[] { 0x0E, 0x02, 0x02, 0x02, 0x02, 0x02, 0x0E };
                case '>': return new byte[] { 0x10, 0x08, 0x04, 0x02, 0x04, 0x08, 0x10 };
                case '<': return new byte[] { 0x02, 0x04, 0x08, 0x10, 0x08, 0x04, 0x02 };
                case '!': return new byte[] { 0x04, 0x04, 0x04, 0x04, 0x04, 0x00, 0x04 };
                case '_': return new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F };
                default:  return null;
            }
        }

        public void Dispose()
        {
            if (_fontAtlas != null) { try { _fontAtlas.Dispose(); } catch { } _fontAtlas = null; }
            if (_pixel != null) { try { _pixel.Dispose(); } catch { } _pixel = null; }
            if (_sb != null) { try { _sb.Dispose(); } catch { } _sb = null; }
        }
    }
}
