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
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;

namespace UnderrailPerf.Core
{
    public sealed class ModConfig
    {
        // [General]
        public bool Enabled = true;
        public bool ShowStartupBanner = true;
        public bool LogVerbose = false;
        public string Preset = "Revitalized";

        // [Performance]
        public bool ForceHiDefProfile = true;
        public bool UnlockFps = true;
        public int TargetFps = 144;
        public bool VSync = false;
        public bool NormalizeCameraScroll = true;
        public float CameraScrollScale = 1.00f;
        public bool OptimizeSpriteBatchEffects = true;
        public bool UseGpuDynamicVertexBuffers = true;
        public bool RemoveReach2048Cap = true;
        public bool HighPrecisionTimer = true;
        public bool LowLatencyGc = true;
        public bool EnablePreciseFramePacer = true;
        public bool CacheTextureReadbacks = true;

        // [Camera] (High-FPS Modern Camera: Smooth Inertia, 1:1 MMB Grab-Drag, Smooth Continuous Zoom)
        public bool SmoothCamera = true;
        public float CameraSmoothness = 14.0f;
        public bool ModernMmbDrag = true;
        public float MmbDragSpeed = 1.00f;
        public bool EnableSmoothZoom = true;
        public int ZoomWheelMode = 1; // 0 = Off, 1 = Ctrl+Wheel, 2 = Free Wheel
        public float ZoomMin = 0.85f;
        public float ZoomMax = 3.00f;
        public float ZoomSpeed = 0.16f;

        // [Graphics]
        public bool EnablePostProcessing = true;
        public float RenderScale = 1.0f;
        public bool EnableBloom = true;
        public float BloomThreshold = 0.66f;
        public float BloomSoftKnee = 0.38f;
        public float BloomIntensity = 0.38f;
        public float BloomWideIntensity = 0.34f;
        public float BloomRadius = 1.35f;

        public bool EnableFxaa = true;
        public int AntiAliasingMode = 2; // 0 = Off, 1 = FXAA Fast, 2 = FXAA 3.11 HQ, 3 = SMAA-Edge (Iso)
        public float FxaaStrength = 0.55f;

        public bool EnableToneMapping = true;
        public float Exposure = 1.06f;
        public float Contrast = 1.08f;
        public float Saturation = 1.04f;
        public float Vibrance = 0.22f;
        public float Gamma = 1.00f;
        public float AtmosphereStrength = 0.28f;

        public bool EnableLightHaze = true;
        public float LightHazeStrength = 0.14f;

        public bool EnableSharpening = true;
        public float SharpenStrength = 0.50f;
        public float LocalClarity = 0.12f;
        public float ContactShadowStrength = 0.32f;
        public float LampFlickerStrength = 0.22f;

        public bool EnableVignette = true;
        public float VignetteIntensity = 0.22f;
        public float VignetteSmoothness = 0.65f;

        public float FilmGrainStrength = 0.015f;
        public bool EnableAntiBandingDither = true;

        // [WorldShader] (Degrau 2: SM 3.0 LocaleOmniShader replacement)
        public bool EnableWorldShader = true;
        public float WorldBumpStrength = 0.85f;
        public float WorldSpecularStrength = 0.34f;
        public float WorldReliefDepth = 0.28f;
        public float WorldLightingContrast = 0.18f;
        public bool SmoothWorldFog = true;
        public bool SmoothWorldDither = true;

        // [Optics] (Degrau 3: SM 3.0 Nightvision & Electronic Camera shaders)
        public bool EnableNightvisionShader = true;
        public bool NvgWhitePhosphor = false;
        public float NvgGain = 1.15f;
        public float NvgBumpStrength = 0.75f;
        public float NvgGrainStrength = 0.55f;
        public float NvgScanlineStrength = 0.16f;
        public bool EnableCameraShader = true;
        public float CameraScanlineStrength = 0.24f;
        public float CameraNoiseStrength = 0.10f;
        public int CameraTintMode = 0; // 0 = Green CCTV, 1 = Security Cyan, 2 = Amber CRT

        // [Assets]
        public bool EnableHdTextureOverrides = true;
        public bool HdTextureLinearFilter = true;
        public bool EnableShaderOverrides = true;
        public bool CacheAlphaMasks = true;

        // [UiScale] (Independent Per-Element GPU UI Scaling, 0.50..2.00 + Draggable Inventory Windows)
        public bool EnableUiScaling = true;
        public bool DraggableInventoryWindows = true;
        public float UiScalePortraits = 1.00f;
        public float UiScaleActionBar = 1.00f;
        public float UiScaleCombatLog = 1.00f;
        public float UiScaleSystemMenu = 1.00f;
        public float UiScaleCombatControls = 1.00f;
        public float UiScaleWindows = 1.00f;
        public float UiScaleDialog = 1.00f;
        public float UiScaleTooltips = 1.00f;

        // [Overlay]
        public bool ShowPerfHudOnStart = true;
        public int HudScale = 2;

        public string FilePath { get; private set; }

        public static ModConfig Load(string path)
        {
            var cfg = new ModConfig { FilePath = path };
            if (!File.Exists(path))
            {
                cfg.Save(path);
                return cfg;
            }

            string section = "";
            foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#"))
                    continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                cfg.ApplyKeyValue(section, key, val);
            }
            cfg.ClampValues();
            return cfg;
        }

