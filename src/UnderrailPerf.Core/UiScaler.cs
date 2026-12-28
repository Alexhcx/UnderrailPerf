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
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace UnderrailPerf.Core
{
    public enum UiScaleGroup
    {
        None = 0,
        Portraits = 1,       // Top-Left Player Portrait + Life on Rails CompanionHud + Target Portrait
        ActionBar = 2,       // Bottom-Center Quick Invoker + XP Bar + Weapon/Utility Belt
        CombatLog = 3,       // Bottom-Left Combat / Dialog Feed
        SystemMenu = 4,      // Top-Right Character/Inventory/Map/Help Bar + Zone Security Icons
        CombatControls = 5,  // Bottom-Right Turn-Based Combat / End Turn / AP & MP Bar
        Windows = 6          // Center Modal Windows (Inventory, Character Sheet, Crafting, Dialog, Merchant)
    }

    /// <summary>
    /// Independent Per-Element GPU UI Scaler for Underrail (2560x1600 / 4K friendly).
    /// Scales individual HUD clusters and modal windows via XNA SpriteBatch Matrix transforms
    /// anchored to each element's exact screen corner/edge, while transparently inverse-transforming
    /// MouseState for hit-testing (euz.a), clicks/drags/scroll (euz.ag5), and GraphicsDevice
    /// ScissorRectangles (with zero double-scaling and 100% compatibility with Life on Rails CompanionHud).
    /// </summary>
    public static class UiScaler
    {
        private struct WidgetTransform
        {
            public float Scale;
            public float AnchorX;
            public float AnchorY;
        }

        private static ModConfig _config;
        private static UnderrailReflection _refl;
        private static bool _ready;

        // Instance-method proxy for GraphicsDevice.get_ScissorRectangle():
        // On 32-bit .NET x86 __fastcall, an instance method returning a >8-byte struct (16-byte Rectangle)
        // passes ECX=this, EDX=retBufPtr (whereas a static method passes ECX=retBufPtr, EDX=arg0!).
        // Using instance methods on this proxy guarantees 100% exact x86 ABI compatibility!
        private sealed class ScissorHookProxy
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            public Rectangle Tramp_GetScissor()
            {
                if (_lastViewportW == -999999)
                    throw new InvalidOperationException("Tramp_GetScissor");
                return Rectangle.Empty;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public Rectangle Hook_GetScissor()
            {
                if (_isScalingDraw && !_bypassScissorHook && ReferenceEquals(this, _activeDrawGd))
                    return _virtualScissor;
                if (_detourGetScissor != null && _detourGetScissor.HasTrampoline)
                    return Tramp_GetScissor();

                _detourGetScissor.Suspend();
                try
                {
                    return _origGetScissor((GraphicsDevice)(object)this);
                }
                finally
                {
                    _detourGetScissor.Resume();
                }
            }
        }

        // Lock-free x86 trampoline detours
        private static NativeDetour _detourEuzIv;
        private static NativeDetour _detourEuzAg5;
        private static NativeDetour _detourEuzHitTest;
        private static NativeDetour _detourCtxBegin;
        private static NativeDetour _detourSetScissor;
        private static NativeDetour _detourGetScissor;

        // Fallback invokers if a trampoline cannot be built
        private static Action<object, object, object> _origEuzIv;
        private static Action<object, object> _origEuzAg5;
        private static Func<object, MouseState, object> _origEuzHitTest;
        private static Action<object, RasterizerState> _origCtxBegin;
        private static Action<GraphicsDevice, Rectangle> _origSetScissor;
        private static Func<GraphicsDevice, Rectangle> _origGetScissor;

        // Zero-allocation DynamicMethod field/method delegates
        private static Func<object, IList> _getChildren;
        private static Func<object, bool> _getVisible;
        private static Func<object, bool> _getEnabled;
        private static Func<object, bool> _getBlocked;
        private static Action<object, object> _runHudSelfEvents;
        private static Func<object, Point> _getScreenPos;
        private static Func<object, object> _getSizeObj;
        private static Func<object, int> _getSizeW;
        private static Func<object, int> _getSizeH;
        private static Action<object, object, object> _callVirtIv;
        private static Action<object, object> _callVirtAg5;
        private static Func<object, MouseState> _getFrameMouse;
        private static Action<object, MouseState> _setFrameMouse;
        private static Action<object> _ctxEnd;
        private static Func<object, SpriteBatch> _ctxGetSb;
        private static Func<object, GraphicsDevice> _ctxGetGd;
        private static Func<object, SpriteSortMode> _ctxGetSortMode;
        private static Func<object, BlendState> _ctxGetBlendState;
        private static Func<object, object> _ctxGetCustomBatch;
        private static Action<object, object> _ctxSetCustomBatch;
        private static Func<SpriteBatch, bool> _sbInBeginEnd;
        private static int _loggedDrawErrors;

        // ci3 HUD field getters
        private static Func<object, object> _getPlayerPortrait;
        private static Func<object, object> _getTargetPortrait;
        private static Func<object, object> _getSystemMenu;
        private static Func<object, object> _getZoneSecurity;
        private static Func<object, object> _getActionBar;
        private static Func<object, object> _getXpBar;
        private static Func<object, object> _getBeltBar;
        private static Func<object, object> _getCombatLog;
        private static Func<object, object> _getCombatControls;
        private static Func<object, object> _getPlayfield;
        private static readonly List<Func<object, object>> _getSmallButtons = new List<Func<object, object>>();

        // Active HUD root & reusable scratch containers (zero per-frame GC allocations!)
        private static object _activeHudRoot;
        private static readonly List<object> _childSnapshot = new List<object>(32);
        private static int _lastViewportW = 1920;
        private static int _lastViewportH = 1080;

        // Active draw-time matrix & virtual scissor state
        private static bool _isScalingDraw;
        private static float _activeScale = 1.0f;
        private static float _activeAnchorX;
        private static float _activeAnchorY;
        private static Matrix _activeMatrix = Matrix.Identity;
        private static Rectangle _virtualScissor;
        private static bool _bypassScissorHook;
        private static GraphicsDevice _activeDrawGd;

        public static bool IsReady { get { return _ready; } }
        public static bool IsScalingDraw { get { return _isScalingDraw; } }
        public static Matrix ActiveMatrix { get { return _activeMatrix; } }

        public static bool HasAnyCustomScale()
        {
            if (_config == null || !_config.EnableUiScaling) return false;
            return Math.Abs(_config.UiScalePortraits - 1.0f) > 0.005f ||
                   Math.Abs(_config.UiScaleActionBar - 1.0f) > 0.005f ||
                   Math.Abs(_config.UiScaleCombatLog - 1.0f) > 0.005f ||
                   Math.Abs(_config.UiScaleSystemMenu - 1.0f) > 0.005f ||
                   Math.Abs(_config.UiScaleCombatControls - 1.0f) > 0.005f ||
                   Math.Abs(_config.UiScaleWindows - 1.0f) > 0.005f;
        }

        public static void Initialize(UnderrailReflection refl, ModConfig config)
        {
            _refl = refl;
            _config = config;
            _ready = false;

            if (refl == null || refl.HudRootType == null || refl.UiControlBaseType == null ||
                refl.UiControlDrawMethod == null || refl.UiControlUpdateMethod == null ||
                refl.UiControlHitTestMethod == null || refl.UiCtxBeginMethod == null || refl.UiCtxEndMethod == null ||
                refl.UiControlChildrenField == null || refl.UiFrameMouseField == null)
            {
                ModLogger.Warn("UiScaler: Required HUD/UI symbols not found; per-element UI scaling disabled.");
                return;
            }

            try
            {
                _getChildren = CompileFieldGetter<IList>(refl.UiControlChildrenField);
                _getVisible = CompileBoolFunc0(refl.UiControlVisibleMethod);
                _getEnabled = CompileBoolFunc0(refl.UiControlEnabledMethod);
                CompileHudSelfUpdateFromAg5(refl.UiControlUpdateMethod, refl.UiControlBaseType, refl.UiFrameType);
                if (refl.UiControlScreenPosMethod != null)
                    _getScreenPos = CompilePointFunc0(refl.UiControlScreenPosMethod);
                if (refl.UiControlSizeMethod != null)
                {
                    _getSizeObj = CompileObjFunc0(refl.UiControlSizeMethod);
                    Type szType = refl.UiControlSizeMethod.ReturnType;
                    FieldInfo fw = szType.GetField("c", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    FieldInfo fh = szType.GetField("d", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (fw != null && fh != null)
                    {
                        _getSizeW = CompileIntGetter(fw);
                        _getSizeH = CompileIntGetter(fh);
                    }
                }

                _callVirtIv = CompileVirtAction2(refl.UiControlDrawMethod);
                _callVirtAg5 = CompileVirtAction1(refl.UiControlUpdateMethod);
                _getFrameMouse = CompileFieldGetter<MouseState>(refl.UiFrameMouseField);
                _setFrameMouse = CompileFieldSetter<MouseState>(refl.UiFrameMouseField);

                _ctxEnd = CompileAction0(refl.UiCtxEndMethod);
                _ctxGetSb = CompileFieldGetter<SpriteBatch>(refl.UiCtxSpriteBatchField);
                _ctxGetGd = CompileFieldGetter<GraphicsDevice>(refl.UiCtxGraphicsDeviceField);
                _ctxGetSortMode = CompileFieldGetter<SpriteSortMode>(refl.UiCtxSortModeField);
                _ctxGetBlendState = CompileFieldGetter<BlendState>(refl.UiCtxBlendStateField);
                if (refl.UiCtxCustomBatchField != null)
                {
                    _ctxGetCustomBatch = CompileFieldGetterObj(refl.UiCtxCustomBatchField);
                    _ctxSetCustomBatch = CompileFieldSetterObj(refl.UiCtxCustomBatchField);
                }

                FieldInfo fInBegin = typeof(SpriteBatch).GetField("inBeginEndPair", BindingFlags.Instance | BindingFlags.NonPublic);
                if (fInBegin != null)
                    _sbInBeginEnd = CompileTypedFieldGetter<SpriteBatch, bool>(fInBegin);

                // Compile ci3 HUD field getters
                _getPlayerPortrait = CompileFieldGetterObj(refl.HudPlayerPortraitField);
                _getTargetPortrait = CompileFieldGetterObj(refl.HudTargetPortraitField);
                _getSystemMenu = CompileFieldGetterObj(refl.HudSystemMenuField);
                _getZoneSecurity = CompileFieldGetterObj(refl.HudZoneSecurityField);
                _getActionBar = CompileFieldGetterObj(refl.HudActionBarField);
                _getXpBar = CompileFieldGetterObj(refl.HudXpBarField);
                _getBeltBar = CompileFieldGetterObj(refl.HudBeltBarField);
                _getCombatLog = CompileFieldGetterObj(refl.HudCombatLogField);
                _getCombatControls = CompileFieldGetterObj(refl.HudCombatControlsField);
                _getPlayfield = CompileFieldGetterObj(refl.HudPlayfieldField);
                _getSmallButtons.Clear();
                foreach (FieldInfo fi in refl.HudSmallButtonFields)
                {
                    var g = CompileFieldGetterObj(fi);
                    if (g != null) _getSmallButtons.Add(g);
                }

                // Build fallback non-virtual invokers & install lock-free x86 trampoline detours
                _origEuzIv = CompileNonVirtAction2(refl.UiControlDrawMethod);
                _origEuzAg5 = CompileNonVirtAction1(refl.UiControlUpdateMethod);
                _origEuzHitTest = CompileHitTestInvoker(refl.UiControlHitTestMethod);
                _origCtxBegin = CompileNonVirtAction1Typed<RasterizerState>(refl.UiCtxBeginMethod);

                PropertyInfo scissorProp = typeof(GraphicsDevice).GetProperty("ScissorRectangle", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo setScissor = scissorProp != null ? scissorProp.GetSetMethod() : null;
                MethodInfo getScissor = scissorProp != null ? scissorProp.GetGetMethod() : null;

                _detourEuzIv = NativeDetour.CreateWithTrampoline(
                    refl.UiControlDrawMethod,
                    typeof(UiScaler).GetMethod("Hook_EuzIv", BindingFlags.NonPublic | BindingFlags.Static),
                    typeof(UiScaler).GetMethod("Tramp_EuzIv", BindingFlags.NonPublic | BindingFlags.Static),
                    "euz.iv");

                _detourEuzAg5 = NativeDetour.CreateWithTrampoline(
                    refl.UiControlUpdateMethod,
                    typeof(UiScaler).GetMethod("Hook_EuzAg5", BindingFlags.NonPublic | BindingFlags.Static),
                    typeof(UiScaler).GetMethod("Tramp_EuzAg5", BindingFlags.NonPublic | BindingFlags.Static),
                    "euz.ag5");

                _detourEuzHitTest = NativeDetour.CreateWithTrampoline(
                    refl.UiControlHitTestMethod,
                    typeof(UiScaler).GetMethod("Hook_EuzHitTest", BindingFlags.NonPublic | BindingFlags.Static),
                    typeof(UiScaler).GetMethod("Tramp_EuzHitTest", BindingFlags.NonPublic | BindingFlags.Static),
                    "euz.HitTest");

                _detourCtxBegin = NativeDetour.CreateWithTrampoline(
                    refl.UiCtxBeginMethod,
                    typeof(UiScaler).GetMethod("Hook_CtxBegin", BindingFlags.NonPublic | BindingFlags.Static),
                    typeof(UiScaler).GetMethod("Tramp_CtxBegin", BindingFlags.NonPublic | BindingFlags.Static),
                    "cp9.Begin");

                if (setScissor != null && getScissor != null)
                {
                    _origSetScissor = (Action<GraphicsDevice, Rectangle>)Delegate.CreateDelegate(typeof(Action<GraphicsDevice, Rectangle>), setScissor);
                    _origGetScissor = (Func<GraphicsDevice, Rectangle>)Delegate.CreateDelegate(typeof(Func<GraphicsDevice, Rectangle>), getScissor);

                    _detourSetScissor = NativeDetour.CreateWithTrampoline(
                        setScissor,
                        typeof(UiScaler).GetMethod("Hook_SetScissor", BindingFlags.NonPublic | BindingFlags.Static),
                        typeof(UiScaler).GetMethod("Tramp_SetScissor", BindingFlags.NonPublic | BindingFlags.Static),
                        "GraphicsDevice.set_ScissorRectangle");

                    _detourGetScissor = NativeDetour.CreateWithTrampoline(
                        getScissor,
                        typeof(ScissorHookProxy).GetMethod("Hook_GetScissor", BindingFlags.Public | BindingFlags.Instance),
                        typeof(ScissorHookProxy).GetMethod("Tramp_GetScissor", BindingFlags.Public | BindingFlags.Instance),
                        "GraphicsDevice.get_ScissorRectangle");
                }

                _ready = true;
                ModLogger.Info(string.Format(
                    "UiScaler ready (Per-Element GPU HUD Scaling, CustomBatch={0}, SelfUpdate={1}, Trampolines: iv={2}, ag5={3}, hit={4}, begin={5}, scissor={6}).",
                    refl.UiCtxCustomBatchField != null ? (refl.UiCtxCustomBatchField.FieldType.Name + "." + refl.UiCtxCustomBatchField.Name) : "none",
                    _runHudSelfEvents != null && _getBlocked != null,
                    _detourEuzIv.HasTrampoline, _detourEuzAg5.HasTrampoline, _detourEuzHitTest.HasTrampoline,
                    _detourCtxBegin.HasTrampoline, _detourSetScissor != null && _detourSetScissor.HasTrampoline));
            }
            catch (Exception ex)
            {
                ModLogger.Error("UiScaler initialization failed", ex);
                Shutdown();
            }
        }

        public static void Shutdown()
        {
            _ready = false;
            _isScalingDraw = false;
            _activeHudRoot = null;
            DisposeDetour(ref _detourEuzIv);
            DisposeDetour(ref _detourEuzAg5);
            DisposeDetour(ref _detourEuzHitTest);
            DisposeDetour(ref _detourCtxBegin);
            DisposeDetour(ref _detourSetScissor);
            DisposeDetour(ref _detourGetScissor);
        }

        private static void DisposeDetour(ref NativeDetour d)
        {
            if (d != null) { try { d.Dispose(); } catch { } d = null; }
        }

        // ====================================================================
        // Widget Classification & Pure Screen-Anchor Coordinate Math
        // ====================================================================
        public static Vector2 TransformPoint(float x, float y, float scale, float anchorX, float anchorY)
        {
            return new Vector2(anchorX + (x - anchorX) * scale, anchorY + (y - anchorY) * scale);
        }

        public static Point InverseTransformPoint(int x, int y, float scale, float anchorX, float anchorY)
        {
            float inv = 1.0f / scale;
            return new Point(
                (int)Math.Round(anchorX + (x - anchorX) * inv),
                (int)Math.Round(anchorY + (y - anchorY) * inv));
        }

        public static Matrix BuildAnchorMatrix(float scale, float anchorX, float anchorY)
        {
            return Matrix.CreateTranslation(-anchorX, -anchorY, 0f) *
                   Matrix.CreateScale(scale, scale, 1f) *
                   Matrix.CreateTranslation(anchorX, anchorY, 0f);
        }

        private static bool TryGetWidgetTransform(object hudRoot, object child, int vpW, int vpH, out WidgetTransform wt)
        {
            wt = default(WidgetTransform);
            if (hudRoot == null || child == null || _config == null || !_config.EnableUiScaling)
                return false;

            // Never scale the Playfield (ci3.t)
            if (_getPlayfield != null && ReferenceEquals(child, _getPlayfield(hudRoot)))
                return false;

            // 1. Player Portrait (ci3.g) & Life on Rails CompanionHud portrait (extra dl5 on top-left)
            if ((_getPlayerPortrait != null && ReferenceEquals(child, _getPlayerPortrait(hudRoot))) ||
                (_refl.PortraitPanelType != null && child.GetType() == _refl.PortraitPanelType &&
                 !(_getTargetPortrait != null && ReferenceEquals(child, _getTargetPortrait(hudRoot)))))
            {
                return MakeTransform(_config.UiScalePortraits, 0f, 0f, out wt);
            }

            // 2. Target Portrait (ci3.h) — anchor at its own top-center so it scales cleanly in place
            if (_getTargetPortrait != null && ReferenceEquals(child, _getTargetPortrait(hudRoot)))
            {
                float ax = vpW * 0.5f;
                float ay = 0f;
                if (_getScreenPos != null)
                {
                    Point p = _getScreenPos(child);
                    int w = GetControlWidth(child);
                    ax = p.X + w * 0.5f;
                    ay = Math.Max(0, p.Y);
                }
                return MakeTransform(_config.UiScalePortraits, ax, ay, out wt);
            }

            // 3. Top-Right System Menu Bar (ci3.i) & Zone Security Icons (ci3.p)
            if ((_getSystemMenu != null && ReferenceEquals(child, _getSystemMenu(hudRoot))) ||
                (_getZoneSecurity != null && ReferenceEquals(child, _getZoneSecurity(hudRoot))))
            {
                return MakeTransform(_config.UiScaleSystemMenu, vpW, 0f, out wt);
            }

            // 4. Bottom-Center Action Bar cluster: Hotbar (j) + XP Bar (k) + Weapon/Utility Belt (l)
            if ((_getActionBar != null && ReferenceEquals(child, _getActionBar(hudRoot))) ||
                (_getXpBar != null && ReferenceEquals(child, _getXpBar(hudRoot))) ||
                (_getBeltBar != null && ReferenceEquals(child, _getBeltBar(hudRoot))))
            {
                return MakeTransform(_config.UiScaleActionBar, vpW * 0.5f, vpH, out wt);
            }

            // 5. Bottom-Left Combat / Dialog Log (ci3.m)
            if (_getCombatLog != null && ReferenceEquals(child, _getCombatLog(hudRoot)))
            {
                return MakeTransform(_config.UiScaleCombatLog, 0f, vpH, out wt);
            }

            // 6. Bottom-Right Turn-Based Combat Controls (ci3.o)
            if (_getCombatControls != null && ReferenceEquals(child, _getCombatControls(hudRoot)))
            {
                return MakeTransform(_config.UiScaleCombatControls, vpW, vpH, out wt);
            }

            // 7. Small HUD corner buttons (ci3.u..y: stealth, zoom, combat toggles) -> follow their corner's group!
            for (int i = 0; i < _getSmallButtons.Count; i++)
            {
                if (ReferenceEquals(child, _getSmallButtons[i](hudRoot)))
                {
                    if (_getScreenPos != null)
                    {
                        Point p = _getScreenPos(child);
                        if (p.X < vpW / 3)
                            return MakeTransform(_config.UiScaleCombatLog, 0f, vpH, out wt);
                        if (p.X > (vpW * 2) / 3)
                            return MakeTransform(_config.UiScaleCombatControls, vpW, vpH, out wt);
                    }
                    return MakeTransform(_config.UiScaleActionBar, vpW * 0.5f, vpH, out wt);
                }
            }

            // 8. Dynamic Modal Windows (Inventory, Character Sheet, Crafting, Dialog, Merchant, Loot, Map)
            if (Math.Abs(_config.UiScaleWindows - 1.0f) > 0.005f && _getSizeObj != null)
            {
                int w = GetControlWidth(child);
                int h = GetControlHeight(child);
                // Only scale substantial popup windows (>140x90) and never full-screen overlays
                if (w > 140 && h > 90 && w < vpW - 16 && h < vpH - 16)
                {
                    return MakeTransform(_config.UiScaleWindows, vpW * 0.5f, vpH * 0.5f, out wt);
                }
            }

            return false;
        }

        private static bool MakeTransform(float scale, float ax, float ay, out WidgetTransform wt)
        {
            if (Math.Abs(scale - 1.0f) <= 0.005f)
            {
                wt = default(WidgetTransform);
                return false;
            }
            wt = new WidgetTransform { Scale = scale, AnchorX = ax, AnchorY = ay };
            return true;
        }

        private static int GetControlWidth(object ctrl)
        {
            if (_getSizeObj == null || _getSizeW == null) return 0;
            object sz = _getSizeObj(ctrl);
            return sz != null ? _getSizeW(sz) : 0;
        }

        private static int GetControlHeight(object ctrl)
        {
            if (_getSizeObj == null || _getSizeH == null) return 0;
            object sz = _getSizeObj(ctrl);
            return sz != null ? _getSizeH(sz) : 0;
        }

        private static MouseState InverseTransformMouse(MouseState ms, WidgetTransform wt)
        {
            Point p = InverseTransformPoint(ms.X, ms.Y, wt.Scale, wt.AnchorX, wt.AnchorY);
            return new MouseState(p.X, p.Y, ms.ScrollWheelValue,
                ms.LeftButton, ms.MiddleButton, ms.RightButton, ms.XButton1, ms.XButton2);
        }

        private static void GetActiveTargetBounds(GraphicsDevice gd, out int maxW, out int maxH, out bool isOffscreenRt)
        {
            isOffscreenRt = false;
            maxW = _lastViewportW;
            maxH = _lastViewportH;
            if (gd == null || gd.IsDisposed)
                return;

            maxW = gd.PresentationParameters.BackBufferWidth;
            maxH = gd.PresentationParameters.BackBufferHeight;
            try
            {
                RenderTargetBinding[] rts = gd.GetRenderTargets();
                if (rts != null && rts.Length > 0 && rts[0].RenderTarget != null)
                {
                    Texture2D rtTex = rts[0].RenderTarget as Texture2D;
                    if (rtTex != null)
                    {
                        if (rtTex.Width != maxW || rtTex.Height != maxH)
                            isOffscreenRt = true;
                        maxW = rtTex.Width;
                        maxH = rtTex.Height;
                    }
                }
            }
            catch { }

            if (maxW < 0) maxW = 0;
            if (maxH < 0) maxH = 0;
        }

        public static Rectangle ClampScissorRect(Rectangle r, int maxW, int maxH)
        {
            if (maxW < 0) maxW = 0;
            if (maxH < 0) maxH = 0;

            int x1 = r.X;
            int y1 = r.Y;
            int x2 = r.X + (r.Width > 0 ? r.Width : 0);
            int y2 = r.Y + (r.Height > 0 ? r.Height : 0);

            if (x1 < 0) x1 = 0; else if (x1 > maxW) x1 = maxW;
            if (y1 < 0) y1 = 0; else if (y1 > maxH) y1 = maxH;
            if (x2 < x1) x2 = x1; else if (x2 > maxW) x2 = maxW;
            if (y2 < y1) y2 = y1; else if (y2 > maxH) y2 = maxH;

            return new Rectangle(x1, y1, x2 - x1, y2 - y1);
        }

        public static Rectangle TransformAndClampScissorRect(Rectangle r, float scale, float anchorX, float anchorY, int maxW, int maxH)
        {
            Vector2 p1 = TransformPoint(r.X, r.Y, scale, anchorX, anchorY);
            Vector2 p2 = TransformPoint(r.Right, r.Bottom, scale, anchorX, anchorY);

            int x1 = (int)Math.Floor(p1.X);
            int y1 = (int)Math.Floor(p1.Y);
            int x2 = (int)Math.Ceiling(p2.X);
            int y2 = (int)Math.Ceiling(p2.Y);

            return ClampScissorRect(new Rectangle(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1)), maxW, maxH);
        }

        private static Rectangle TransformAndClampScissor(Rectangle r, GraphicsDevice gd)
        {
            int maxW, maxH;
            bool isOffscreenRt;
            GetActiveTargetBounds(gd, out maxW, out maxH, out isOffscreenRt);
            if (isOffscreenRt)
                return ClampScissorRect(r, maxW, maxH);
            return TransformAndClampScissorRect(r, _activeScale, _activeAnchorX, _activeAnchorY, maxW, maxH);
        }

        private static bool IsSbOpen(SpriteBatch sb)
        {
            return sb != null && _sbInBeginEnd != null && _sbInBeginEnd(sb);
        }

        private static bool HasCustomBatch(object ctx)
        {
            return ctx != null && _ctxGetCustomBatch != null && _ctxGetCustomBatch(ctx) != null;
        }

        private static void SafeSetRealScissor(GraphicsDevice gd, Rectangle r)
        {
            if (gd == null || gd.IsDisposed) return;
            int maxW, maxH;
            bool isOffscreenRt;
            GetActiveTargetBounds(gd, out maxW, out maxH, out isOffscreenRt);
            Rectangle clamped = ClampScissorRect(r, maxW, maxH);
            _bypassScissorHook = true;
            try { CallOrigSetScissor(gd, clamped); }
            catch { }
            finally { _bypassScissorHook = false; }
        }

        // ====================================================================
        // Lock-Free x86 Trampoline Stubs
        // ====================================================================
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_EuzIv(object self, object frame, object ctx)
        {
            if (self == null && frame == null && ctx == null) throw new InvalidOperationException("Tramp_EuzIv");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_EuzAg5(object self, object frame)
        {
            if (self == null && frame == null) throw new InvalidOperationException("Tramp_EuzAg5");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object Tramp_EuzHitTest(object self, MouseState ms)
        {
            if (self == null && ms.X == -999999) throw new InvalidOperationException("Tramp_EuzHitTest");
            return null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_CtxBegin(object self, RasterizerState rast)
        {
            if (self == null && rast == null) throw new InvalidOperationException("Tramp_CtxBegin");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_SetScissor(GraphicsDevice gd, Rectangle rect)
        {
            if (gd == null && rect.Width == -999999) throw new InvalidOperationException("Tramp_SetScissor");
        }

        // ====================================================================
        // Call-Original Wrappers (Trampoline fast path + Suspend fallback)
        // ====================================================================
        private static void CallOrigEuzIv(object self, object frame, object ctx)
        {
            if (_detourEuzIv != null && _detourEuzIv.HasTrampoline) { Tramp_EuzIv(self, frame, ctx); return; }
            _detourEuzIv.Suspend();
            try { _origEuzIv(self, frame, ctx); } finally { _detourEuzIv.Resume(); }
        }

        private static void CallOrigEuzAg5(object self, object frame)
        {
            if (_detourEuzAg5 != null && _detourEuzAg5.HasTrampoline) { Tramp_EuzAg5(self, frame); return; }
            _detourEuzAg5.Suspend();
            try { _origEuzAg5(self, frame); } finally { _detourEuzAg5.Resume(); }
        }

        private static object CallOrigEuzHitTest(object self, MouseState ms)
        {
            if (_detourEuzHitTest != null && _detourEuzHitTest.HasTrampoline) return Tramp_EuzHitTest(self, ms);
            _detourEuzHitTest.Suspend();
            try { return _origEuzHitTest(self, ms); } finally { _detourEuzHitTest.Resume(); }
        }

        private static void CallOrigCtxBegin(object self, RasterizerState rast)
        {
            if (_detourCtxBegin != null && _detourCtxBegin.HasTrampoline) { Tramp_CtxBegin(self, rast); return; }
            _detourCtxBegin.Suspend();
            try { _origCtxBegin(self, rast); } finally { _detourCtxBegin.Resume(); }
        }

        private static void CallOrigSetScissor(GraphicsDevice gd, Rectangle r)
        {
            if (_detourSetScissor != null && _detourSetScissor.HasTrampoline) { Tramp_SetScissor(gd, r); return; }
            _detourSetScissor.Suspend();
            try { _origSetScissor(gd, r); } finally { _detourSetScissor.Resume(); }
        }

        private static Rectangle ReadRealScissor(GraphicsDevice gd)
        {
            if (gd == null) return new Rectangle(0, 0, _lastViewportW, _lastViewportH);
            _bypassScissorHook = true;
            try
            {
                return gd.ScissorRectangle;
            }
            finally
            {
                _bypassScissorHook = false;
            }
        }

        // ====================================================================
        // Hook Implementations
        // ====================================================================
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_EuzIv(object self, object frame, object ctx)
        {
            if (self == null || !_ready || self.GetType() != _refl.HudRootType)
            {
                CallOrigEuzIv(self, frame, ctx);
                return;
            }

            _activeHudRoot = self;
            GraphicsDevice gd = _ctxGetGd(ctx);
            if (gd != null)
            {
                _lastViewportW = gd.Viewport.Width;
                _lastViewportH = gd.Viewport.Height;
            }

            if (!HasAnyCustomScale())
            {
                CallOrigEuzIv(self, frame, ctx);
                return;
            }

            IList children = _getChildren(self);
            if (children == null || children.Count == 0)
                return;

            SpriteBatch sb = _ctxGetSb(ctx);
            for (int i = 0; i < children.Count; i++)
            {
                object child = children[i];
                if (child == null || !_getVisible(child)) continue;

                WidgetTransform wt;
                if (HasCustomBatch(ctx) || !TryGetWidgetTransform(self, child, _lastViewportW, _lastViewportH, out wt))
                {
                    _callVirtIv(child, frame, ctx);
                    continue;
                }

                bool wasOpen = IsSbOpen(sb);
                RasterizerState savedRast = gd != null ? gd.RasterizerState : RasterizerState.CullCounterClockwise;
                Rectangle savedRealScissor = ReadRealScissor(gd);

                if (wasOpen)
                    _ctxEnd(ctx);

                _isScalingDraw = true;
                _activeScale = wt.Scale;
                _activeAnchorX = wt.AnchorX;
                _activeAnchorY = wt.AnchorY;
                _activeMatrix = BuildAnchorMatrix(wt.Scale, wt.AnchorX, wt.AnchorY);
                _virtualScissor = savedRealScissor;
                _activeDrawGd = gd;

                try
                {
                    if (wasOpen)
                        Hook_CtxBegin(ctx, savedRast);

                    _callVirtIv(child, frame, ctx);
                }
                catch (Exception ex)
                {
                    if (_loggedDrawErrors < 5)
                    {
                        _loggedDrawErrors++;
                        ModLogger.Error("UiScaler draw error on widget " + child.GetType().Name, ex);
                    }
                }
                finally
                {
                    _isScalingDraw = false;
                    _activeScale = 1.0f;
                    _activeMatrix = Matrix.Identity;
                    _activeDrawGd = null;

                    if (HasCustomBatch(ctx))
                    {
                        try { _ctxEnd(ctx); } catch { }
                    }
                    if (IsSbOpen(sb))
                    {
                        try { _ctxEnd(ctx); }
                        catch
                        {
                            try { sb.End(); } catch { }
                        }
                    }

                    SafeSetRealScissor(gd, savedRealScissor);

                    if (wasOpen && !IsSbOpen(sb))
                    {
                        try
                        {
                            CallOrigCtxBegin(ctx, savedRast);
                        }
                        catch (Exception ex2)
                        {
                            if (_loggedDrawErrors < 5)
                            {
                                _loggedDrawErrors++;
                                ModLogger.Error("UiScaler restore Begin failed (falling back to null RasterizerState)", ex2);
                            }
                            try { CallOrigCtxBegin(ctx, null); } catch { }
                        }
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_EuzAg5(object self, object frame)
        {
            if (self == null || !_ready || self.GetType() != _refl.HudRootType)
            {
                CallOrigEuzAg5(self, frame);
                return;
            }

            _activeHudRoot = self;
            if (!HasAnyCustomScale() || _runHudSelfEvents == null || _getBlocked == null)
            {
                CallOrigEuzAg5(self, frame);
                return;
            }

            // Mirror vanilla euz.ag5(e6d) gate: if blocked by modal (wo), disabled (zd), or hidden (a4), return immediately!
            if (_getBlocked(self) || !_getEnabled(self) || !_getVisible(self))
                return;

            IList origChildren = _getChildren(self);
            if (origChildren == null)
            {
                CallOrigEuzAg5(self, frame);
                return;
            }

            // Snapshot ci3.p BEFORE running ci3's own event handlers (leaving ci3.p 100% real & unmodified so
            // Esc / modal menu checks see all open menus and new menus aren't double-processed on the same frame!).
            _childSnapshot.Clear();
            for (int i = 0; i < origChildren.Count; i++)
                _childSnapshot.Add(origChildren[i]);

            _runHudSelfEvents(self, frame);

            MouseState origMs = _getFrameMouse(frame);
            for (int i = 0; i < _childSnapshot.Count; i++)
            {
                object child = _childSnapshot[i];
                if (child == null || !_getEnabled(child)) continue;

                WidgetTransform wt;
                if (TryGetWidgetTransform(self, child, _lastViewportW, _lastViewportH, out wt))
                {
                    _setFrameMouse(frame, InverseTransformMouse(origMs, wt));
                    try
                    {
                        _callVirtAg5(child, frame);
                    }
                    finally
                    {
                        _setFrameMouse(frame, origMs);
                    }
                }
                else
                {
                    _callVirtAg5(child, frame);
                }
            }
            _childSnapshot.Clear();
        }

        private static bool IsDirectChildOfHud(object hudRoot, object ctrl)
        {
            if (hudRoot == null || ctrl == null || _getChildren == null) return false;
            IList children = _getChildren(hudRoot);
            if (children == null) return false;
            for (int i = 0; i < children.Count; i++)
            {
                if (ReferenceEquals(children[i], ctrl))
                    return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object Hook_EuzHitTest(object self, MouseState ms)
        {
            if (_ready && _activeHudRoot != null && self != null &&
                !ReferenceEquals(self, _activeHudRoot) && HasAnyCustomScale() &&
                IsDirectChildOfHud(_activeHudRoot, self))
            {
                WidgetTransform wt;
                if (TryGetWidgetTransform(_activeHudRoot, self, _lastViewportW, _lastViewportH, out wt))
                {
                    return CallOrigEuzHitTest(self, InverseTransformMouse(ms, wt));
                }
            }
            return CallOrigEuzHitTest(self, ms);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_CtxBegin(object self, RasterizerState rast)
        {
            if (!_isScalingDraw || self == null)
            {
                CallOrigCtxBegin(self, rast);
                return;
            }

            // Do not apply UI screen-space scale matrix when a widget renders to an offscreen RenderTarget2D
            // (e.g. LayeredCharacter portrait texture in dl5/by8).
            GraphicsDevice gd = _ctxGetGd != null ? _ctxGetGd(self) : null;
            if (gd != null)
            {
                int mw, mh;
                bool isOffscreenRt;
                GetActiveTargetBounds(gd, out mw, out mh, out isOffscreenRt);
                if (isOffscreenRt)
                {
                    CallOrigCtxBegin(self, rast);
                    return;
                }
            }

            if (_ctxSetCustomBatch != null)
                _ctxSetCustomBatch(self, null);

            SpriteBatch sb = _ctxGetSb(self);
            if (sb != null)
            {
                sb.Begin(
                    _ctxGetSortMode(self),
                    _ctxGetBlendState(self),
                    SamplerState.LinearClamp,
                    null,
                    rast,
                    null,
                    _activeMatrix);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_SetScissor(GraphicsDevice gd, Rectangle rect)
        {
            if (_isScalingDraw && !_bypassScissorHook && ReferenceEquals(gd, _activeDrawGd))
            {
                _virtualScissor = rect;
                Rectangle mapped = TransformAndClampScissor(rect, gd);
                CallOrigSetScissor(gd, mapped);
                return;
            }
            CallOrigSetScissor(gd, rect);
        }

        // ====================================================================
        // Compiled DynamicMethod Helpers
        // ====================================================================
        /// <summary>
        /// Resolves the exact helper calls inside vanilla euz.ag5(e6d) from its IL metadata tokens
        /// (zero hardcoded obfuscated names) and compiles a zero-allocation DynamicMethod that runs
        /// self's 6 event handlers with ci3.p completely intact and unmodified!
        /// </summary>
        private static void CompileHudSelfUpdateFromAg5(MethodInfo ag5Method, Type euzType, Type frameType)
        {
            MethodBody body = ag5Method.GetMethodBody();
            if (body == null) return;
            byte[] il = body.GetILAsByteArray();
            Module mod = ag5Method.Module;

            MethodInfo mGet1 = null, mGet2 = null, mWo = null;
            MethodInfo mEvtBool3 = null, mEvtVoid3 = null, mEvtVoid1A = null, mEvtVoid1B = null, mEvtVoid2Bool = null, mEvtVoid1C = null;

            // Extract method calls in IL order up to List<euz>.GetEnumerator()
            for (int i = 0; i <= il.Length - 5; i++)
            {
                byte op = il[i];
                if (op != 0x28 && op != 0x6F) continue;
                int tok = BitConverter.ToInt32(il, i + 1);
                if ((tok & 0xFF000000) != 0x06000000 && (tok & 0xFF000000) != 0x0A000000) continue;

                MethodInfo mi = null;
                try { mi = mod.ResolveMember(tok) as MethodInfo; }
                catch { continue; }
                if (mi == null) continue;

                if (mi.Name == "GetEnumerator")
                    break;

                ParameterInfo[] ps = mi.GetParameters();
                if (mi.IsStatic && ps.Length == 0 && !mi.ReturnType.IsPrimitive && mi.ReturnType != typeof(void))
                {
                    if (mGet1 == null) mGet1 = mi;
                    else if (mGet2 == null) mGet2 = mi;
                }
                else if (mi.DeclaringType == euzType)
                {
                    if (mWo == null && mi.IsVirtual && mi.ReturnType == typeof(bool) && ps.Length == 0)
                    {
                        mWo = mi;
                    }
                    else if (ps.Length == 3 && ps[0].ParameterType == frameType && mi.ReturnType == typeof(bool) && mEvtBool3 == null)
                    {
                        mEvtBool3 = mi;
                    }
                    else if (ps.Length == 3 && ps[0].ParameterType == frameType && mi.ReturnType == typeof(void) && mEvtVoid3 == null)
                    {
                        mEvtVoid3 = mi;
                    }
                    else if (ps.Length == 2 && ps[0].ParameterType == frameType && ps[1].ParameterType == typeof(bool) && mi.ReturnType == typeof(void) && mEvtVoid2Bool == null)
                    {
                        mEvtVoid2Bool = mi;
                    }
                    else if (ps.Length == 1 && ps[0].ParameterType == frameType && mi.ReturnType == typeof(void) && mi != ag5Method)
                    {
                        if (mEvtVoid1A == null) mEvtVoid1A = mi;
                        else if (mEvtVoid1B == null) mEvtVoid1B = mi;
                        else if (mEvtVoid1C == null) mEvtVoid1C = mi;
                    }
                }
            }

            if (mWo != null)
                _getBlocked = CompileBoolFunc0(mWo);

            if (mGet1 == null || mGet2 == null || mEvtBool3 == null || mEvtVoid3 == null ||
                mEvtVoid1A == null || mEvtVoid1B == null || mEvtVoid2Bool == null || mEvtVoid1C == null)
            {
                ModLogger.Warn("UiScaler: Could not resolve all euz.ag5 self-event helpers; falling back to vanilla ag5.");
                return;
            }

            var dm = new DynamicMethod("ui_hud_self_events", typeof(void), new[] { typeof(object), typeof(object) }, euzType, true);
            ILGenerator gen = dm.GetILGenerator();
            LocalBuilder locSelf = gen.DeclareLocal(euzType);
            LocalBuilder locFrame = gen.DeclareLocal(frameType);
            LocalBuilder locB1 = gen.DeclareLocal(mGet1.ReturnType);
            LocalBuilder locB2 = gen.DeclareLocal(mGet2.ReturnType);
            LocalBuilder locFlag = gen.DeclareLocal(typeof(bool));

            gen.Emit(OpCodes.Ldarg_0);
            gen.Emit(OpCodes.Castclass, euzType);
            gen.Emit(OpCodes.Stloc, locSelf);

            gen.Emit(OpCodes.Ldarg_1);
            gen.Emit(OpCodes.Castclass, frameType);
            gen.Emit(OpCodes.Stloc, locFrame);

            gen.Emit(OpCodes.Call, mGet1);
            gen.Emit(OpCodes.Stloc, locB1);
            gen.Emit(OpCodes.Call, mGet2);
            gen.Emit(OpCodes.Stloc, locB2);

            // bool flag = self.b(frame, b1, b2);
            gen.Emit(OpCodes.Ldloc, locSelf);
            gen.Emit(OpCodes.Ldloc, locFrame);
            gen.Emit(OpCodes.Ldloc, locB1);
            gen.Emit(OpCodes.Ldloc, locB2);
            gen.Emit(OpCodes.Call, mEvtBool3);
            gen.Emit(OpCodes.Stloc, locFlag);

            // self.a(frame, b1, b2);
            gen.Emit(OpCodes.Ldloc, locSelf);
            gen.Emit(OpCodes.Ldloc, locFrame);
            gen.Emit(OpCodes.Ldloc, locB1);
            gen.Emit(OpCodes.Ldloc, locB2);
            gen.Emit(OpCodes.Call, mEvtVoid3);

            // self.b(frame);
            gen.Emit(OpCodes.Ldloc, locSelf);
            gen.Emit(OpCodes.Ldloc, locFrame);
            gen.Emit(OpCodes.Call, mEvtVoid1A);

            // self.a(frame);
            gen.Emit(OpCodes.Ldloc, locSelf);
            gen.Emit(OpCodes.Ldloc, locFrame);
            gen.Emit(OpCodes.Call, mEvtVoid1B);

            // self.a(frame, flag);
            gen.Emit(OpCodes.Ldloc, locSelf);
            gen.Emit(OpCodes.Ldloc, locFrame);
            gen.Emit(OpCodes.Ldloc, locFlag);
            gen.Emit(OpCodes.Call, mEvtVoid2Bool);

            // self.c(frame);
            gen.Emit(OpCodes.Ldloc, locSelf);
            gen.Emit(OpCodes.Ldloc, locFrame);
            gen.Emit(OpCodes.Call, mEvtVoid1C);

            gen.Emit(OpCodes.Ret);
            _runHudSelfEvents = (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
        }

        private static Func<object, T> CompileFieldGetter<T>(FieldInfo fi)
        {
            var dm = new DynamicMethod("ui_get_" + fi.Name, typeof(T), new[] { typeof(object) }, fi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, fi.DeclaringType);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            return (Func<object, T>)dm.CreateDelegate(typeof(Func<object, T>));
        }

        private static Func<object, object> CompileFieldGetterObj(FieldInfo fi)
        {
            if (fi == null) return null;
            return CompileFieldGetter<object>(fi);
        }

        private static Func<TOwner, TField> CompileTypedFieldGetter<TOwner, TField>(FieldInfo fi)
        {
            var dm = new DynamicMethod("ui_tget_" + fi.Name, typeof(TField), new[] { typeof(TOwner) }, fi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            return (Func<TOwner, TField>)dm.CreateDelegate(typeof(Func<TOwner, TField>));
        }

        private static Action<object, T> CompileFieldSetter<T>(FieldInfo fi)
        {
            var dm = new DynamicMethod("ui_set_" + fi.Name, typeof(void), new[] { typeof(object), typeof(T) }, fi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, fi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, fi);
            il.Emit(OpCodes.Ret);
            return (Action<object, T>)dm.CreateDelegate(typeof(Action<object, T>));
        }

        private static Action<object, object> CompileFieldSetterObj(FieldInfo fi)
        {
            var dm = new DynamicMethod("ui_seto_" + fi.Name, typeof(void), new[] { typeof(object), typeof(object) }, fi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, fi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Castclass, fi.FieldType);
            il.Emit(OpCodes.Stfld, fi);
            il.Emit(OpCodes.Ret);
            return (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
        }

        private static Func<object, int> CompileIntGetter(FieldInfo fi)
        {
            var dm = new DynamicMethod("ui_geti_" + fi.Name, typeof(int), new[] { typeof(object) }, fi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            if (fi.DeclaringType.IsValueType) il.Emit(OpCodes.Unbox, fi.DeclaringType);
            else il.Emit(OpCodes.Castclass, fi.DeclaringType);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            return (Func<object, int>)dm.CreateDelegate(typeof(Func<object, int>));
        }

        private static Func<object, bool> CompileBoolFunc0(MethodInfo mi)
        {
            var dm = new DynamicMethod("ui_b0_" + mi.Name, typeof(bool), new[] { typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(mi.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Func<object, bool>)dm.CreateDelegate(typeof(Func<object, bool>));
        }

        private static Func<object, Point> CompilePointFunc0(MethodInfo mi)
        {
            var dm = new DynamicMethod("ui_p0_" + mi.Name, typeof(Point), new[] { typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(mi.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Func<object, Point>)dm.CreateDelegate(typeof(Func<object, Point>));
        }

        private static Func<object, object> CompileObjFunc0(MethodInfo mi)
        {
            var dm = new DynamicMethod("ui_o0_" + mi.Name, typeof(object), new[] { typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(mi.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, mi);
            if (mi.ReturnType.IsValueType) il.Emit(OpCodes.Box, mi.ReturnType);
            il.Emit(OpCodes.Ret);
            return (Func<object, object>)dm.CreateDelegate(typeof(Func<object, object>));
        }

        private static Action<object> CompileAction0(MethodInfo mi)
        {
            var dm = new DynamicMethod("ui_a0_" + mi.Name, typeof(void), new[] { typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(mi.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object>)dm.CreateDelegate(typeof(Action<object>));
        }

        private static Action<object, object> CompileVirtAction1(MethodInfo mi)
        {
            ParameterInfo[] ps = mi.GetParameters();
            var dm = new DynamicMethod("ui_va1_" + mi.Name, typeof(void), new[] { typeof(object), typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Castclass, ps[0].ParameterType);
            il.Emit(OpCodes.Callvirt, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
        }

        private static Action<object, object> CompileNonVirtAction1(MethodInfo mi)
        {
            ParameterInfo[] ps = mi.GetParameters();
            var dm = new DynamicMethod("ui_nva1_" + mi.Name, typeof(void), new[] { typeof(object), typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Castclass, ps[0].ParameterType);
            il.Emit(OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
        }

        private static Action<object, TArg> CompileNonVirtAction1Typed<TArg>(MethodInfo mi)
        {
            var dm = new DynamicMethod("ui_nva1t_" + mi.Name, typeof(void), new[] { typeof(object), typeof(TArg) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object, TArg>)dm.CreateDelegate(typeof(Action<object, TArg>));
        }

        private static Action<object, object, object> CompileVirtAction2(MethodInfo mi)
        {
            ParameterInfo[] ps = mi.GetParameters();
            var dm = new DynamicMethod("ui_va2_" + mi.Name, typeof(void), new[] { typeof(object), typeof(object), typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Castclass, ps[0].ParameterType);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Castclass, ps[1].ParameterType);
            il.Emit(OpCodes.Callvirt, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object, object, object>)dm.CreateDelegate(typeof(Action<object, object, object>));
        }

        private static Action<object, object, object> CompileNonVirtAction2(MethodInfo mi)
        {
            ParameterInfo[] ps = mi.GetParameters();
            var dm = new DynamicMethod("ui_nva2_" + mi.Name, typeof(void), new[] { typeof(object), typeof(object), typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Castclass, ps[0].ParameterType);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Castclass, ps[1].ParameterType);
            il.Emit(OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object, object, object>)dm.CreateDelegate(typeof(Action<object, object, object>));
        }

        private static Func<object, MouseState, object> CompileHitTestInvoker(MethodInfo mi)
        {
            var dm = new DynamicMethod("ui_ht_" + mi.Name, typeof(object), new[] { typeof(object), typeof(MouseState) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Func<object, MouseState, object>)dm.CreateDelegate(typeof(Func<object, MouseState, object>));
        }
    }
}
