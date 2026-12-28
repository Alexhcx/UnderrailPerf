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
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace UnderrailPerf.Core
{
    public enum WorldShaderKind
    {
        Omni = 0,
        Nightvision = 1,
        Camera = 2
    }

    /// <summary>
    /// Optimizes and upgrades Underrail's custom TimelapseVertigo.Materialization.Batching.UrGenericSpriteBatchBase`2:
    /// 1. Replaces per-batch Effect.Parameters["..."] string lookups & Bayer 4x4 matrix rebuilds
    ///    with cached EffectParameter handles and a static constant DitherThresholdMatrix.
    /// 2. Drives live SM 3.0 uniforms & F11 hot-reload for LocaleOmniShader, LocaleNightvisionShader,
    ///    and ElectronicCameraShader with zero per-batch allocations.
    /// 3. Replaces CPU->GPU immediate DrawUserIndexedPrimitives with pooled GPU DynamicVertexBuffer
    ///    + static GPU IndexBuffer (NoOverwrite/Discard ring buffer pattern) + LinearClamp HD filtering.
    /// 4. Hooks sprite enqueueing so 2x/4x HD texture overrides automatically map to exact 1x logical
    ///    UV coordinates and on-screen quad sizes without distortion or atlas cropping.
    /// </summary>
    public static class SpriteBatchOptimizer
    {
        private static readonly List<NativeDetour> Detours = new List<NativeDetour>();

        // Static Bayer 4x4 dithering threshold matrix (exact match to 0x00408300 IL_01ca..021c)
        private static readonly Matrix StaticBayerDitherMatrix = new Matrix(
            1f / 17f,  9f / 17f,  3f / 17f, 11f / 17f,
           13f / 17f,  5f / 17f, 15f / 17f,  7f / 17f,
            4f / 17f, 12f / 17f,  2f / 17f, 10f / 17f,
           16f / 17f,  8f / 17f, 14f / 17f,  6f / 17f);

        private sealed class ShaderSlot
        {
            public WorldShaderKind Kind;
            public string DefaultFileName;
            public Effect OriginalEffect;
            public Effect ActiveEffect;
            public GraphicsDevice Device;
            public string FxPath;
            public bool IsCustomSm3;
        }

        private static readonly ShaderSlot[] WorldSlots =
        {
            new ShaderSlot { Kind = WorldShaderKind.Omni,        DefaultFileName = "LocaleOmniShader.fx" },
            new ShaderSlot { Kind = WorldShaderKind.Nightvision, DefaultFileName = "LocaleNightvisionShader.fx" },
            new ShaderSlot { Kind = WorldShaderKind.Camera,      DefaultFileName = "ElectronicCameraShader.fx" }
        };

        public static int LastFrameDrawCalls { get; private set; }
        public static int LastFrameQuads { get; private set; }
        public static int LastFrameEffectSetups { get; private set; }
        public static bool GpuBuffersActive { get; private set; }
        public static bool EffectCacheActive { get; private set; }
        public static bool HdScalingHookActive { get; private set; }
        public static bool SpriteBatchHdHookActive { get; private set; }
        public static bool WorldShaderActive { get { return WorldSlots[(int)WorldShaderKind.Omni].IsCustomSm3; } }
        public static bool NvgShaderActive { get { return WorldSlots[(int)WorldShaderKind.Nightvision].IsCustomSm3; } }
        public static bool CameraShaderActive { get { return WorldSlots[(int)WorldShaderKind.Camera].IsCustomSm3; } }
        public static string WorldShaderStatus { get; private set; }

        private static ModConfig _config;
        private static float _elapsedTime;

        // XNA SpriteBatch.InternalDraw hook for 2x/3x/4x HD texture scaling on doors/containers/outlines/UI
        private delegate void SpriteBatchInternalDrawDelegate(
            SpriteBatch self,
            Texture2D texture,
            ref Vector4 destination,
            bool scaleDestination,
            ref Rectangle? sourceRectangle,
            Color color,
            float rotation,
            ref Vector2 origin,
            SpriteEffects effects,
            float depth);

        private sealed class OutlineParamHandles
        {
            public EffectParameter Top;
            public EffectParameter Bottom;
            public EffectParameter Left;
            public EffectParameter Right;
            public EffectParameter Dx;
            public EffectParameter Dy;
            public bool HasAny;
        }

        private static NativeDetour _detourSbInternalDraw;
        private static SpriteBatchInternalDrawDelegate _origSbInternalDraw;
        private static Func<SpriteBatch, Effect> _getSbCustomEffect;
        private static readonly Dictionary<Effect, OutlineParamHandles> OutlineParamCache =
            new Dictionary<Effect, OutlineParamHandles>(8);

        private static int _curDrawCalls;
        private static int _curQuads;
        private static int _curEffectSetups;

        public static void BeginFrameStats()
        {
            LastFrameDrawCalls = _curDrawCalls;
            LastFrameQuads = _curQuads;
            LastFrameEffectSetups = _curEffectSetups;
            _curDrawCalls = 0;
            _curQuads = 0;
            _curEffectSetups = 0;
        }

        public static void AdvanceTime(float dtSeconds)
        {
            if (dtSeconds > 0f && dtSeconds < 0.25f)
            {
                _elapsedTime += dtSeconds;
                if (_elapsedTime > 36000f) _elapsedTime -= 36000f;
            }
        }

        public static void RegisterWorldShader(WorldShaderKind kind, Effect loadedEffect, GraphicsDevice gd, string fxPath, bool isCustomSm3)
        {
            ShaderSlot slot = WorldSlots[(int)kind];
            slot.OriginalEffect = loadedEffect;
            slot.Device = gd;
            if (!string.IsNullOrEmpty(fxPath))
                slot.FxPath = fxPath;

            if (isCustomSm3 && loadedEffect != null)
            {
                slot.ActiveEffect = loadedEffect;
                slot.IsCustomSm3 = true;
                ModLogger.Info("SpriteBatchOptimizer: Registered SM 3.0 " + kind + " shader (" + Path.GetFileName(fxPath ?? slot.DefaultFileName) + ").");
            }
            else
            {
                slot.ActiveEffect = null;
                slot.IsCustomSm3 = false;
            }
            UpdateStatusText();
        }

        private static void UpdateStatusText()
        {
            var active = new List<string>(3);
            if (WorldSlots[0].IsCustomSm3) active.Add("W3");
            if (WorldSlots[1].IsCustomSm3) active.Add("NVG");
            if (WorldSlots[2].IsCustomSm3) active.Add("CAM");
            WorldShaderStatus = active.Count > 0 ? ("SM3:" + string.Join("+", active.ToArray())) : "World Vanilla";
        }

        public static bool ReloadAllWorldShaders(string fallbackModDir, out int reloadedCount, out string summary)
        {
            reloadedCount = 0;
            var okNames = new List<string>(3);
            var errNames = new List<string>(3);

            foreach (ShaderSlot slot in WorldSlots)
            {
                if (slot.Device == null || slot.Device.IsDisposed || slot.OriginalEffect == null)
                    continue;

                string fxPath = slot.FxPath;
                if ((string.IsNullOrEmpty(fxPath) || !File.Exists(fxPath)) && !string.IsNullOrEmpty(fallbackModDir))
                    fxPath = Path.Combine(Path.Combine(Path.Combine(fallbackModDir, "Mods"), "Shaders"), slot.DefaultFileName);

                if (string.IsNullOrEmpty(fxPath) || !File.Exists(fxPath))
                    continue;

                try
                {
                    string err;
                    byte[] bytecode = ShaderCompiler.CompileEffectFile(fxPath, out err);
                    if (bytecode == null)
                    {
                        ModLogger.Error(slot.DefaultFileName + " hot-reload compile failed: " + err);
                        errNames.Add(slot.Kind.ToString());
                        continue;
                    }

                    Effect newFx = new Effect(slot.Device, bytecode);
                    Effect oldActive = slot.ActiveEffect;
                    slot.ActiveEffect = newFx;
                    slot.FxPath = fxPath;
                    slot.IsCustomSm3 = true;

                    if (oldActive != null && !ReferenceEquals(oldActive, slot.OriginalEffect) && !oldActive.IsDisposed)
                    {
                        try { oldActive.Dispose(); } catch { }
                    }

                    reloadedCount++;
                    okNames.Add(slot.Kind.ToString());
                    ModLogger.Info("Hot-reloaded SM 3.0 " + slot.Kind + " shader from: " + fxPath);
                }
                catch (Exception ex)
                {
                    ModLogger.Error(slot.DefaultFileName + " hot-reload failed", ex);
                    errNames.Add(slot.Kind.ToString());
                }
            }

            if (reloadedCount > 0)
                EffectCache.Clear();

            UpdateStatusText();
            if (reloadedCount > 0 && errNames.Count == 0)
            {
                summary = string.Join("+", okNames.ToArray()) + " SM3.0";
                return true;
            }
            if (reloadedCount > 0)
            {
                summary = string.Join("+", okNames.ToArray()) + " OK, ERR:" + string.Join(",", errNames.ToArray());
                return true;
            }
            summary = errNames.Count > 0 ? ("ERR:" + string.Join(",", errNames.ToArray())) : "World shaders not loaded yet";
            return false;
        }

        private static Effect ResolveSubstitutedEffect(Effect effect)
        {
            for (int i = 0; i < WorldSlots.Length; i++)
            {
                ShaderSlot slot = WorldSlots[i];
                if (slot.ActiveEffect != null && !slot.ActiveEffect.IsDisposed && ReferenceEquals(effect, slot.OriginalEffect))
                    return slot.ActiveEffect;
            }
            return effect;
        }

        private sealed class CachedEffectHandles
        {
            public EffectParameter DitherThresholdMatrix;
            public EffectParameter MatrixTransform;
            public EffectParameter TargetSize;
            public bool DitherUploaded;
            public EffectPass FirstPass;

            // Degrau 2: LocaleOmniShader SM 3.0
            public bool IsOmniSm3;
            public EffectParameter WorldShaderEnabled;
            public EffectParameter WorldBumpStrength;
            public EffectParameter WorldSpecularStrength;
            public EffectParameter WorldReliefDepth;
            public EffectParameter WorldLightingContrast;
            public EffectParameter SmoothWorldFog;
            public EffectParameter SmoothWorldDither;

            // Degrau 3: LocaleNightvisionShader SM 3.0
            public bool IsNvgSm3;
            public EffectParameter NvgEnabled;
            public EffectParameter NvgWhitePhosphor;
            public EffectParameter NvgGain;
            public EffectParameter NvgBumpStrength;
            public EffectParameter NvgGrainStrength;
            public EffectParameter NvgScanlineStrength;

            // Degrau 3: ElectronicCameraShader SM 3.0
            public bool IsCameraSm3;
            public EffectParameter CameraShaderEnabled;
            public EffectParameter CameraScanlineStrength;
            public EffectParameter CameraNoiseStrength;
            public EffectParameter CameraTintMode;
            public EffectParameter CameraTime;
        }

        private static readonly Dictionary<Effect, CachedEffectHandles> EffectCache =
            new Dictionary<Effect, CachedEffectHandles>(16);

        private static CachedEffectHandles GetCachedHandles(Effect effect)
        {
            CachedEffectHandles h;
            if (!EffectCache.TryGetValue(effect, out h))
            {
                EffectParameter pWorld = effect.Parameters["WorldShaderEnabled"];
                EffectParameter pNvg = effect.Parameters["NvgEnabled"];
                EffectParameter pCam = effect.Parameters["CameraShaderEnabled"];

                h = new CachedEffectHandles
                {
                    DitherThresholdMatrix = effect.Parameters["DitherThresholdMatrix"],
                    MatrixTransform = effect.Parameters["MatrixTransform"],
                    TargetSize = effect.Parameters["TargetSize"],
                    DitherUploaded = false,

                    IsOmniSm3 = (pWorld != null),
                    WorldShaderEnabled = pWorld,
                    WorldBumpStrength = effect.Parameters["WorldBumpStrength"],
                    WorldSpecularStrength = effect.Parameters["WorldSpecularStrength"],
                    WorldReliefDepth = effect.Parameters["WorldReliefDepth"],
                    WorldLightingContrast = effect.Parameters["WorldLightingContrast"],
                    SmoothWorldFog = effect.Parameters["SmoothWorldFog"],
                    SmoothWorldDither = effect.Parameters["SmoothWorldDither"],

                    IsNvgSm3 = (pNvg != null),
                    NvgEnabled = pNvg,
                    NvgWhitePhosphor = effect.Parameters["NvgWhitePhosphor"],
                    NvgGain = effect.Parameters["NvgGain"],
                    NvgBumpStrength = effect.Parameters["NvgBumpStrength"],
                    NvgGrainStrength = effect.Parameters["NvgGrainStrength"],
                    NvgScanlineStrength = effect.Parameters["NvgScanlineStrength"],

                    IsCameraSm3 = (pCam != null),
                    CameraShaderEnabled = pCam,
                    CameraScanlineStrength = effect.Parameters["CameraScanlineStrength"],
                    CameraNoiseStrength = effect.Parameters["CameraNoiseStrength"],
                    CameraTintMode = effect.Parameters["CameraTintMode"],
                    CameraTime = effect.Parameters["CameraTime"]
                };
                if (effect.CurrentTechnique == null && effect.Techniques.Count > 0)
                    effect.CurrentTechnique = effect.Techniques[0];
                if (effect.CurrentTechnique != null && effect.CurrentTechnique.Passes.Count > 0)
                    h.FirstPass = effect.CurrentTechnique.Passes[0];
                EffectCache[effect] = h;
            }
            return h;
        }

        public static void InstallHooks(UnderrailReflection refl, ModConfig config)
        {
            _config = config;
            if (refl.ConcreteSpriteBatchTypes.Count == 0)
            {
                ModLogger.Warn("No concrete UrGenericSpriteBatchBase subclasses discovered; skipping batch optimizer.");
                return;
            }

            foreach (Type concreteType in refl.ConcreteSpriteBatchTypes)
            {
                Type closedBase = concreteType.BaseType;
                if (closedBase == null || !closedBase.IsGenericType) continue;

                Type[] genArgs = closedBase.GetGenericArguments();
                if (genArgs.Length != 2) continue;

                Type tVertex = genArgs[0];
                Type tRenderParams = genArgs[1];

                try
                {
                    Type helperType = typeof(BatchHookImpl<,>).MakeGenericType(tVertex, tRenderParams);
                    MethodInfo initMethod = helperType.GetMethod("Attach", BindingFlags.Public | BindingFlags.Static);
                    initMethod.Invoke(null, new object[] { closedBase, config });
                }
                catch (Exception ex)
                {
                    ModLogger.Error("Failed attaching SpriteBatchOptimizer to " + concreteType.FullName, ex);
                }
            }

            // Also hook standard XNA SpriteBatch.InternalDraw so door/container hover outlines
            // (a7m.b -> Shaders\Outline / OutlineInner / MapHighlight) & UI sprites scale 2x/3x HD textures accurately!
            if (config.EnableHdTextureOverrides)
            {
                InstallSpriteBatchHdHook();
            }
        }

        private static void InstallSpriteBatchHdHook()
        {
            try
            {
                const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                MethodInfo sbInternalDraw = typeof(SpriteBatch).GetMethod("InternalDraw", bf);
                if (sbInternalDraw == null) return;

                Type[] pTypes =
                {
                    typeof(SpriteBatch),
                    typeof(Texture2D),
                    typeof(Vector4).MakeByRefType(),
                    typeof(bool),
                    typeof(Rectangle?).MakeByRefType(),
                    typeof(Color),
                    typeof(float),
                    typeof(Vector2).MakeByRefType(),
                    typeof(SpriteEffects),
                    typeof(float)
                };
                var dmOrig = new DynamicMethod("orig_SbInternalDraw", typeof(void), pTypes, typeof(SpriteBatch), true);
                ILGenerator il = dmOrig.GetILGenerator();
                for (int i = 0; i < 10; i++)
                    il.Emit(OpCodes.Ldarg, i);
                il.Emit(OpCodes.Call, sbInternalDraw);
                il.Emit(OpCodes.Ret);
                _origSbInternalDraw = (SpriteBatchInternalDrawDelegate)dmOrig.CreateDelegate(typeof(SpriteBatchInternalDrawDelegate));

                FieldInfo fCustomFx = typeof(SpriteBatch).GetField("customEffect", bf);
                if (fCustomFx != null)
                {
                    var dmFx = new DynamicMethod("get_SbCustomEffect", typeof(Effect), new[] { typeof(SpriteBatch) }, typeof(SpriteBatch), true);
                    ILGenerator ilFx = dmFx.GetILGenerator();
                    ilFx.Emit(OpCodes.Ldarg_0);
                    ilFx.Emit(OpCodes.Ldfld, fCustomFx);
                    ilFx.Emit(OpCodes.Ret);
                    _getSbCustomEffect = (Func<SpriteBatch, Effect>)dmFx.CreateDelegate(typeof(Func<SpriteBatch, Effect>));
                }

                MethodInfo hook = typeof(SpriteBatchOptimizer).GetMethod("Hook_SpriteBatchInternalDraw", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo tramp = typeof(SpriteBatchOptimizer).GetMethod("Tramp_SpriteBatchInternalDraw", BindingFlags.NonPublic | BindingFlags.Static);
                _detourSbInternalDraw = NativeDetour.CreateWithTrampoline(sbInternalDraw, hook, tramp, "SpriteBatch.InternalDraw");
                Detours.Add(_detourSbInternalDraw);
                SpriteBatchHdHookActive = true;
                ModLogger.Info("Hooked XNA SpriteBatch.InternalDraw (fixes 2x/3x HD door/container hover outlines, Trampoline=" + _detourSbInternalDraw.HasTrampoline + ").");
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Could not hook SpriteBatch.InternalDraw: " + ex.Message);
            }
        }

        private static void FixOutlineEffectParamsForHd(Effect fx, Rectangle origSrc, int origW, int origH)
        {
            OutlineParamHandles h;
            if (!OutlineParamCache.TryGetValue(fx, out h))
            {
                h = new OutlineParamHandles
                {
                    Top = fx.Parameters["top"],
                    Bottom = fx.Parameters["bottom"],
                    Left = fx.Parameters["left"],
                    Right = fx.Parameters["right"],
                    Dx = fx.Parameters["dx"],
                    Dy = fx.Parameters["dy"]
                };
                h.HasAny = (h.Top != null || h.Bottom != null || h.Left != null || h.Right != null || h.Dx != null || h.Dy != null);
                OutlineParamCache[fx] = h;
            }
            if (!h.HasAny) return;

            float invW = 1.0f / origW;
            float invH = 1.0f / origH;
            if (h.Top != null) h.Top.SetValue(origSrc.Top * invH);
            if (h.Bottom != null) h.Bottom.SetValue(origSrc.Bottom * invH);
            if (h.Left != null) h.Left.SetValue(origSrc.Left * invW);
            if (h.Right != null) h.Right.SetValue(origSrc.Right * invW);
            if (h.Dx != null) h.Dx.SetValue(invW);
            if (h.Dy != null) h.Dy.SetValue(invH);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_SpriteBatchInternalDraw(
            SpriteBatch self,
            Texture2D texture,
            ref Vector4 destination,
            bool scaleDestination,
            ref Rectangle? sourceRectangle,
            Color color,
            float rotation,
            ref Vector2 origin,
            SpriteEffects effects,
            float depth)
        {
            // Patched at runtime to jump straight into executable x86 trampoline (zero VirtualProtect!)
            if (self == null && scaleDestination && rotation == -999999f && depth == -999999f)
                throw new InvalidOperationException("Trampoline not initialized");
        }

        private static void CallOrigSbInternalDraw(
            SpriteBatch self,
            Texture2D texture,
            ref Vector4 destination,
            bool scaleDestination,
            ref Rectangle? sourceRectangle,
            Color color,
            float rotation,
            ref Vector2 origin,
            SpriteEffects effects,
            float depth)
        {
            if (_detourSbInternalDraw != null && _detourSbInternalDraw.HasTrampoline)
            {
                Tramp_SpriteBatchInternalDraw(self, texture, ref destination, scaleDestination, ref sourceRectangle, color, rotation, ref origin, effects, depth);
                return;
            }
            _detourSbInternalDraw.Suspend();
            try
            {
                _origSbInternalDraw(self, texture, ref destination, scaleDestination, ref sourceRectangle, color, rotation, ref origin, effects, depth);
            }
            finally
            {
                _detourSbInternalDraw.Resume();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_SpriteBatchInternalDraw(
            SpriteBatch self,
            Texture2D texture,
            ref Vector4 destination,
            bool scaleDestination,
            ref Rectangle? sourceRectangle,
            Color color,
            float rotation,
            ref Vector2 origin,
            SpriteEffects effects,
            float depth)
        {
            int origW = 0, origH = 0;
            if (HdTextureRegistry.HasScaledTextures && texture != null &&
                HdTextureRegistry.TryGetLogicalSize(texture, out origW, out origH))
            {
                float sx = (float)texture.Width / origW;
                float sy = (float)texture.Height / origH;

                Vector4 adjDest = destination;
                Rectangle? adjSrc = sourceRectangle;
                Vector2 adjOrigin = new Vector2(origin.X * sx, origin.Y * sy);

                if (sourceRectangle.HasValue)
                {
                    Rectangle r = sourceRectangle.Value;
                    adjSrc = new Rectangle(
                        (int)Math.Round(r.X * sx),
                        (int)Math.Round(r.Y * sy),
                        Math.Max(1, (int)Math.Round(r.Width * sx)),
                        Math.Max(1, (int)Math.Round(r.Height * sy)));

                    Effect customFx = _getSbCustomEffect != null ? _getSbCustomEffect(self) : null;
                    if (customFx != null)
                        FixOutlineEffectParamsForHd(customFx, r, origW, origH);
                }

                if (scaleDestination)
                {
                    adjDest.Z = destination.Z / sx;
                    adjDest.W = destination.W / sy;
                }

                CallOrigSbInternalDraw(self, texture, ref adjDest, scaleDestination, ref adjSrc, color, rotation, ref adjOrigin, effects, depth);
                return;
            }

            CallOrigSbInternalDraw(self, texture, ref destination, scaleDestination, ref sourceRectangle, color, rotation, ref origin, effects, depth);
        }

        public static void Shutdown()
        {
            foreach (NativeDetour d in Detours)
            {
                try { d.Dispose(); } catch { }
            }
            Detours.Clear();
            EffectCache.Clear();
            OutlineParamCache.Clear();
            _detourSbInternalDraw = null;
            SpriteBatchHdHookActive = false;
            foreach (ShaderSlot slot in WorldSlots)
            {
                if (slot.ActiveEffect != null && !ReferenceEquals(slot.ActiveEffect, slot.OriginalEffect) && !slot.ActiveEffect.IsDisposed)
                {
                    try { slot.ActiveEffect.Dispose(); } catch { }
                }
                slot.ActiveEffect = null;
                slot.OriginalEffect = null;
                slot.IsCustomSm3 = false;
            }
            HdTextureRegistry.Clear();
        }

        /// <summary>
        /// Generic specialization matching UrGenericSpriteBatchBase&lt;TVertex, TRenderParameters&gt;
        /// so our detours have exact calling-convention and struct-array type compatibility.
        /// </summary>
        private static class BatchHookImpl<TVertex, TRenderParams>
            where TVertex : struct
        {
            private delegate void EnqueueSlotDelegate(
                object self,
                Texture2D t0, Texture2D t1, Texture2D t2, Texture2D t3,
                Texture2D t4, Texture2D t5, Texture2D t6, Texture2D t7,
                float posX, float posY, float origX, float origY,
                float w, float h, float rot,
                Color color, Vector2 uv0, Vector2 uv1, TRenderParams rp);

            private static Func<object, VertexDeclaration> _getVertexDecl;
            private static Func<object, GraphicsDevice> _getDevice;
            private static Func<object, Effect> _getEffect;
            private static Func<object, Viewport> _getViewport;
            private static Action<object, Viewport> _setViewport;
            private static Func<object, Matrix> _getMatrix;
            private static Action<object, Matrix> _setMatrix;
            private static Func<object, short[]> _getIndices;
            private static Func<object, TVertex[]> _getVertices;
            private static Action<object, DepthStencilState> _setSavedDepth;
            private static Func<object, bool> _getUseDefaultDepth;
            private static Func<object, BlendState> _getBlendState;
            private static Func<object, RasterizerState> _getRasterizerState;
            private static Func<object, SamplerState[]> _getSamplerStates;
            private static EnqueueSlotDelegate _enqueueSlot;

            private static Func<object, TField> CreateGetter<TField>(FieldInfo fi)
            {
                if (fi == null) return null;
                var dm = new DynamicMethod("get_" + fi.Name, typeof(TField), new[] { typeof(object) }, fi.DeclaringType, true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, fi.DeclaringType);
                il.Emit(OpCodes.Ldfld, fi);
                il.Emit(OpCodes.Ret);
                return (Func<object, TField>)dm.CreateDelegate(typeof(Func<object, TField>));
            }

            private static Action<object, TField> CreateSetter<TField>(FieldInfo fi)
            {
                if (fi == null) return null;
                var dm = new DynamicMethod("set_" + fi.Name, typeof(void), new[] { typeof(object), typeof(TField) }, fi.DeclaringType, true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, fi.DeclaringType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Stfld, fi);
                il.Emit(OpCodes.Ret);
                return (Action<object, TField>)dm.CreateDelegate(typeof(Action<object, TField>));
            }

            private static EnqueueSlotDelegate CompileEnqueueSlot(Type closedBase, Type spriteItemType, MethodInfo getNextSlot, FieldInfo[] texFields, MethodInfo set8, MethodInfo set12)
            {
                Type[] argTypes =
                {
                    typeof(object),
                    typeof(Texture2D), typeof(Texture2D), typeof(Texture2D), typeof(Texture2D),
                    typeof(Texture2D), typeof(Texture2D), typeof(Texture2D), typeof(Texture2D),
                    typeof(float), typeof(float), typeof(float), typeof(float),
                    typeof(float), typeof(float), typeof(float),
                    typeof(Color), typeof(Vector2), typeof(Vector2), typeof(TRenderParams)
                };

                var dm = new DynamicMethod("EnqueueSlotFast", typeof(void), argTypes, closedBase, true);
                ILGenerator il = dm.GetILGenerator();

                LocalBuilder locSlot = il.DeclareLocal(spriteItemType.MakeByRefType());
                Label lblRotated = il.DefineLabel();

                // ref SpriteItem slot = ref self.GetNextSlot();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, closedBase);
                il.Emit(OpCodes.Call, getNextSlot);
                il.Emit(OpCodes.Stloc, locSlot);

                // slot.t0..t7 = arg1..arg8
                for (int i = 0; i < 8; i++)
                {
                    il.Emit(OpCodes.Ldloc, locSlot);
                    il.Emit(OpCodes.Ldarg, 1 + i);
                    il.Emit(OpCodes.Stfld, texFields[i]);
                }

                // if (rot != 0f) goto lblRotated;
                il.Emit(OpCodes.Ldarg, 15);
                il.Emit(OpCodes.Ldc_R4, 0.0f);
                il.Emit(OpCodes.Bne_Un, lblRotated);

                // Non-rotated: slot.Set8(posX - origX, posY - origY, w, h, color, uv0, uv1, rp)
                il.Emit(OpCodes.Ldloc, locSlot);
                il.Emit(OpCodes.Ldarg, 9);
                il.Emit(OpCodes.Ldarg, 11);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Ldarg, 10);
                il.Emit(OpCodes.Ldarg, 12);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Ldarg, 13);
                il.Emit(OpCodes.Ldarg, 14);
                il.Emit(OpCodes.Ldarg, 16);
                il.Emit(OpCodes.Ldarg, 17);
                il.Emit(OpCodes.Ldarg, 18);
                il.Emit(OpCodes.Ldarg, 19);
                il.Emit(OpCodes.Call, set8);
                il.Emit(OpCodes.Ret);

                // Rotated: slot.Set12(posX, posY, -origX, -origY, w, h, (float)Sin(rot), (float)Cos(rot), color, uv0, uv1, rp)
                il.MarkLabel(lblRotated);
                MethodInfo mSin = typeof(Math).GetMethod("Sin", new[] { typeof(double) });
                MethodInfo mCos = typeof(Math).GetMethod("Cos", new[] { typeof(double) });
                il.Emit(OpCodes.Ldloc, locSlot);
                il.Emit(OpCodes.Ldarg, 9);
                il.Emit(OpCodes.Ldarg, 10);
                il.Emit(OpCodes.Ldarg, 11);
                il.Emit(OpCodes.Neg);
                il.Emit(OpCodes.Ldarg, 12);
                il.Emit(OpCodes.Neg);
                il.Emit(OpCodes.Ldarg, 13);
                il.Emit(OpCodes.Ldarg, 14);
                il.Emit(OpCodes.Ldarg, 15);
                il.Emit(OpCodes.Conv_R8);
                il.Emit(OpCodes.Call, mSin);
                il.Emit(OpCodes.Conv_R4);
                il.Emit(OpCodes.Ldarg, 15);
                il.Emit(OpCodes.Conv_R8);
                il.Emit(OpCodes.Call, mCos);
                il.Emit(OpCodes.Conv_R4);
                il.Emit(OpCodes.Ldarg, 16);
                il.Emit(OpCodes.Ldarg, 17);
                il.Emit(OpCodes.Ldarg, 18);
                il.Emit(OpCodes.Ldarg, 19);
                il.Emit(OpCodes.Call, set12);
                il.Emit(OpCodes.Ret);

                return (EnqueueSlotDelegate)dm.CreateDelegate(typeof(EnqueueSlotDelegate));
            }

            private sealed class GpuRingBuffers : IDisposable
            {
                public GraphicsDevice Device;
                public DynamicVertexBuffer VertexBuffer;
                public IndexBuffer IndexBuffer;
                public int VertexCapacity;
                public int VertexCursor;
                public int IndexCapacity;

                public void EnsureCapacity(GraphicsDevice gd, VertexDeclaration decl, int neededVerts, short[] cpuIndices)
                {
                    if (Device != gd || (VertexBuffer != null && (VertexBuffer.IsDisposed || VertexBuffer.IsContentLost)))
                    {
                        Dispose();
                        Device = gd;
                    }

                    // 32768 verts (8192 quads) holds an entire dense frame in a single ring cycle (zero mid-frame Discard renames)
                    int desiredVertCap = Math.Max(32768, neededVerts * 2);
                    if (VertexBuffer == null || VertexCapacity < neededVerts)
                    {
                        if (VertexBuffer != null) VertexBuffer.Dispose();
                        VertexCapacity = Math.Max(desiredVertCap, neededVerts);
                        VertexBuffer = new DynamicVertexBuffer(gd, decl, VertexCapacity, BufferUsage.WriteOnly);
                        VertexCursor = 0;
                    }

                    int neededIndices = cpuIndices != null ? cpuIndices.Length : (neededVerts / 4) * 6;
                    if (IndexBuffer == null || IndexBuffer.IsDisposed || IndexCapacity < neededIndices)
                    {
                        if (IndexBuffer != null) IndexBuffer.Dispose();
                        IndexCapacity = Math.Max(49152, neededIndices);
                        IndexBuffer = new IndexBuffer(gd, IndexElementSize.SixteenBits, IndexCapacity, BufferUsage.WriteOnly);

                        int quadCount = IndexCapacity / 6;
                        short[] idx = new short[quadCount * 6];
                        for (int q = 0; q < quadCount; q++)
                        {
                            int vi = q * 4;
                            int ii = q * 6;
                            idx[ii + 0] = (short)(vi + 0);
                            idx[ii + 1] = (short)(vi + 1);
                            idx[ii + 2] = (short)(vi + 2);
                            idx[ii + 3] = (short)(vi + 1);
                            idx[ii + 4] = (short)(vi + 3);
                            idx[ii + 5] = (short)(vi + 2);
                        }
                        IndexBuffer.SetData(idx);
                    }
                }

                public void Dispose()
                {
                    if (VertexBuffer != null) { try { VertexBuffer.Dispose(); } catch { } VertexBuffer = null; }
                    if (IndexBuffer != null) { try { IndexBuffer.Dispose(); } catch { } IndexBuffer = null; }
                    VertexCapacity = 0;
                    IndexCapacity = 0;
                    VertexCursor = 0;
                }
            }

            private static readonly Dictionary<object, GpuRingBuffers> RingMap = new Dictionary<object, GpuRingBuffers>(8);
            private static object _lastRingSelf;
            private static GpuRingBuffers _lastRing;
            private static GraphicsDevice _boundGd;
            private static DynamicVertexBuffer _boundVb;

            public static void Attach(Type closedBase, ModConfig config)
            {
                const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

                FieldInfo fVertexDecl = null, fDevice = null, fEffect = null, fViewport = null, fMatrix = null;
                FieldInfo fIndices = null, fVertices = null, fSavedDepth = null, fUseDefaultDepth = null;
                FieldInfo fBlendState = null, fRasterizerState = null, fSamplerStates = null, fSpriteItems = null;

                foreach (FieldInfo fi in closedBase.GetFields(bf))
                {
                    Type ft = fi.FieldType;
                    if (ft == typeof(VertexDeclaration)) fVertexDecl = fi;
                    else if (ft == typeof(GraphicsDevice)) fDevice = fi;
                    else if (ft == typeof(Effect)) fEffect = fi;
                    else if (ft == typeof(Viewport)) fViewport = fi;
                    else if (ft == typeof(Matrix)) fMatrix = fi;
                    else if (ft == typeof(short[])) fIndices = fi;
                    else if (ft == typeof(TVertex[])) fVertices = fi;
                    else if (ft == typeof(DepthStencilState)) fSavedDepth = fi;
                    else if (ft == typeof(BlendState)) fBlendState = fi;
                    else if (ft == typeof(RasterizerState)) fRasterizerState = fi;
                    else if (ft == typeof(SamplerState[])) fSamplerStates = fi;
                    else if (ft == typeof(bool) && fi.Name == "p") fUseDefaultDepth = fi;
                    else if (ft.IsArray && ft.GetElementType().IsValueType && ft != typeof(TVertex[]) && ft != typeof(short[]))
                        fSpriteItems = fi;
                }

                if (fUseDefaultDepth == null)
                {
                    int boolIdx = 0;
                    foreach (FieldInfo fi in closedBase.GetFields(bf))
                    {
                        if (fi.FieldType == typeof(bool))
                        {
                            boolIdx++;
                            if (boolIdx == 2) { fUseDefaultDepth = fi; break; }
                        }
                    }
                }

                _getVertexDecl = CreateGetter<VertexDeclaration>(fVertexDecl);
                _getDevice = CreateGetter<GraphicsDevice>(fDevice);
                _getEffect = CreateGetter<Effect>(fEffect);
                _getViewport = CreateGetter<Viewport>(fViewport);
                _setViewport = CreateSetter<Viewport>(fViewport);
                _getMatrix = CreateGetter<Matrix>(fMatrix);
                _setMatrix = CreateSetter<Matrix>(fMatrix);
                _getIndices = CreateGetter<short[]>(fIndices);
                _getVertices = CreateGetter<TVertex[]>(fVertices);
                _setSavedDepth = CreateSetter<DepthStencilState>(fSavedDepth);
                _getUseDefaultDepth = CreateGetter<bool>(fUseDefaultDepth);
                _getBlendState = CreateGetter<BlendState>(fBlendState);
                _getRasterizerState = CreateGetter<RasterizerState>(fRasterizerState);
                _getSamplerStates = CreateGetter<SamplerState[]>(fSamplerStates);

                // 1. Hook SetupEffect (private void b(), 0 params)
                if (config.OptimizeSpriteBatchEffects && _getDevice != null && _getEffect != null && _getMatrix != null)
                {
                    MethodInfo setupMethod = closedBase.GetMethod("b", bf, null, Type.EmptyTypes, null);
                    if (setupMethod != null)
                    {
                        MethodInfo replacement = typeof(BatchHookImpl<TVertex, TRenderParams>)
                            .GetMethod("FastSetupEffect", BindingFlags.NonPublic | BindingFlags.Static);
                        Detours.Add(NativeDetour.Create(setupMethod, replacement, "UrGenericSpriteBatchBase.SetupEffect"));
                        EffectCacheActive = true;
                        ModLogger.Info("Hooked UrGenericSpriteBatchBase.SetupEffect (EffectParameter cache + SM 3.0 World/NVG/Camera uniforms).");
                    }
                }

                // 2. Hook DrawChunk (GPU DynamicVertexBuffer + IndexBuffer + HD LinearClamp)
                if (config.UseGpuDynamicVertexBuffers && _getDevice != null && _getVertices != null && _getIndices != null && _getVertexDecl != null)
                {
                    MethodInfo flushChunk = null;
                    foreach (MethodInfo mi in closedBase.GetMethods(bf))
                    {
                        ParameterInfo[] ps = mi.GetParameters();
                        if (mi.ReturnType == typeof(void) && ps.Length == 4 &&
                            ps[0].ParameterType == typeof(int) &&
                            ps[1].ParameterType == typeof(int) &&
                            typeof(Texture).IsAssignableFrom(ps[2].ParameterType) &&
                            typeof(Texture).IsAssignableFrom(ps[3].ParameterType))
                        {
                            flushChunk = mi;
                            break;
                        }
                    }
                    if (flushChunk != null)
                    {
                        MethodInfo replacement = typeof(BatchHookImpl<TVertex, TRenderParams>)
                            .GetMethod("FastDrawChunk", BindingFlags.NonPublic | BindingFlags.Static);
                        Detours.Add(NativeDetour.Create(flushChunk, replacement, "UrGenericSpriteBatchBase.DrawChunk"));
                        GpuBuffersActive = true;
                        ModLogger.Info("Hooked UrGenericSpriteBatchBase.DrawChunk (GPU DynamicVertexBuffer + IndexBuffer).");
                    }
                }

                // 3. Hook EnqueueSprite (0x004085f4) for automatic 2x/4x HD texture UV & screen-size scaling
                if (config.EnableHdTextureOverrides && fSpriteItems != null)
                {
                    AttachHdScalingHook(closedBase, fSpriteItems.FieldType.GetElementType(), bf);
                }
            }

            private static void AttachHdScalingHook(Type closedBase, Type spriteItemType, BindingFlags bf)
            {
                try
                {
                    // Find 16-param enqueue method: (Texture2D x8, Vector2, Rectangle?, Color, float, Vector2, Vector2, SpriteEffects, TRenderParams)
                    MethodInfo enqueueMethod = null;
                    foreach (MethodInfo mi in closedBase.GetMethods(bf))
                    {
                        ParameterInfo[] ps = mi.GetParameters();
                        if (mi.ReturnType == typeof(void) && ps.Length == 16 &&
                            ps[0].ParameterType == typeof(Texture2D) &&
                            ps[7].ParameterType == typeof(Texture2D) &&
                            ps[8].ParameterType == typeof(Vector2) &&
                            ps[9].ParameterType == typeof(Rectangle?) &&
                            ps[10].ParameterType == typeof(Color) &&
                            ps[11].ParameterType == typeof(float) &&
                            ps[12].ParameterType == typeof(Vector2) &&
                            ps[13].ParameterType == typeof(Vector2) &&
                            ps[14].ParameterType == typeof(SpriteEffects) &&
                            ps[15].ParameterType == typeof(TRenderParams))
                        {
                            enqueueMethod = mi;
                            break;
                        }
                    }
                    if (enqueueMethod == null) return;

                    // Find GetNextSlot(): SpriteItem& ()
                    MethodInfo getNextSlot = null;
                    foreach (MethodInfo mi in closedBase.GetMethods(bf))
                    {
                        if (mi.GetParameters().Length == 0 && mi.ReturnType.IsByRef && mi.ReturnType.GetElementType() == spriteItemType)
                        {
                            getNextSlot = mi;
                            break;
                        }
                    }
                    if (getNextSlot == null) return;

                    // Find 8 Texture2D fields and Set8/Set12 methods on nested SpriteItem struct
                    var texFields = new List<FieldInfo>(8);
                    foreach (FieldInfo fi in spriteItemType.GetFields(bf))
                    {
                        if (fi.FieldType == typeof(Texture2D))
                            texFields.Add(fi);
                    }
                    if (texFields.Count < 8) return;

                    MethodInfo set8 = null, set12 = null;
                    foreach (MethodInfo mi in spriteItemType.GetMethods(bf))
                    {
                        ParameterInfo[] ps = mi.GetParameters();
                        if (mi.ReturnType != typeof(void)) continue;
                        if (ps.Length == 8 && ps[0].ParameterType == typeof(float) && ps[4].ParameterType == typeof(Color) && ps[7].ParameterType == typeof(TRenderParams))
                            set8 = mi;
                        else if (ps.Length == 12 && ps[0].ParameterType == typeof(float) && ps[8].ParameterType == typeof(Color) && ps[11].ParameterType == typeof(TRenderParams))
                            set12 = mi;
                    }
                    if (set8 == null || set12 == null) return;

                    _enqueueSlot = CompileEnqueueSlot(closedBase, spriteItemType, getNextSlot, texFields.ToArray(), set8, set12);
                    MethodInfo replacement = typeof(BatchHookImpl<TVertex, TRenderParams>)
                        .GetMethod("FastEnqueueSprite", BindingFlags.NonPublic | BindingFlags.Static);
                    Detours.Add(NativeDetour.Create(enqueueMethod, replacement, "UrGenericSpriteBatchBase.EnqueueSprite"));
                    HdScalingHookActive = true;
                    ModLogger.Info("Hooked UrGenericSpriteBatchBase.EnqueueSprite (automatic 2x/4x HD texture UV & size scaling).");
                }
                catch (Exception ex)
                {
                    ModLogger.Warn("Could not attach HD texture scaling hook: " + ex.Message);
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void FastEnqueueSprite(
                object self,
                Texture2D t0, Texture2D t1, Texture2D t2, Texture2D t3,
                Texture2D t4, Texture2D t5, Texture2D t6, Texture2D t7,
                Vector2 position, Rectangle? sourceRect, Color color,
                float rotation, Vector2 origin, Vector2 scale,
                SpriteEffects effects, TRenderParams renderParams)
            {
                if (t0 == null) return;

                int logicalW = 0, logicalH = 0;
                bool isScaledHd = HdTextureRegistry.HasScaledTextures && HdTextureRegistry.TryGetLogicalSize(t0, out logicalW, out logicalH);
                if (!isScaledHd)
                {
                    logicalW = t0.Width;
                    logicalH = t0.Height;
                }

                float invW = 1.0f / logicalW;
                float invH = 1.0f / logicalH;
                origin *= scale;

                float w, h;
                Vector2 uv0, uv1;
                if (sourceRect.HasValue)
                {
                    Rectangle r = sourceRect.Value;
                    w = r.Width * scale.X;
                    h = r.Height * scale.Y;
                    uv0 = new Vector2(r.X * invW, r.Y * invH);
                    uv1 = new Vector2((r.X + r.Width) * invW, (r.Y + r.Height) * invH);

                    // Prevent bilinear atlas-bleed hairline seams between adjacent sprites in tightly packed
                    // tilesets (floor\interior, walls\metro, etc.) when LinearClamp filtering is enabled on HD textures!
                    if (_config != null && _config.HdTextureLinearFilter &&
                        (isScaledHd || (HdTextureRegistry.HasAnyHdTextures && HdTextureRegistry.IsHdTexture(t0))))
                    {
                        float epsU = 0.75f / t0.Width;
                        float epsV = 0.75f / t0.Height;
                        if (uv1.X - uv0.X > epsU * 2.5f) { uv0.X += epsU; uv1.X -= epsU; }
                        if (uv1.Y - uv0.Y > epsV * 2.5f) { uv0.Y += epsV; uv1.Y -= epsV; }
                    }
                }
                else
                {
                    w = logicalW * scale.X;
                    h = logicalH * scale.Y;
                    uv0 = Vector2.Zero;
                    uv1 = Vector2.One;
                }

                if ((effects & SpriteEffects.FlipVertically) != 0)
                {
                    float tmp = uv1.Y;
                    uv1.Y = uv0.Y;
                    uv0.Y = tmp;
                }
                if ((effects & SpriteEffects.FlipHorizontally) != 0)
                {
                    float tmp = uv1.X;
                    uv1.X = uv0.X;
                    uv0.X = tmp;
                }

                _enqueueSlot(self, t0, t1, t2, t3, t4, t5, t6, t7,
                    position.X, position.Y, origin.X, origin.Y, w, h, rotation,
                    color, uv0, uv1, renderParams);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void FastSetupEffect(object self)
            {
                _curEffectSetups++;
                _boundGd = null; // Invalidate VB bind cache on new batch Begin/End cycle
                _boundVb = null;
                GraphicsDevice gd = _getDevice(self);
                if (gd == null) return;

                if (_getBlendState != null)
                    gd.BlendState = _getBlendState(self);

                if (_getSamplerStates != null)
                {
                    SamplerState[] samplers = _getSamplerStates(self);
                    if (samplers != null)
                    {
                        for (int i = 0; i < samplers.Length; i++)
                            gd.SamplerStates[i] = samplers[i];
                    }
                }

                if (_getRasterizerState != null)
                    gd.RasterizerState = _getRasterizerState(self);

                if (_setSavedDepth != null)
                    _setSavedDepth(self, gd.DepthStencilState);

                bool useDefaultDepth = _getUseDefaultDepth == null || _getUseDefaultDepth(self);
                gd.DepthStencilState = useDefaultDepth ? DepthStencilState.Default : DepthStencilState.DepthRead;

                Viewport curVp = gd.Viewport;
                Viewport cachedVp = _getViewport(self);
                Matrix proj;
                if (curVp.Width != cachedVp.Width || curVp.Height != cachedVp.Height)
                {
                    float invW = curVp.Width > 0 ? (1.0f / curVp.Width) : 0f;
                    float invH = curVp.Height > 0 ? (-1.0f / curVp.Height) : 0f;
                    proj = new Matrix
                    {
                        M11 = invW * 2f,
                        M22 = invH * 2f,
                        M33 = 1f,
                        M44 = 1f,
                        M41 = -1f - invW,
                        M42 = 1f - invH
                    };
                    _setMatrix(self, proj);
                    _setViewport(self, curVp);
                }
                else
                {
                    proj = _getMatrix(self);
                }

                Effect effect = _getEffect(self);
                if (effect == null) return;

                // Seamless live substitution for F11 hot-reloaded SM 3.0 World / NVG / Camera shaders
                effect = ResolveSubstitutedEffect(effect);

                CachedEffectHandles h = GetCachedHandles(effect);
                if (h.DitherThresholdMatrix != null && !h.DitherUploaded)
                {
                    h.DitherThresholdMatrix.SetValue(StaticBayerDitherMatrix);
                    h.DitherUploaded = true;
                }
                if (h.MatrixTransform != null)
                    h.MatrixTransform.SetValue(proj);
                if (h.TargetSize != null)
                    h.TargetSize.SetValue(new Vector2(curVp.Width, curVp.Height));

                if (_config != null)
                {
                    if (h.IsOmniSm3)
                    {
                        h.WorldShaderEnabled.SetValue(_config.EnableWorldShader ? 1.0f : 0.0f);
                        if (h.WorldBumpStrength != null) h.WorldBumpStrength.SetValue(_config.WorldBumpStrength);
                        if (h.WorldSpecularStrength != null) h.WorldSpecularStrength.SetValue(_config.WorldSpecularStrength);
                        if (h.WorldReliefDepth != null) h.WorldReliefDepth.SetValue(_config.WorldReliefDepth);
                        if (h.WorldLightingContrast != null) h.WorldLightingContrast.SetValue(_config.WorldLightingContrast);
                        if (h.SmoothWorldFog != null) h.SmoothWorldFog.SetValue(_config.SmoothWorldFog ? 1.0f : 0.0f);
                        if (h.SmoothWorldDither != null) h.SmoothWorldDither.SetValue(_config.SmoothWorldDither ? 1.0f : 0.0f);
                    }
                    else if (h.IsNvgSm3)
                    {
                        h.NvgEnabled.SetValue(_config.EnableNightvisionShader ? 1.0f : 0.0f);
                        if (h.NvgWhitePhosphor != null) h.NvgWhitePhosphor.SetValue(_config.NvgWhitePhosphor ? 1.0f : 0.0f);
                        if (h.NvgGain != null) h.NvgGain.SetValue(_config.NvgGain);
                        if (h.NvgBumpStrength != null) h.NvgBumpStrength.SetValue(_config.NvgBumpStrength);
                        if (h.NvgGrainStrength != null) h.NvgGrainStrength.SetValue(_config.NvgGrainStrength);
                        if (h.NvgScanlineStrength != null) h.NvgScanlineStrength.SetValue(_config.NvgScanlineStrength);
                        if (h.SmoothWorldFog != null) h.SmoothWorldFog.SetValue(_config.SmoothWorldFog ? 1.0f : 0.0f);
                        if (h.SmoothWorldDither != null) h.SmoothWorldDither.SetValue(_config.SmoothWorldDither ? 1.0f : 0.0f);
                    }
                    else if (h.IsCameraSm3)
                    {
                        h.CameraShaderEnabled.SetValue(_config.EnableCameraShader ? 1.0f : 0.0f);
                        if (h.CameraScanlineStrength != null) h.CameraScanlineStrength.SetValue(_config.CameraScanlineStrength);
                        if (h.CameraNoiseStrength != null) h.CameraNoiseStrength.SetValue(_config.CameraNoiseStrength);
                        if (h.CameraTintMode != null) h.CameraTintMode.SetValue((float)_config.CameraTintMode);
                        if (h.CameraTime != null) h.CameraTime.SetValue(_elapsedTime);
                        if (h.SmoothWorldFog != null) h.SmoothWorldFog.SetValue(_config.SmoothWorldFog ? 1.0f : 0.0f);
                        if (h.SmoothWorldDither != null) h.SmoothWorldDither.SetValue(_config.SmoothWorldDither ? 1.0f : 0.0f);
                    }
                }

                if (h.FirstPass != null)
                {
                    h.FirstPass.Apply();
                }
                else
                {
                    if (effect.CurrentTechnique == null && effect.Techniques.Count > 0)
                        effect.CurrentTechnique = effect.Techniques[0];
                    effect.CurrentTechnique.Passes[0].Apply();
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void FastDrawChunk(object self, int start, int end, Texture tex0, Texture tex1)
            {
                if (start == end) return;
                int vertCount = end - start;
                int primCount = (vertCount / 4) * 2;
                if (primCount <= 0) return;

                _curDrawCalls++;
                _curQuads += vertCount / 4;

                GraphicsDevice gd = _getDevice(self);
                TVertex[] vertices = _getVertices(self);
                short[] indices = _getIndices(self);
                VertexDeclaration decl = _getVertexDecl(self);

                // Optional LinearClamp 2x2 supersampling for overridden HD textures (paired with 0.75-texel
                // UV inset in FastEnqueueSprite to eliminate sprite-atlas edge bleeding!)
                SamplerState savedS0 = null;
                if (_config != null && _config.HdTextureLinearFilter &&
                    HdTextureRegistry.HasAnyHdTextures && tex0 != null && HdTextureRegistry.IsHdTexture(tex0))
                {
                    savedS0 = gd.SamplerStates[0];
                    if (savedS0 != SamplerState.LinearClamp)
                        gd.SamplerStates[0] = SamplerState.LinearClamp;
                    else
                        savedS0 = null;
                }

                try
                {
                    GpuRingBuffers ring;
                    if (ReferenceEquals(self, _lastRingSelf) && _lastRing != null)
                    {
                        ring = _lastRing;
                    }
                    else
                    {
                        if (!RingMap.TryGetValue(self, out ring))
                        {
                            ring = new GpuRingBuffers();
                            RingMap[self] = ring;
                        }
                        _lastRingSelf = self;
                        _lastRing = ring;
                    }

                    ring.EnsureCapacity(gd, decl, vertCount, indices);

                    SetDataOptions opt = SetDataOptions.NoOverwrite;
                    if (ring.VertexCursor + vertCount > ring.VertexCapacity)
                    {
                        ring.VertexCursor = 0;
                        opt = SetDataOptions.Discard;
                    }

                    int stride = decl.VertexStride;
                    ring.VertexBuffer.SetData(
                        ring.VertexCursor * stride,
                        vertices,
                        0,
                        vertCount,
                        stride,
                        opt);

                    // Avoid redundant D3D9 SetStreamSource / SetIndices calls across consecutive chunks,
                    // while ALWAYS verifying live gd.Indices against our (0,1,2, 1,3,2) quad IndexBuffer
                    // (XNA SpriteBatch uses a different index order and overwrites gd.Indices between batches!).
                    if (!ReferenceEquals(_boundGd, gd) || !ReferenceEquals(_boundVb, ring.VertexBuffer))
                    {
                        gd.SetVertexBuffer(ring.VertexBuffer);
                        _boundGd = gd;
                        _boundVb = ring.VertexBuffer;
                    }
                    if (!ReferenceEquals(gd.Indices, ring.IndexBuffer))
                    {
                        gd.Indices = ring.IndexBuffer;
                    }

                    gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, ring.VertexCursor, 0, vertCount, 0, primCount);

                    ring.VertexCursor += vertCount;
                }
                catch
                {
                    _boundGd = null;
                    gd.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, vertices, 0, vertCount, indices, 0, primCount, decl);
                }
                finally
                {
                    if (savedS0 != null)
                        gd.SamplerStates[0] = savedS0;
                }
            }
        }
    }
}