        public Vector3 GetShadowTintVector()
        {
            if (string.Equals(Preset, "Ultra Realistic", StringComparison.OrdinalIgnoreCase))
                return new Vector3(0.93f, 0.96f, 1.04f);
            if (string.Equals(Preset, "Metro Noir", StringComparison.OrdinalIgnoreCase))
                return new Vector3(0.84f, 0.96f, 1.14f);
            if (string.Equals(Preset, "Neon Psi", StringComparison.OrdinalIgnoreCase))
                return new Vector3(0.90f, 0.92f, 1.16f);
            return new Vector3(0.91f, 0.98f, 1.09f);
        }

        public Vector3 GetHighlightTintVector()
        {
            if (string.Equals(Preset, "Ultra Realistic", StringComparison.OrdinalIgnoreCase))
                return new Vector3(1.04f, 1.01f, 0.96f);
            if (string.Equals(Preset, "Metro Noir", StringComparison.OrdinalIgnoreCase))
                return new Vector3(1.10f, 1.00f, 0.88f);
            if (string.Equals(Preset, "Neon Psi", StringComparison.OrdinalIgnoreCase))
                return new Vector3(1.04f, 1.06f, 1.02f);
            return new Vector3(1.07f, 1.01f, 0.93f);
        }

        public void ApplyPreset(string presetName)
        {
            Preset = presetName;
            if (string.Equals(presetName, "Vanilla", StringComparison.OrdinalIgnoreCase))
            {
                EnablePostProcessing = false;
                EnableBloom = false;
                EnableFxaa = false;
                AntiAliasingMode = 0;
                EnableToneMapping = false;
                EnableLightHaze = false;
                EnableSharpening = false;
                LocalClarity = 0.0f;
                ContactShadowStrength = 0.0f;
                LampFlickerStrength = 0.0f;
                EnableVignette = false;
                FilmGrainStrength = 0.0f;
                EnableAntiBandingDither = false;
                EnableWorldShader = false;
                SmoothWorldFog = false;
                SmoothWorldDither = false;
                EnableNightvisionShader = false;
                EnableCameraShader = false;
            }
            else if (string.Equals(presetName, "Ultra Realistic", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(presetName, "Photorealistic", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(presetName, "Realistic", StringComparison.OrdinalIgnoreCase))
            {
                Preset = "Ultra Realistic";
                EnablePostProcessing = true;
                // Physically restrained optics: only genuinely bright lamps, terminals & fire emit soft natural halation
                EnableBloom = true;
                BloomThreshold = 0.72f;
                BloomSoftKnee = 0.42f;
                BloomIntensity = 0.28f;
                BloomWideIntensity = 0.30f;
                BloomRadius = 1.50f;
                // FXAA 3.11 Quality smooths isometric diagonal railings, pipes & silhouettes cleanly
                EnableFxaa = true;
                AntiAliasingMode = 2;
                FxaaStrength = 0.75f;
                // Natural photometric grading: grounded concrete/steel saturation + realistic tungsten/ambient balance
                EnableToneMapping = true;
                Exposure = 1.05f;
                Contrast = 1.11f;
                Saturation = 0.94f;
                Vibrance = 0.16f;
                Gamma = 0.98f;
                AtmosphereStrength = 0.24f;
                EnableLightHaze = true;
                LightHazeStrength = 0.16f;
                // Tactile material clarity + CAS + Degrau 4 Contact Shadows & subtle organic lamp flicker
                EnableSharpening = true;
                SharpenStrength = 0.55f;
                LocalClarity = 0.38f;
                ContactShadowStrength = 0.55f;
                LampFlickerStrength = 0.28f;
                EnableVignette = true;
                VignetteIntensity = 0.20f;
                VignetteSmoothness = 0.78f;
                FilmGrainStrength = 0.014f;
                EnableAntiBandingDither = true;
                // Deep 2D micro-relief, crevice micro-AO & damp metallic/concrete specular sheen
                EnableWorldShader = true;
                WorldBumpStrength = 1.25f;
                WorldSpecularStrength = 0.48f;
                WorldReliefDepth = 0.42f;
                WorldLightingContrast = 0.24f;
                SmoothWorldFog = true;
                SmoothWorldDither = true;
                // Realistic military White Phosphor NVG & crisp Green CCTV optics
                EnableNightvisionShader = true;
                NvgWhitePhosphor = true;
                NvgGain = 1.16f;
                NvgBumpStrength = 0.95f;
                NvgGrainStrength = 0.45f;
                NvgScanlineStrength = 0.12f;
                EnableCameraShader = true;
                CameraScanlineStrength = 0.20f;
                CameraNoiseStrength = 0.08f;
                CameraTintMode = 0;
            }
            else if (string.Equals(presetName, "Crisp HD", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(presetName, "Crisp", StringComparison.OrdinalIgnoreCase))
            {
                Preset = "Crisp HD";
                EnablePostProcessing = true;
                EnableBloom = true;
                BloomThreshold = 0.78f;
                BloomSoftKnee = 0.25f;
                BloomIntensity = 0.22f;
                BloomWideIntensity = 0.12f;
                BloomRadius = 1.10f;
                EnableFxaa = true;
                AntiAliasingMode = 3; // SMAA-Edge Iso preserves razor-sharp pixel art interiors
                FxaaStrength = 0.50f;
                EnableToneMapping = true;
                Exposure = 1.02f;
                Contrast = 1.05f;
                Saturation = 1.02f;
                Vibrance = 0.14f;
                Gamma = 1.00f;
                AtmosphereStrength = 0.10f;
                EnableLightHaze = false;
                LightHazeStrength = 0.0f;
                EnableSharpening = true;
                SharpenStrength = 0.70f;
                LocalClarity = 0.18f;
                ContactShadowStrength = 0.15f;
                LampFlickerStrength = 0.0f;
                EnableVignette = false;
                VignetteIntensity = 0.0f;
                FilmGrainStrength = 0.0f;
                EnableAntiBandingDither = true;
                EnableWorldShader = true;
                WorldBumpStrength = 0.55f;
                WorldSpecularStrength = 0.20f;
                WorldReliefDepth = 0.20f;
                WorldLightingContrast = 0.10f;
                SmoothWorldFog = true;
                SmoothWorldDither = true;
                EnableNightvisionShader = true;
                NvgWhitePhosphor = false;
                NvgGain = 1.12f;
                NvgBumpStrength = 0.60f;
                NvgGrainStrength = 0.35f;
                NvgScanlineStrength = 0.08f;
                EnableCameraShader = true;
                CameraScanlineStrength = 0.14f;
                CameraNoiseStrength = 0.05f;
                CameraTintMode = 0;
            }
            else if (string.Equals(presetName, "Metro Noir", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(presetName, "Cinematic", StringComparison.OrdinalIgnoreCase))
            {
                Preset = "Metro Noir";
                EnablePostProcessing = true;
                EnableBloom = true;
                BloomThreshold = 0.58f;
                BloomSoftKnee = 0.45f;
                BloomIntensity = 0.46f;
                BloomWideIntensity = 0.52f;
                BloomRadius = 1.65f;
                EnableFxaa = true;
                AntiAliasingMode = 2;
                FxaaStrength = 0.60f;
                EnableToneMapping = true;
                Exposure = 1.08f;
                Contrast = 1.15f;
                Saturation = 1.02f;
                Vibrance = 0.28f;
                Gamma = 1.00f;
                AtmosphereStrength = 0.48f;
                EnableLightHaze = true;
                LightHazeStrength = 0.26f;
                EnableSharpening = true;
                SharpenStrength = 0.45f;
                LocalClarity = 0.24f;
                ContactShadowStrength = 0.45f;
                LampFlickerStrength = 0.40f;
                EnableVignette = true;
                VignetteIntensity = 0.34f;
                VignetteSmoothness = 0.72f;
                FilmGrainStrength = 0.032f;
                EnableAntiBandingDither = true;
                EnableWorldShader = true;
                WorldBumpStrength = 1.15f;
                WorldSpecularStrength = 0.44f;
                WorldReliefDepth = 0.36f;
                WorldLightingContrast = 0.26f;
                SmoothWorldFog = true;
                SmoothWorldDither = true;
                EnableNightvisionShader = true;
                NvgWhitePhosphor = false;
                NvgGain = 1.20f;
                NvgBumpStrength = 0.90f;
                NvgGrainStrength = 0.65f;
                NvgScanlineStrength = 0.22f;
                EnableCameraShader = true;
                CameraScanlineStrength = 0.30f;
                CameraNoiseStrength = 0.14f;
                CameraTintMode = 2; // Industrial Amber CRT
            }
            else if (string.Equals(presetName, "Neon Psi", StringComparison.OrdinalIgnoreCase))
            {
                Preset = "Neon Psi";
                EnablePostProcessing = true;
                EnableBloom = true;
                BloomThreshold = 0.54f;
                BloomSoftKnee = 0.48f;
                BloomIntensity = 0.58f;
                BloomWideIntensity = 0.48f;
                BloomRadius = 1.55f;
                EnableFxaa = true;
                AntiAliasingMode = 2;
                FxaaStrength = 0.50f;
                EnableToneMapping = true;
                Exposure = 1.07f;
                Contrast = 1.10f;
                Saturation = 1.08f;
                Vibrance = 0.42f;
                Gamma = 1.00f;
                AtmosphereStrength = 0.35f;
                EnableLightHaze = true;
                LightHazeStrength = 0.20f;
                EnableSharpening = true;
                SharpenStrength = 0.55f;
                LocalClarity = 0.18f;
                ContactShadowStrength = 0.28f;
                LampFlickerStrength = 0.30f;
                EnableVignette = true;
                VignetteIntensity = 0.24f;
                VignetteSmoothness = 0.65f;
                FilmGrainStrength = 0.015f;
                EnableAntiBandingDither = true;
                EnableWorldShader = true;
                WorldBumpStrength = 0.85f;
                WorldSpecularStrength = 0.50f;
                WorldReliefDepth = 0.26f;
                WorldLightingContrast = 0.20f;
                SmoothWorldFog = true;
                SmoothWorldDither = true;
                EnableNightvisionShader = true;
                NvgWhitePhosphor = true; // Tactical White/Cyan Phosphor
                NvgGain = 1.18f;
                NvgBumpStrength = 0.80f;
                NvgGrainStrength = 0.48f;
                NvgScanlineStrength = 0.18f;
                EnableCameraShader = true;
                CameraScanlineStrength = 0.24f;
                CameraNoiseStrength = 0.10f;
                CameraTintMode = 1; // Security Cyan
            }
            else // Revitalized (Default)
            {
                Preset = "Revitalized";
                EnablePostProcessing = true;
                EnableBloom = true;
                BloomThreshold = 0.66f;
                BloomSoftKnee = 0.38f;
                BloomIntensity = 0.38f;
                BloomWideIntensity = 0.34f;
                BloomRadius = 1.35f;
                EnableFxaa = true;
                AntiAliasingMode = 2;
                FxaaStrength = 0.55f;
                EnableToneMapping = true;
                Exposure = 1.06f;
                Contrast = 1.08f;
                Saturation = 1.04f;
                Vibrance = 0.22f;
                Gamma = 1.00f;
                AtmosphereStrength = 0.28f;
                EnableLightHaze = true;
                LightHazeStrength = 0.14f;
                EnableSharpening = true;
                SharpenStrength = 0.50f;
                LocalClarity = 0.12f;
                ContactShadowStrength = 0.32f;
                LampFlickerStrength = 0.22f;
                EnableVignette = true;
                VignetteIntensity = 0.22f;
                VignetteSmoothness = 0.65f;
                FilmGrainStrength = 0.015f;
                EnableAntiBandingDither = true;
                EnableWorldShader = true;
                WorldBumpStrength = 0.85f;
                WorldSpecularStrength = 0.34f;
                WorldReliefDepth = 0.28f;
                WorldLightingContrast = 0.18f;
                SmoothWorldFog = true;
                SmoothWorldDither = true;
                EnableNightvisionShader = true;
                NvgWhitePhosphor = false;
                NvgGain = 1.15f;
                NvgBumpStrength = 0.75f;
                NvgGrainStrength = 0.55f;
                NvgScanlineStrength = 0.16f;
                EnableCameraShader = true;
                CameraScanlineStrength = 0.24f;
                CameraNoiseStrength = 0.10f;
                CameraTintMode = 0; // Tactical Green CCTV
            }
            ClampValues();
        }

        public void CyclePreset(int dir = 1)
        {
            string[] order = { "Revitalized", "Ultra Realistic", "Metro Noir", "Neon Psi", "Crisp HD", "Vanilla" };
            int idx = Array.FindIndex(order, p => string.Equals(p, Preset, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) idx = 0;
            int step = dir < 0 ? -1 : 1;
            ApplyPreset(order[(idx + step + order.Length) % order.Length]);
        }

        public void ClampValues()
        {
            TargetFps = Math.Max(0, Math.Min(1000, TargetFps));
            CameraScrollScale = Clamp(CameraScrollScale, 0.20f, 2.50f);
            CameraSmoothness = Clamp(CameraSmoothness, 4.0f, 35.0f);
            MmbDragSpeed = Clamp(MmbDragSpeed, 0.40f, 2.50f);
            ZoomWheelMode = Math.Max(0, Math.Min(2, ZoomWheelMode));
            ZoomMin = Clamp(ZoomMin, 0.70f, 1.00f);
            ZoomMax = Clamp(ZoomMax, 1.00f, 3.00f);
            ZoomSpeed = Clamp(ZoomSpeed, 0.05f, 0.40f);
            RenderScale = Clamp(RenderScale, 0.5f, 2.0f);
            BloomThreshold = Clamp(BloomThreshold, 0.05f, 1.0f);
            BloomSoftKnee = Clamp(BloomSoftKnee, 0.0f, 1.0f);
            BloomIntensity = Clamp(BloomIntensity, 0.0f, 2.5f);
            BloomWideIntensity = Clamp(BloomWideIntensity, 0.0f, 2.5f);
            BloomRadius = Clamp(BloomRadius, 0.25f, 4.0f);
            AntiAliasingMode = Math.Max(0, Math.Min(3, AntiAliasingMode));
            FxaaStrength = Clamp(FxaaStrength, 0.0f, 1.0f);
            Exposure = Clamp(Exposure, 0.5f, 2.0f);
            Contrast = Clamp(Contrast, 0.5f, 2.0f);
            Saturation = Clamp(Saturation, 0.0f, 2.0f);
            Vibrance = Clamp(Vibrance, -0.5f, 1.0f);
            Gamma = Clamp(Gamma, 0.5f, 2.2f);
            AtmosphereStrength = Clamp(AtmosphereStrength, 0.0f, 1.0f);
            LightHazeStrength = Clamp(LightHazeStrength, 0.0f, 1.0f);
            SharpenStrength = Clamp(SharpenStrength, 0.0f, 1.5f);
            LocalClarity = Clamp(LocalClarity, 0.0f, 1.0f);
            ContactShadowStrength = Clamp(ContactShadowStrength, 0.0f, 1.0f);
            LampFlickerStrength = Clamp(LampFlickerStrength, 0.0f, 1.0f);
            VignetteIntensity = Clamp(VignetteIntensity, 0.0f, 1.0f);
            VignetteSmoothness = Clamp(VignetteSmoothness, 0.1f, 1.5f);
            FilmGrainStrength = Clamp(FilmGrainStrength, 0.0f, 0.12f);
            WorldBumpStrength = Clamp(WorldBumpStrength, 0.0f, 2.5f);
            WorldSpecularStrength = Clamp(WorldSpecularStrength, 0.0f, 1.2f);
            WorldReliefDepth = Clamp(WorldReliefDepth, 0.0f, 1.0f);
            WorldLightingContrast = Clamp(WorldLightingContrast, 0.0f, 0.6f);
            NvgGain = Clamp(NvgGain, 0.6f, 2.0f);
            NvgBumpStrength = Clamp(NvgBumpStrength, 0.0f, 2.0f);
            NvgGrainStrength = Clamp(NvgGrainStrength, 0.0f, 1.2f);
            NvgScanlineStrength = Clamp(NvgScanlineStrength, 0.0f, 0.6f);
            CameraScanlineStrength = Clamp(CameraScanlineStrength, 0.0f, 0.6f);
            CameraNoiseStrength = Clamp(CameraNoiseStrength, 0.0f, 0.4f);
            CameraTintMode = Math.Max(0, Math.Min(2, CameraTintMode));
            UiScalePortraits = Clamp(UiScalePortraits, 0.50f, 2.00f);
            UiScaleActionBar = Clamp(UiScaleActionBar, 0.50f, 2.00f);
            UiScaleCombatLog = Clamp(UiScaleCombatLog, 0.50f, 2.00f);
            UiScaleSystemMenu = Clamp(UiScaleSystemMenu, 0.50f, 2.00f);
            UiScaleCombatControls = Clamp(UiScaleCombatControls, 0.50f, 2.00f);
            UiScaleWindows = Clamp(UiScaleWindows, 0.50f, 1.80f);
            UiScaleDialog = Clamp(UiScaleDialog, 0.50f, 1.80f);
            UiScaleTooltips = Clamp(UiScaleTooltips, 0.50f, 2.00f);
            HudScale = Math.Max(1, Math.Min(4, HudScale));
        }

        public void Save(string path = null)
        {
            string target = path ?? FilePath;
            if (string.IsNullOrEmpty(target)) return;
            FilePath = target;

            var sb = new StringBuilder();
            sb.AppendLine("; UnderrailPerf Configuration (INS Menu | HOME Toggle FX | F11 Reload Shaders | END Perf HUD)");
            sb.AppendLine("[General]");
            sb.AppendLine("Enabled=" + BoolStr(Enabled));
            sb.AppendLine("ShowStartupBanner=" + BoolStr(ShowStartupBanner));
            sb.AppendLine("LogVerbose=" + BoolStr(LogVerbose));
            sb.AppendLine("Preset=" + Preset);
            sb.AppendLine();
            sb.AppendLine("[Performance]");
            sb.AppendLine("ForceHiDefProfile=" + BoolStr(ForceHiDefProfile));
            sb.AppendLine("UnlockFps=" + BoolStr(UnlockFps));
            sb.AppendLine("TargetFps=" + TargetFps.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("VSync=" + BoolStr(VSync));
            sb.AppendLine("NormalizeCameraScroll=" + BoolStr(NormalizeCameraScroll));
            sb.AppendLine("CameraScrollScale=" + Fmt(CameraScrollScale));
            sb.AppendLine("OptimizeSpriteBatchEffects=" + BoolStr(OptimizeSpriteBatchEffects));
            sb.AppendLine("UseGpuDynamicVertexBuffers=" + BoolStr(UseGpuDynamicVertexBuffers));
            sb.AppendLine("RemoveReach2048Cap=" + BoolStr(RemoveReach2048Cap));
            sb.AppendLine("HighPrecisionTimer=" + BoolStr(HighPrecisionTimer));
            sb.AppendLine("LowLatencyGc=" + BoolStr(LowLatencyGc));
            sb.AppendLine("EnablePreciseFramePacer=" + BoolStr(EnablePreciseFramePacer));
            sb.AppendLine("CacheTextureReadbacks=" + BoolStr(CacheTextureReadbacks));
            sb.AppendLine();
            sb.AppendLine("[Camera]");
            sb.AppendLine("SmoothCamera=" + BoolStr(SmoothCamera));
            sb.AppendLine("CameraSmoothness=" + Fmt(CameraSmoothness));
            sb.AppendLine("ModernMmbDrag=" + BoolStr(ModernMmbDrag));
            sb.AppendLine("MmbDragSpeed=" + Fmt(MmbDragSpeed));
            sb.AppendLine("EnableSmoothZoom=" + BoolStr(EnableSmoothZoom));
            sb.AppendLine("ZoomWheelMode=" + ZoomWheelMode.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("ZoomMin=" + Fmt(ZoomMin));
            sb.AppendLine("ZoomMax=" + Fmt(ZoomMax));
            sb.AppendLine("ZoomSpeed=" + Fmt(ZoomSpeed));
            sb.AppendLine();
            sb.AppendLine("[Graphics]");
            sb.AppendLine("EnablePostProcessing=" + BoolStr(EnablePostProcessing));
            sb.AppendLine("RenderScale=" + Fmt(RenderScale));
            sb.AppendLine("EnableBloom=" + BoolStr(EnableBloom));
            sb.AppendLine("BloomThreshold=" + Fmt(BloomThreshold));
            sb.AppendLine("BloomSoftKnee=" + Fmt(BloomSoftKnee));
            sb.AppendLine("BloomIntensity=" + Fmt(BloomIntensity));
            sb.AppendLine("BloomWideIntensity=" + Fmt(BloomWideIntensity));
            sb.AppendLine("BloomRadius=" + Fmt(BloomRadius));
            sb.AppendLine("EnableFxaa=" + BoolStr(EnableFxaa));
            sb.AppendLine("AntiAliasingMode=" + AntiAliasingMode.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("FxaaStrength=" + Fmt(FxaaStrength));
            sb.AppendLine("EnableToneMapping=" + BoolStr(EnableToneMapping));
            sb.AppendLine("Exposure=" + Fmt(Exposure));
            sb.AppendLine("Contrast=" + Fmt(Contrast));
            sb.AppendLine("Saturation=" + Fmt(Saturation));
            sb.AppendLine("Vibrance=" + Fmt(Vibrance));
            sb.AppendLine("Gamma=" + Fmt(Gamma));
            sb.AppendLine("AtmosphereStrength=" + Fmt(AtmosphereStrength));
            sb.AppendLine("EnableLightHaze=" + BoolStr(EnableLightHaze));
            sb.AppendLine("LightHazeStrength=" + Fmt(LightHazeStrength));
            sb.AppendLine("EnableSharpening=" + BoolStr(EnableSharpening));
            sb.AppendLine("SharpenStrength=" + Fmt(SharpenStrength));
            sb.AppendLine("LocalClarity=" + Fmt(LocalClarity));
            sb.AppendLine("ContactShadowStrength=" + Fmt(ContactShadowStrength));
            sb.AppendLine("LampFlickerStrength=" + Fmt(LampFlickerStrength));
            sb.AppendLine("EnableVignette=" + BoolStr(EnableVignette));
            sb.AppendLine("VignetteIntensity=" + Fmt(VignetteIntensity));
            sb.AppendLine("VignetteSmoothness=" + Fmt(VignetteSmoothness));
            sb.AppendLine("FilmGrainStrength=" + Fmt(FilmGrainStrength));
            sb.AppendLine("EnableAntiBandingDither=" + BoolStr(EnableAntiBandingDither));
            sb.AppendLine();
            sb.AppendLine("[WorldShader]");
            sb.AppendLine("EnableWorldShader=" + BoolStr(EnableWorldShader));
            sb.AppendLine("WorldBumpStrength=" + Fmt(WorldBumpStrength));
            sb.AppendLine("WorldSpecularStrength=" + Fmt(WorldSpecularStrength));
            sb.AppendLine("WorldReliefDepth=" + Fmt(WorldReliefDepth));
            sb.AppendLine("WorldLightingContrast=" + Fmt(WorldLightingContrast));
            sb.AppendLine("SmoothWorldFog=" + BoolStr(SmoothWorldFog));
            sb.AppendLine("SmoothWorldDither=" + BoolStr(SmoothWorldDither));
            sb.AppendLine();
            sb.AppendLine("[Optics]");
            sb.AppendLine("EnableNightvisionShader=" + BoolStr(EnableNightvisionShader));
            sb.AppendLine("NvgWhitePhosphor=" + BoolStr(NvgWhitePhosphor));
            sb.AppendLine("NvgGain=" + Fmt(NvgGain));
            sb.AppendLine("NvgBumpStrength=" + Fmt(NvgBumpStrength));
            sb.AppendLine("NvgGrainStrength=" + Fmt(NvgGrainStrength));
            sb.AppendLine("NvgScanlineStrength=" + Fmt(NvgScanlineStrength));
            sb.AppendLine("EnableCameraShader=" + BoolStr(EnableCameraShader));
            sb.AppendLine("CameraScanlineStrength=" + Fmt(CameraScanlineStrength));
            sb.AppendLine("CameraNoiseStrength=" + Fmt(CameraNoiseStrength));
            sb.AppendLine("CameraTintMode=" + CameraTintMode.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("[Assets]");
            sb.AppendLine("EnableHdTextureOverrides=" + BoolStr(EnableHdTextureOverrides));
            sb.AppendLine("HdTextureLinearFilter=" + BoolStr(HdTextureLinearFilter));
            sb.AppendLine("EnableShaderOverrides=" + BoolStr(EnableShaderOverrides));
            sb.AppendLine("CacheAlphaMasks=" + BoolStr(CacheAlphaMasks));
            sb.AppendLine();
            sb.AppendLine("[UiScale]");
            sb.AppendLine("EnableUiScaling=" + BoolStr(EnableUiScaling));
            sb.AppendLine("DraggableInventoryWindows=" + BoolStr(DraggableInventoryWindows));
            sb.AppendLine("UiScalePortraits=" + Fmt(UiScalePortraits));
            sb.AppendLine("UiScaleActionBar=" + Fmt(UiScaleActionBar));
            sb.AppendLine("UiScaleCombatLog=" + Fmt(UiScaleCombatLog));
            sb.AppendLine("UiScaleSystemMenu=" + Fmt(UiScaleSystemMenu));
            sb.AppendLine("UiScaleCombatControls=" + Fmt(UiScaleCombatControls));
            sb.AppendLine("UiScaleWindows=" + Fmt(UiScaleWindows));
            sb.AppendLine("UiScaleDialog=" + Fmt(UiScaleDialog));
            sb.AppendLine("UiScaleTooltips=" + Fmt(UiScaleTooltips));
            sb.AppendLine();
            sb.AppendLine("[Overlay]");
            sb.AppendLine("ShowPerfHudOnStart=" + BoolStr(ShowPerfHudOnStart));
            sb.AppendLine("HudScale=" + HudScale.ToString(CultureInfo.InvariantCulture));

            try
            {
                string dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(target, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Failed to save INI config: " + ex.Message);
            }
        }

        private void ApplyKeyValue(string section, string key, string val)
        {
            switch (key.ToLowerInvariant())
            {
                case "enabled": Enabled = ParseBool(val, Enabled); break;
                case "showstartupbanner": ShowStartupBanner = ParseBool(val, ShowStartupBanner); break;
                case "logverbose": LogVerbose = ParseBool(val, LogVerbose); break;
                case "preset": Preset = val; break;
                case "forcehidefprofile": ForceHiDefProfile = ParseBool(val, ForceHiDefProfile); break;
                case "unlockfps": UnlockFps = ParseBool(val, UnlockFps); break;
                case "targetfps": TargetFps = ParseInt(val, TargetFps); break;
                case "vsync": VSync = ParseBool(val, VSync); break;
                case "normalizecamerascroll": NormalizeCameraScroll = ParseBool(val, NormalizeCameraScroll); break;
                case "camerascrollscale": CameraScrollScale = ParseFloat(val, CameraScrollScale); break;
                case "smoothcamera": SmoothCamera = ParseBool(val, SmoothCamera); break;
                case "camerasmoothness": CameraSmoothness = ParseFloat(val, CameraSmoothness); break;
                case "modernmmbdrag": ModernMmbDrag = ParseBool(val, ModernMmbDrag); break;
                case "mmbdragspeed": MmbDragSpeed = ParseFloat(val, MmbDragSpeed); break;
                case "enablesmoothzoom": EnableSmoothZoom = ParseBool(val, EnableSmoothZoom); break;
                case "zoomwheelmode": ZoomWheelMode = ParseInt(val, ZoomWheelMode); break;
                case "zoommin": ZoomMin = ParseFloat(val, ZoomMin); break;
                case "zoommax": ZoomMax = ParseFloat(val, ZoomMax); break;
                case "zoomspeed": ZoomSpeed = ParseFloat(val, ZoomSpeed); break;
                case "optimizespritebatcheffects": OptimizeSpriteBatchEffects = ParseBool(val, OptimizeSpriteBatchEffects); break;
                case "usegpudynamicvertexbuffers": UseGpuDynamicVertexBuffers = ParseBool(val, UseGpuDynamicVertexBuffers); break;
                case "removereach2048cap": RemoveReach2048Cap = ParseBool(val, RemoveReach2048Cap); break;
                case "highprecisiontimer": HighPrecisionTimer = ParseBool(val, HighPrecisionTimer); break;
                case "lowlatencygc": LowLatencyGc = ParseBool(val, LowLatencyGc); break;
                case "enablepreciseframepacer": EnablePreciseFramePacer = ParseBool(val, EnablePreciseFramePacer); break;
                case "cachetexturereadbacks": CacheTextureReadbacks = ParseBool(val, CacheTextureReadbacks); break;
                case "enablepostprocessing": EnablePostProcessing = ParseBool(val, EnablePostProcessing); break;
                case "renderscale": RenderScale = ParseFloat(val, RenderScale); break;
                case "enablebloom": EnableBloom = ParseBool(val, EnableBloom); break;
                case "bloomthreshold": BloomThreshold = ParseFloat(val, BloomThreshold); break;
                case "bloomsoftknee": BloomSoftKnee = ParseFloat(val, BloomSoftKnee); break;
                case "bloomintensity": BloomIntensity = ParseFloat(val, BloomIntensity); break;
                case "bloomwideintensity": BloomWideIntensity = ParseFloat(val, BloomWideIntensity); break;
                case "bloomradius": BloomRadius = ParseFloat(val, BloomRadius); break;
                case "enablefxaa": EnableFxaa = ParseBool(val, EnableFxaa); break;
                case "antialiasingmode": AntiAliasingMode = ParseInt(val, AntiAliasingMode); break;
                case "fxaastrength": FxaaStrength = ParseFloat(val, FxaaStrength); break;
                case "enabletonemapping": EnableToneMapping = ParseBool(val, EnableToneMapping); break;
                case "exposure": Exposure = ParseFloat(val, Exposure); break;
                case "contrast": Contrast = ParseFloat(val, Contrast); break;
                case "saturation": Saturation = ParseFloat(val, Saturation); break;
                case "vibrance": Vibrance = ParseFloat(val, Vibrance); break;
                case "gamma": Gamma = ParseFloat(val, Gamma); break;
                case "atmospherestrength": AtmosphereStrength = ParseFloat(val, AtmosphereStrength); break;
                case "enablelighthaze": EnableLightHaze = ParseBool(val, EnableLightHaze); break;
                case "lighthazestrength": LightHazeStrength = ParseFloat(val, LightHazeStrength); break;
                case "enablesharpening": EnableSharpening = ParseBool(val, EnableSharpening); break;
                case "sharpenstrength": SharpenStrength = ParseFloat(val, SharpenStrength); break;
                case "localclarity": LocalClarity = ParseFloat(val, LocalClarity); break;
                case "contactshadowstrength": ContactShadowStrength = ParseFloat(val, ContactShadowStrength); break;
                case "lampflickerstrength": LampFlickerStrength = ParseFloat(val, LampFlickerStrength); break;
                case "enablevignette": EnableVignette = ParseBool(val, EnableVignette); break;
                case "vignetteintensity": VignetteIntensity = ParseFloat(val, VignetteIntensity); break;
                case "vignettesmoothness": VignetteSmoothness = ParseFloat(val, VignetteSmoothness); break;
                case "filmgrainstrength": FilmGrainStrength = ParseFloat(val, FilmGrainStrength); break;
                case "enableantibandingdither": EnableAntiBandingDither = ParseBool(val, EnableAntiBandingDither); break;
                case "enableworldshader": EnableWorldShader = ParseBool(val, EnableWorldShader); break;
                case "worldbumpstrength": WorldBumpStrength = ParseFloat(val, WorldBumpStrength); break;
                case "worldspecularstrength": WorldSpecularStrength = ParseFloat(val, WorldSpecularStrength); break;
                case "worldreliefdepth": WorldReliefDepth = ParseFloat(val, WorldReliefDepth); break;
                case "worldlightingcontrast": WorldLightingContrast = ParseFloat(val, WorldLightingContrast); break;
                case "smoothworldfog": SmoothWorldFog = ParseBool(val, SmoothWorldFog); break;
                case "smoothworlddither": SmoothWorldDither = ParseBool(val, SmoothWorldDither); break;
                case "enablenightvisionshader": EnableNightvisionShader = ParseBool(val, EnableNightvisionShader); break;
                case "nvgwhitephosphor": NvgWhitePhosphor = ParseBool(val, NvgWhitePhosphor); break;
                case "nvggain": NvgGain = ParseFloat(val, NvgGain); break;
                case "nvgbumpstrength": NvgBumpStrength = ParseFloat(val, NvgBumpStrength); break;
                case "nvggrainstrength": NvgGrainStrength = ParseFloat(val, NvgGrainStrength); break;
                case "nvgscanlinestrength": NvgScanlineStrength = ParseFloat(val, NvgScanlineStrength); break;
                case "enablecamerashader": EnableCameraShader = ParseBool(val, EnableCameraShader); break;
                case "camerascanlinestrength": CameraScanlineStrength = ParseFloat(val, CameraScanlineStrength); break;
                case "cameranoisestrength": CameraNoiseStrength = ParseFloat(val, CameraNoiseStrength); break;
                case "cameratintmode": CameraTintMode = ParseInt(val, CameraTintMode); break;
                case "enablehdtextureoverrides": EnableHdTextureOverrides = ParseBool(val, EnableHdTextureOverrides); break;
                case "hdtexturelinearfilter": HdTextureLinearFilter = ParseBool(val, HdTextureLinearFilter); break;
                case "enableshaderoverrides": EnableShaderOverrides = ParseBool(val, EnableShaderOverrides); break;
                case "cachealphamasks": CacheAlphaMasks = ParseBool(val, CacheAlphaMasks); break;
                case "enableuiscaling": EnableUiScaling = ParseBool(val, EnableUiScaling); break;
                case "draggableinventorywindows": DraggableInventoryWindows = ParseBool(val, DraggableInventoryWindows); break;
                case "uiscaleportraits": UiScalePortraits = ParseFloat(val, UiScalePortraits); break;
                case "uiscaleactionbar": UiScaleActionBar = ParseFloat(val, UiScaleActionBar); break;
                case "uiscalecombatlog": UiScaleCombatLog = ParseFloat(val, UiScaleCombatLog); break;
                case "uiscalesystemmenu": UiScaleSystemMenu = ParseFloat(val, UiScaleSystemMenu); break;
                case "uiscalecombatcontrols": UiScaleCombatControls = ParseFloat(val, UiScaleCombatControls); break;
                case "uiscalewindows": UiScaleWindows = ParseFloat(val, UiScaleWindows); break;
                case "uiscaledialog": UiScaleDialog = ParseFloat(val, UiScaleDialog); break;
                case "uiscaletooltips": UiScaleTooltips = ParseFloat(val, UiScaleTooltips); break;
                case "showperfhudonstart": ShowPerfHudOnStart = ParseBool(val, ShowPerfHudOnStart); break;
                case "hudscale": HudScale = ParseInt(val, HudScale); break;
            }
        }

        private static bool ParseBool(string s, bool def)
        {
            if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("yes", StringComparison.OrdinalIgnoreCase)) return true;
            if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase) || s.Equals("no", StringComparison.OrdinalIgnoreCase)) return false;
            return def;
        }

        private static int ParseInt(string s, int def)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        private static float ParseFloat(string s, float def)
        {
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        private static float Clamp(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        private static string BoolStr(bool b) { return b ? "true" : "false"; }
        private static string Fmt(float f) { return f.ToString("0.00", CultureInfo.InvariantCulture); }
    }
}
