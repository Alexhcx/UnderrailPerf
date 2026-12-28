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
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Degrau 1: Full Shader Model 3.0 multi-pass revitalization pipeline (requires GraphicsProfile.HiDef):
    ///   1. Captures the World into a native-res (or supersampled) RenderTarget2D.
    ///   2. Extracts emissives into Half-Res RT (Tight Core Bloom) + separates 9-tap Gaussian H/V.
    ///   3. Downsamples into Quarter-Res RT (Wide Atmospheric Halo) + wide 9-tap Gaussian H/V.
    ///   4. Composites to backbuffer before UI draws: FXAA -> CAS Sharpening -> Dual-Scale Bloom
    ///      -> Light-Catching Underground Dust Haze -> ACES Filmic + Vibrance + Split-Tone Grading
    ///      -> Vignette -> Optional Film Grain -> Anti-Banding Interleaved Gradient Dither.
    /// </summary>
    public sealed class PostProcessPipeline : IDisposable
    {
        private readonly string _modDir;
        private readonly ModConfig _config;

        private GraphicsDevice _gd;
        private Effect _effect;

        // Direct fullscreen TriangleStrip quad in clip space (vs_3_0 + ps_3_0, zero SpriteBatch mismatch)
        private static readonly VertexPositionTexture[] FullscreenQuad = new[]
        {
            new VertexPositionTexture(new Vector3(-1f,  1f, 0f), new Vector2(0f, 0f)),
            new VertexPositionTexture(new Vector3( 1f,  1f, 0f), new Vector2(1f, 0f)),
            new VertexPositionTexture(new Vector3(-1f, -1f, 0f), new Vector2(0f, 1f)),
            new VertexPositionTexture(new Vector3( 1f, -1f, 0f), new Vector2(1f, 1f))
        };

        // Cached EffectParameters (zero per-frame string lookups!)
        private EffectParameter _pTexelSize;
        private EffectParameter _pDstTexelSize;
        private EffectParameter _pBlurDir;
        private EffectParameter _pEnableBloom;
        private EffectParameter _pBloomThreshold;
        private EffectParameter _pBloomSoftKnee;
        private EffectParameter _pBloomIntensity;
        private EffectParameter _pBloomWideIntensity;
        private EffectParameter _pBloomRadius;
        private EffectParameter _pEnableFxaa;
        private EffectParameter _pAntiAliasingMode;
        private EffectParameter _pFxaaStrength;
        private EffectParameter _pEnableSharpen;
        private EffectParameter _pSharpenStrength;
        private EffectParameter _pLocalClarity;
        private EffectParameter _pContactShadowStrength;
        private EffectParameter _pLampFlickerStrength;
        private EffectParameter _pEnableToneMap;
        private EffectParameter _pExposure;
        private EffectParameter _pContrast;
        private EffectParameter _pSaturation;
        private EffectParameter _pVibrance;
        private EffectParameter _pGamma;
        private EffectParameter _pAtmosphere;
        private EffectParameter _pShadowTint;
        private EffectParameter _pHighlightTint;
        private EffectParameter _pEnableLightHaze;
        private EffectParameter _pLightHazeStrength;
        private EffectParameter _pEnableVignette;
        private EffectParameter _pVignetteIntensity;
        private EffectParameter _pVignetteSmoothness;
        private EffectParameter _pFilmGrainStrength;
        private EffectParameter _pEnableDither;
        private EffectParameter _pFrameTime;

        private EffectTechnique _tBrightPass;
        private EffectTechnique _tDownsample;
        private EffectTechnique _tGaussianBlur;
        private EffectTechnique _tComposite;

        private RenderTarget2D _sceneRt;
        private RenderTarget2D _bloomHalfA;
        private RenderTarget2D _bloomHalfB;
        private RenderTarget2D _bloomQuarterA;
        private RenderTarget2D _bloomQuarterB;

        private int _rtWidth;
        private int _rtHeight;
        private bool _capturing;
        private bool _internalRtSwitch;
        private float _elapsedSec;

        public bool IsReady { get { return _effect != null && !_effect.IsDisposed; } }
        public bool IsCapturing { get { return _capturing; } }
        public bool IsInternalRtSwitch { get { return _internalRtSwitch; } }
        public RenderTarget2D SceneRenderTarget { get { return _sceneRt; } }
        public string LastStatusMessage { get; private set; }

        public PostProcessPipeline(string modDir, ModConfig config)
        {
            _modDir = modDir;
            _config = config;
            LastStatusMessage = "Not initialized";
        }

        public void Initialize(GraphicsDevice gd)
        {
            _gd = gd;
            LoadOrReloadShader();
        }

        public bool LoadOrReloadShader()
        {
            if (_gd == null || _gd.IsDisposed) return false;

            string fxPath = Path.Combine(Path.Combine(_modDir, "Shaders"), "PostProcess.fx");
            string fxbPath = Path.Combine(Path.Combine(_modDir, "Shaders"), "PostProcess.fxb");
            string rootFxPath = Path.Combine(_modDir, "PostProcess.fx");
            string rootFxbPath = Path.Combine(_modDir, "PostProcess.fxb");

            byte[] bytecode = null;
            string sourceUsed = null;
            string compileErr = null;

            string[] fxCandidates = { fxPath, rootFxPath };
            foreach (string p in fxCandidates)
            {
                if (File.Exists(p))
                {
                    bytecode = ShaderCompiler.CompileEffectFile(p, out compileErr);
                    if (bytecode != null)
                    {
                        sourceUsed = p;
                        break;
                    }
                    ModLogger.Warn("PostProcess.fx compile error (" + p + "): " + compileErr);
                }
            }

            if (bytecode == null)
            {
                string[] fxbCandidates = { fxbPath, rootFxbPath };
                foreach (string p in fxbCandidates)
                {
                    if (File.Exists(p))
                    {
                        bytecode = ShaderCompiler.EnsureXnaEffectHeader(File.ReadAllBytes(p), 4, 0x00000007u);
                        sourceUsed = p;
                        break;
                    }
                }
            }

            if (bytecode == null)
            {
                LastStatusMessage = "Shader error: " + (compileErr ?? "PostProcess.fx/.fxb not found");
                ModLogger.Error(LastStatusMessage);
                return false;
            }

            try
            {
                Effect newEffect = new Effect(_gd, bytecode);
                if (_effect != null) { try { _effect.Dispose(); } catch { } }
                _effect = newEffect;
                CacheParameters(_effect);
                LastStatusMessage = "Loaded " + Path.GetFileName(sourceUsed) + " (SM 3.0 " + _gd.GraphicsProfile + ")";
                ModLogger.Info("PostProcessPipeline: " + LastStatusMessage);
                return true;
            }
            catch (Exception ex)
            {
                LastStatusMessage = "Effect creation failed: " + ex.Message;
                ModLogger.Error(LastStatusMessage, ex);
                return false;
            }
        }

        private void CacheParameters(Effect fx)
        {
            _pTexelSize = fx.Parameters["TexelSize"];
            _pDstTexelSize = fx.Parameters["DstTexelSize"];
            _pBlurDir = fx.Parameters["BlurDirection"];
            _pEnableBloom = fx.Parameters["EnableBloom"];
            _pBloomThreshold = fx.Parameters["BloomThreshold"];
            _pBloomSoftKnee = fx.Parameters["BloomSoftKnee"];
            _pBloomIntensity = fx.Parameters["BloomIntensity"];
            _pBloomWideIntensity = fx.Parameters["BloomWideIntensity"];
            _pBloomRadius = fx.Parameters["BloomRadius"];
            _pEnableFxaa = fx.Parameters["EnableFxaa"];
            _pAntiAliasingMode = fx.Parameters["AntiAliasingMode"];
            _pFxaaStrength = fx.Parameters["FxaaStrength"];
            _pEnableSharpen = fx.Parameters["EnableSharpening"];
            _pSharpenStrength = fx.Parameters["SharpenStrength"];
            _pLocalClarity = fx.Parameters["LocalClarity"];
            _pContactShadowStrength = fx.Parameters["ContactShadowStrength"];
            _pLampFlickerStrength = fx.Parameters["LampFlickerStrength"];
            _pEnableToneMap = fx.Parameters["EnableToneMapping"];
            _pExposure = fx.Parameters["Exposure"];
            _pContrast = fx.Parameters["Contrast"];
            _pSaturation = fx.Parameters["Saturation"];
            _pVibrance = fx.Parameters["Vibrance"];
            _pGamma = fx.Parameters["Gamma"];
            _pAtmosphere = fx.Parameters["AtmosphereStrength"];
            _pShadowTint = fx.Parameters["ShadowTint"];
            _pHighlightTint = fx.Parameters["HighlightTint"];
            _pEnableLightHaze = fx.Parameters["EnableLightHaze"];
            _pLightHazeStrength = fx.Parameters["LightHazeStrength"];
            _pEnableVignette = fx.Parameters["EnableVignette"];
            _pVignetteIntensity = fx.Parameters["VignetteIntensity"];
            _pVignetteSmoothness = fx.Parameters["VignetteSmoothness"];
            _pFilmGrainStrength = fx.Parameters["FilmGrainStrength"];
            _pEnableDither = fx.Parameters["EnableDither"];
            _pFrameTime = fx.Parameters["FrameTime"];

            _tBrightPass = fx.Techniques["BrightPass"];
            _tDownsample = fx.Techniques["Downsample"];
            _tGaussianBlur = fx.Techniques["GaussianBlur"];
            _tComposite = fx.Techniques["Composite"];
        }

        private bool EnsureRenderTargets()
        {
            if (_gd == null || _gd.IsDisposed || _gd.GraphicsDeviceStatus != GraphicsDeviceStatus.Normal)
                return false;

            int bbW = _gd.PresentationParameters.BackBufferWidth;
            int bbH = _gd.PresentationParameters.BackBufferHeight;
            if (bbW <= 0 || bbH <= 0) return false;

            int targetW = Math.Max(64, (int)(bbW * _config.RenderScale));
            int targetH = Math.Max(64, (int)(bbH * _config.RenderScale));

            if (_gd.GraphicsProfile == GraphicsProfile.Reach)
            {
                targetW = Math.Min(targetW, 2048);
                targetH = Math.Min(targetH, 2048);
            }

            bool needRecreate =
                _sceneRt == null || _sceneRt.IsDisposed || _sceneRt.IsContentLost ||
                _bloomHalfA == null || _bloomHalfA.IsDisposed || _bloomHalfA.IsContentLost ||
                _bloomHalfB == null || _bloomHalfB.IsDisposed || _bloomHalfB.IsContentLost ||
                _bloomQuarterA == null || _bloomQuarterA.IsDisposed || _bloomQuarterA.IsContentLost ||
                _bloomQuarterB == null || _bloomQuarterB.IsDisposed || _bloomQuarterB.IsContentLost ||
                _rtWidth != targetW || _rtHeight != targetH;

            if (!needRecreate) return true;

            DisposeRenderTargets();

            try
            {
                _sceneRt = new RenderTarget2D(
                    _gd, targetW, targetH, false,
                    SurfaceFormat.Color, DepthFormat.Depth24Stencil8, 0,
                    RenderTargetUsage.PreserveContents);

                int hw = Math.Max(32, targetW / 2);
                int hh = Math.Max(32, targetH / 2);
                int qw = Math.Max(16, targetW / 4);
                int qh = Math.Max(16, targetH / 4);

                _bloomHalfA = new RenderTarget2D(_gd, hw, hh, false, SurfaceFormat.Color, DepthFormat.None);
                _bloomHalfB = new RenderTarget2D(_gd, hw, hh, false, SurfaceFormat.Color, DepthFormat.None);
                _bloomQuarterA = new RenderTarget2D(_gd, qw, qh, false, SurfaceFormat.Color, DepthFormat.None);
                _bloomQuarterB = new RenderTarget2D(_gd, qw, qh, false, SurfaceFormat.Color, DepthFormat.None);

                _rtWidth = targetW;
                _rtHeight = targetH;
                ModLogger.Info(string.Format("Created PostProcess RTs: Scene={0}x{1}, TightBloom={2}x{3}, WideBloom={4}x{5} ({6})",
                    targetW, targetH, hw, hh, qw, qh, _gd.GraphicsProfile));
                return true;
            }
            catch (Exception ex)
            {
                ModLogger.Error("Failed creating PostProcess RenderTargets", ex);
                DisposeRenderTargets();
                return false;
            }
        }

        private void SetRtInternal(RenderTarget2D rt)
        {
            _internalRtSwitch = true;
            try
            {
                _gd.SetRenderTarget(rt);
            }
            finally
            {
                _internalRtSwitch = false;
            }
        }

        public bool BeginSceneCapture(float dtSeconds)
        {
            _capturing = false;
            _elapsedSec += dtSeconds;

            if (!_config.Enabled || !_config.EnablePostProcessing || !IsReady)
                return false;

            if (!EnsureRenderTargets())
                return false;

            try
            {
                SetRtInternal(_sceneRt);
                _capturing = true;
                return true;
            }
            catch
            {
                _capturing = false;
                return false;
            }
        }

        public void EndSceneCaptureAndComposite()
        {
            if (!_capturing || _gd == null || _gd.IsDisposed || !IsReady)
                return;

            _capturing = false;

            try
            {
                int bbW = _gd.PresentationParameters.BackBufferWidth;
                int bbH = _gd.PresentationParameters.BackBufferHeight;

                _gd.Textures[0] = null;
                _gd.Textures[1] = null;
                _gd.Textures[2] = null;

                // --- PASS 1-3: DUAL-SCALE BLOOM (Half-Res Tight Core + Quarter-Res Wide Halo) ---
                bool runBloom = _config.EnableBloom &&
                    (_config.BloomIntensity > 0.001f || _config.BloomWideIntensity > 0.001f || _config.EnableLightHaze) &&
                    _tBrightPass != null && _tGaussianBlur != null;

                if (runBloom)
                {
                    if (_pBloomThreshold != null) _pBloomThreshold.SetValue(_config.BloomThreshold);
                    if (_pBloomSoftKnee != null) _pBloomSoftKnee.SetValue(_config.BloomSoftKnee);

                    // 1. BrightPass: _sceneRt -> _bloomHalfA
                    SetRtInternal(_bloomHalfA);
                    if (_pTexelSize != null) _pTexelSize.SetValue(new Vector2(1f / _rtWidth, 1f / _rtHeight));
                    _effect.CurrentTechnique = _tBrightPass;
                    DrawFullscreenQuad(_sceneRt, _bloomHalfA.Width, _bloomHalfA.Height, SamplerState.LinearClamp);

                    // 2a. Tight Core Blur H/V on Half-Res (_bloomHalfA <-> _bloomHalfB)
                    if (_pTexelSize != null) _pTexelSize.SetValue(new Vector2(1f / _bloomHalfA.Width, 1f / _bloomHalfA.Height));
                    if (_pBloomRadius != null) _pBloomRadius.SetValue(_config.BloomRadius * 0.90f);
                    _effect.CurrentTechnique = _tGaussianBlur;

                    SetRtInternal(_bloomHalfB);
                    if (_pBlurDir != null) _pBlurDir.SetValue(new Vector2(1f, 0f));
                    DrawFullscreenQuad(_bloomHalfA, _bloomHalfB.Width, _bloomHalfB.Height, SamplerState.LinearClamp);

                    SetRtInternal(_bloomHalfA);
                    if (_pBlurDir != null) _pBlurDir.SetValue(new Vector2(0f, 1f));
                    DrawFullscreenQuad(_bloomHalfB, _bloomHalfA.Width, _bloomHalfA.Height, SamplerState.LinearClamp);

                    // 2b. Wide Atmospheric Halo on Quarter-Res (_bloomHalfA -> _bloomQuarterA <-> _bloomQuarterB)
                    if (_tDownsample != null && (_config.BloomWideIntensity > 0.001f || _config.EnableLightHaze))
                    {
                        SetRtInternal(_bloomQuarterA);
                        if (_pTexelSize != null) _pTexelSize.SetValue(new Vector2(1f / _bloomHalfA.Width, 1f / _bloomHalfA.Height));
                        _effect.CurrentTechnique = _tDownsample;
                        DrawFullscreenQuad(_bloomHalfA, _bloomQuarterA.Width, _bloomQuarterA.Height, SamplerState.LinearClamp);

                        if (_pTexelSize != null) _pTexelSize.SetValue(new Vector2(1f / _bloomQuarterA.Width, 1f / _bloomQuarterA.Height));
                        if (_pBloomRadius != null) _pBloomRadius.SetValue(_config.BloomRadius * 2.15f);
                        _effect.CurrentTechnique = _tGaussianBlur;

                        SetRtInternal(_bloomQuarterB);
                        if (_pBlurDir != null) _pBlurDir.SetValue(new Vector2(1f, 0f));
                        DrawFullscreenQuad(_bloomQuarterA, _bloomQuarterB.Width, _bloomQuarterB.Height, SamplerState.LinearClamp);

                        SetRtInternal(_bloomQuarterA);
                        if (_pBlurDir != null) _pBlurDir.SetValue(new Vector2(0f, 1f));
                        DrawFullscreenQuad(_bloomQuarterB, _bloomQuarterA.Width, _bloomQuarterA.Height, SamplerState.LinearClamp);
                    }
                }

                // --- PASS 4: FINAL COMPOSITE TO BACKBUFFER ---
                SetRtInternal(null);
                _gd.Viewport = new Viewport(0, 0, bbW, bbH);

                if (_pTexelSize != null) _pTexelSize.SetValue(new Vector2(1f / _rtWidth, 1f / _rtHeight));
                if (_pEnableBloom != null) _pEnableBloom.SetValue(_config.EnableBloom ? 1f : 0f);
                if (_pBloomIntensity != null) _pBloomIntensity.SetValue(_config.BloomIntensity);
                if (_pBloomWideIntensity != null) _pBloomWideIntensity.SetValue(_config.BloomWideIntensity);
                bool aaActive = _config.EnableFxaa && _config.AntiAliasingMode > 0 && _config.FxaaStrength > 0.001f;
                if (_pEnableFxaa != null) _pEnableFxaa.SetValue(aaActive ? 1f : 0f);
                if (_pAntiAliasingMode != null) _pAntiAliasingMode.SetValue((float)_config.AntiAliasingMode);
                if (_pFxaaStrength != null) _pFxaaStrength.SetValue(_config.FxaaStrength);
                if (_pEnableSharpen != null) _pEnableSharpen.SetValue(_config.EnableSharpening ? 1f : 0f);
                if (_pSharpenStrength != null) _pSharpenStrength.SetValue(_config.SharpenStrength);
                if (_pLocalClarity != null) _pLocalClarity.SetValue(_config.LocalClarity);
                if (_pContactShadowStrength != null) _pContactShadowStrength.SetValue(_config.ContactShadowStrength);
                if (_pLampFlickerStrength != null) _pLampFlickerStrength.SetValue(_config.LampFlickerStrength);
                if (_pEnableToneMap != null) _pEnableToneMap.SetValue(_config.EnableToneMapping ? 1f : 0f);
                if (_pExposure != null) _pExposure.SetValue(_config.Exposure);
                if (_pContrast != null) _pContrast.SetValue(_config.Contrast);
                if (_pSaturation != null) _pSaturation.SetValue(_config.Saturation);
                if (_pVibrance != null) _pVibrance.SetValue(_config.Vibrance);
                if (_pGamma != null) _pGamma.SetValue(_config.Gamma);
                if (_pAtmosphere != null) _pAtmosphere.SetValue(_config.AtmosphereStrength);
                if (_pShadowTint != null) _pShadowTint.SetValue(_config.GetShadowTintVector());
                if (_pHighlightTint != null) _pHighlightTint.SetValue(_config.GetHighlightTintVector());
                if (_pEnableLightHaze != null) _pEnableLightHaze.SetValue(_config.EnableLightHaze ? 1f : 0f);
                if (_pLightHazeStrength != null) _pLightHazeStrength.SetValue(_config.LightHazeStrength);
                if (_pEnableVignette != null) _pEnableVignette.SetValue(_config.EnableVignette ? 1f : 0f);
                if (_pVignetteIntensity != null) _pVignetteIntensity.SetValue(_config.VignetteIntensity);
                if (_pVignetteSmoothness != null) _pVignetteSmoothness.SetValue(_config.VignetteSmoothness);
                if (_pFilmGrainStrength != null) _pFilmGrainStrength.SetValue(_config.FilmGrainStrength);
                if (_pEnableDither != null) _pEnableDither.SetValue(_config.EnableAntiBandingDither ? 1f : 0f);
                if (_pFrameTime != null) _pFrameTime.SetValue(_elapsedSec);

                _gd.Textures[1] = _bloomHalfA;
                _gd.SamplerStates[1] = SamplerState.LinearClamp;
                _gd.Textures[2] = _bloomQuarterA;
                _gd.SamplerStates[2] = SamplerState.LinearClamp;

                _effect.CurrentTechnique = _tComposite;
                // LinearClamp is essential for true hardware bilinear sub-pixel interpolation in FXAA 3.11 / SMAA-Edge!
                // With exact D3D9 half-texel alignment in VS_Fullscreen, exact texel centers remain 100% bit-exact.
                SamplerState mainSampler = (aaActive || Math.Abs(_config.RenderScale - 1.0f) >= 0.01f)
                    ? SamplerState.LinearClamp
                    : SamplerState.PointClamp;
                DrawFullscreenQuad(_sceneRt, bbW, bbH, mainSampler);

                _gd.Textures[1] = null;
                _gd.Textures[2] = null;
            }
            catch (Exception ex)
            {
                ModLogger.Error("Error in PostProcess composite pass", ex);
                try { SetRtInternal(null); } catch { }
            }
        }

        private void DrawFullscreenQuad(Texture2D source, int dstW, int dstH, SamplerState sampler)
        {
            if (_pDstTexelSize != null)
                _pDstTexelSize.SetValue(new Vector2(1f / Math.Max(1, dstW), 1f / Math.Max(1, dstH)));

            _gd.BlendState = BlendState.Opaque;
            _gd.DepthStencilState = DepthStencilState.None;
            _gd.RasterizerState = RasterizerState.CullNone;
            _gd.Textures[0] = source;
            _gd.SamplerStates[0] = sampler;

            EffectPass pass = _effect.CurrentTechnique.Passes[0];
            pass.Apply();
            _gd.DrawUserPrimitives(PrimitiveType.TriangleStrip, FullscreenQuad, 0, 2);
            _gd.Textures[0] = null;
        }

        private void DisposeRenderTargets()
        {
            if (_sceneRt != null) { try { _sceneRt.Dispose(); } catch { } _sceneRt = null; }
            if (_bloomHalfA != null) { try { _bloomHalfA.Dispose(); } catch { } _bloomHalfA = null; }
            if (_bloomHalfB != null) { try { _bloomHalfB.Dispose(); } catch { } _bloomHalfB = null; }
            if (_bloomQuarterA != null) { try { _bloomQuarterA.Dispose(); } catch { } _bloomQuarterA = null; }
            if (_bloomQuarterB != null) { try { _bloomQuarterB.Dispose(); } catch { } _bloomQuarterB = null; }
            _rtWidth = 0;
            _rtHeight = 0;
        }

        public void Dispose()
        {
            DisposeRenderTargets();
            if (_effect != null) { try { _effect.Dispose(); } catch { } _effect = null; }
        }
    }
}
