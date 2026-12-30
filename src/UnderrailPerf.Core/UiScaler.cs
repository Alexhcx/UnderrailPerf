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
        Windows = 6,         // Center Modal Windows (Inventory, Character Sheet, Crafting, Merchant)
        Dialog = 7,          // NPC Dialog / Conversation Window (d49)
        Tooltips = 8         // Hover Tooltips (b5j)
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
        private static NativeDetour _detourTooltipDraw;

        // Fallback invokers if a trampoline cannot be built
        private static Action<object, object, object> _origEuzIv;
        private static Action<object, object> _origEuzAg5;
        private static Func<object, MouseState, object> _origEuzHitTest;
        private static Action<object, RasterizerState> _origCtxBegin;
        private static Action<GraphicsDevice, Rectangle> _origSetScissor;
        private static Func<GraphicsDevice, Rectangle> _origGetScissor;
        private static Action<object, object, object, object> _origTooltipDraw;
        private static Func<object, Rectangle> _getTooltipRect;

        // Zero-allocation DynamicMethod field/method delegates
        private static Func<object, IList> _getChildren;
        private static Func<object, bool> _getVisible;
        private static Func<object, bool> _getEnabled;
        private static Func<object, bool> _getBlocked;
        private static Action<object, object> _runHudSelfEvents;
        private static Func<object, Point> _getLocalPos;
        private static Func<object, Point> _getScreenPos;
        private static Action<object, Point> _setLocalPos;
        private static Func<object, int> _getTitleHeight;
        private static Func<object, object> _getCloseButton;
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

        // Draggable Inventory Window state (strictly evh, c15, zj, b6o — title-bar grab only!)
        private static readonly HashSet<Type> _inventoryWindowTypes = new HashSet<Type>();
        private static bool _canDragInventory;
        private static object _dragWindow;
        private static Point _dragStartMouse;
        private static Point _dragStartWinPos;
        private static bool _prevLeftDown;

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
                   Math.Abs(_config.UiScaleWindows - 1.0f) > 0.005f ||
                   Math.Abs(_config.UiScaleDialog - 1.0f) > 0.005f;
        }

        public static bool HasAnyCustomUiOrTooltipScale()
        {
            if (HasAnyCustomScale()) return true;
            return _config != null && _config.EnableUiScaling && Math.Abs(_config.UiScaleTooltips - 1.0f) > 0.005f;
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
                if (refl.UiControlLocalPosMethod != null)
                    _getLocalPos = CompilePointFunc0(refl.UiControlLocalPosMethod);
                if (refl.UiControlScreenPosMethod != null)
                    _getScreenPos = CompilePointFunc0(refl.UiControlScreenPosMethod);
                if (refl.UiControlSetPosMethod != null)
                    _setLocalPos = CompileNonVirtAction1Typed<Point>(refl.UiControlSetPosMethod);
                if (refl.WindowTitleHeightField != null)
                    _getTitleHeight = CompileIntGetter(refl.WindowTitleHeightField);
                if (refl.WindowCloseButtonField != null)
                    _getCloseButton = CompileFieldGetterObj(refl.WindowCloseButtonField);

                _inventoryWindowTypes.Clear();
                if (refl.InventoryWindowTypes != null)
                {
                    foreach (Type t in refl.InventoryWindowTypes)
                        _inventoryWindowTypes.Add(t);
                }
                _canDragInventory = _inventoryWindowTypes.Count > 0 && _getLocalPos != null && _setLocalPos != null;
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

                if (refl.TooltipDrawMethod != null && refl.TooltipRectField != null)
                {
                    _getTooltipRect = CompileFieldGetter<Rectangle>(refl.TooltipRectField);
                    _origTooltipDraw = CompileNonVirtAction3(refl.TooltipDrawMethod);
                    _detourTooltipDraw = NativeDetour.CreateWithTrampoline(
                        refl.TooltipDrawMethod,
                        typeof(UiScaler).GetMethod("Hook_TooltipDraw", BindingFlags.NonPublic | BindingFlags.Static),
                        typeof(UiScaler).GetMethod("Tramp_TooltipDraw", BindingFlags.NonPublic | BindingFlags.Static),
                        "b5j.DrawTooltip");
                }

                _ready = true;
                var invNames = new List<string>();
                foreach (Type t in _inventoryWindowTypes) invNames.Add(t.Name);
                ModLogger.Info(string.Format(
                    "UiScaler ready (Per-Element GPU HUD Scaling, CustomBatch={0}, SelfUpdate={1}, InvDrag={2}[{3}], Dialog={4}, Tooltip={5}(Tramp={6}), Trampolines: iv={7}, ag5={8}, hit={9}, begin={10}, scissor={11}).",
                    refl.UiCtxCustomBatchField != null ? (refl.UiCtxCustomBatchField.FieldType.Name + "." + refl.UiCtxCustomBatchField.Name) : "none",
                    _runHudSelfEvents != null && _getBlocked != null,
                    _canDragInventory, string.Join(",", invNames.ToArray()),
                    refl.DialogWindowType != null ? refl.DialogWindowType.Name : "none",
                    refl.TooltipBoxType != null ? refl.TooltipBoxType.Name : "none",
                    _detourTooltipDraw != null && _detourTooltipDraw.HasTrampoline,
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
            _dragWindow = null;
            _prevLeftDown = false;
            _canDragInventory = false;
            _inventoryWindowTypes.Clear();
            DisposeDetour(ref _detourEuzIv);
            DisposeDetour(ref _detourEuzAg5);
            DisposeDetour(ref _detourEuzHitTest);
            DisposeDetour(ref _detourCtxBegin);
            DisposeDetour(ref _detourSetScissor);
            DisposeDetour(ref _detourGetScissor);
            DisposeDetour(ref _detourTooltipDraw);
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

            // 3. Top-Right System Menu Bar (ci3.i), Zone Security Icons (ci3.p), and
            //    FlippySwitchy SurviveTheUnderrail HUD tiles (button + indicator beneath Map)
            if ((_getSystemMenu != null && ReferenceEquals(child, _getSystemMenu(hudRoot))) ||
                (_getZoneSecurity != null && ReferenceEquals(child, _getZoneSecurity(hudRoot))) ||
                IsFlippySwitchySystemMenuTile(child.GetType()))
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

            // 8. Dedicated NPC Dialog / Conversation Window (d49) — independent of Modal Windows scale!
            if (_refl.DialogWindowType != null && _refl.DialogWindowType.IsAssignableFrom(child.GetType()))
            {
                float ax = vpW * 0.5f;
                float ay = vpH * 0.5f;
                if (_getLocalPos != null)
                {
                    Point p = _getLocalPos(child);
                    int w = GetControlWidth(child);
                    int h = GetControlHeight(child);
                    if (w > 0 && h > 0)
                    {
                        ax = p.X + w * 0.5f;
                        ay = p.Y + h * 0.5f;
                    }
                }
                return MakeTransform(_config.UiScaleDialog, ax, ay, out wt);
            }

            // 9. Dynamic Modal Windows (Inventory, Character Sheet, Crafting, Merchant, Loot, Map)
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_TooltipDraw(object self, object skin, object ctx, object frame)
        {
            if (self == null && skin == null && ctx == null && frame == null) throw new InvalidOperationException("Tramp_TooltipDraw");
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

        private static void CallOrigTooltipDraw(object self, object skin, object ctx, object frame)
        {
            if (_detourTooltipDraw != null && _detourTooltipDraw.HasTrampoline) { Tramp_TooltipDraw(self, skin, ctx, frame); return; }
            _detourTooltipDraw.Suspend();
            try { _origTooltipDraw(self, skin, ctx, frame); } finally { _detourTooltipDraw.Resume(); }
        }

        /// <summary>
        /// Builds a SpriteBatch transform matrix that scales tooltip box <paramref name="rect"/> by
        /// <paramref name="scale"/> while shifting smoothly inside [margin..vpW-margin, margin..vpH-margin]
        /// so enlarged tooltips never clip off the right or bottom screen edges.
        /// </summary>
        public static Matrix BuildTooltipScaleMatrix(Rectangle rect, float scale, int vpW, int vpH)
        {
            if (vpW <= 0) vpW = 1920;
            if (vpH <= 0) vpH = 1080;
            const float margin = 8.0f;

            float scaledW = Math.Max(1, rect.Width) * scale;
            float scaledH = Math.Max(1, rect.Height) * scale;

            float targetX = rect.X;
            float targetY = rect.Y;
            if (targetX + scaledW > vpW - margin)
                targetX = (vpW - margin) - scaledW;
            if (targetY + scaledH > vpH - margin)
                targetY = (vpH - margin) - scaledH;
            if (targetX < margin) targetX = margin;
            if (targetY < margin) targetY = margin;

            return Matrix.CreateTranslation(-rect.X, -rect.Y, 0f) *
                   Matrix.CreateScale(scale, scale, 1f) *
                   Matrix.CreateTranslation(targetX, targetY, 0f);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_TooltipDraw(object self, object skin, object ctx, object frame)
        {
            if (!_ready || self == null || ctx == null || _config == null || !_config.EnableUiScaling ||
                Math.Abs(_config.UiScaleTooltips - 1.0f) <= 0.005f || HasCustomBatch(ctx))
            {
                CallOrigTooltipDraw(self, skin, ctx, frame);
                return;
            }

            GraphicsDevice gd = _ctxGetGd != null ? _ctxGetGd(ctx) : null;
            SpriteBatch sb = _ctxGetSb != null ? _ctxGetSb(ctx) : null;
            if (gd == null || sb == null)
            {
                CallOrigTooltipDraw(self, skin, ctx, frame);
                return;
            }

            int vpW = gd.Viewport.Width > 0 ? gd.Viewport.Width : _lastViewportW;
            int vpH = gd.Viewport.Height > 0 ? gd.Viewport.Height : _lastViewportH;
            _lastViewportW = vpW;
            _lastViewportH = vpH;

            Rectangle rect = _getTooltipRect != null ? _getTooltipRect(self) : Rectangle.Empty;
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                MouseState ms = frame != null && _getFrameMouse != null ? _getFrameMouse(frame) : default(MouseState);
                rect = new Rectangle(ms.X, ms.Y, 260, 120);
            }

            // Save outer UiScaler state cleanly (e.g. if called from inside scaled Combat Controls djx.iv!)
            bool prevScaling = _isScalingDraw;
            float prevScale = _activeScale;
            float prevAx = _activeAnchorX;
            float prevAy = _activeAnchorY;
            Matrix prevMatrix = _activeMatrix;
            Rectangle prevVirtScissor = _virtualScissor;
            GraphicsDevice prevGd = _activeDrawGd;

            bool wasOpen = IsSbOpen(sb);
            RasterizerState savedRast = gd.RasterizerState ?? RasterizerState.CullCounterClockwise;
            Rectangle savedRealScissor = ReadRealScissor(gd);

            if (wasOpen)
            {
                try { _ctxEnd(ctx); } catch { }
            }

            Matrix tipMatrix = BuildTooltipScaleMatrix(rect, _config.UiScaleTooltips, vpW, vpH);
            _isScalingDraw = true;
            _activeScale = _config.UiScaleTooltips;
            _activeAnchorX = rect.X;
            _activeAnchorY = rect.Y;
            _activeMatrix = tipMatrix;
            _virtualScissor = new Rectangle(0, 0, vpW, vpH);
            _activeDrawGd = gd;

            try
            {
                // Draw tooltip unclipped on full viewport with smooth LinearClamp + tipMatrix
                SafeSetRealScissor(gd, new Rectangle(0, 0, vpW, vpH));
                if (wasOpen)
                {
                    sb.Begin(
                        _ctxGetSortMode(ctx),
                        _ctxGetBlendState(ctx),
                        SamplerState.LinearClamp,
                        null,
                        RasterizerState.CullCounterClockwise,
                        null,
                        tipMatrix);
                }

                CallOrigTooltipDraw(self, skin, ctx, frame);
            }
            catch (Exception ex)
            {
                if (_loggedDrawErrors < 5)
                {
                    _loggedDrawErrors++;
                    ModLogger.Error("UiScaler tooltip draw error", ex);
                }
            }
            finally
            {
                if (IsSbOpen(sb))
                {
                    try { _ctxEnd(ctx); }
                    catch { try { sb.End(); } catch { } }
                }

                // Restore exact outer UiScaler state & SpriteBatch!
                _isScalingDraw = prevScaling;
                _activeScale = prevScale;
                _activeAnchorX = prevAx;
                _activeAnchorY = prevAy;
                _activeMatrix = prevMatrix;
                _virtualScissor = prevVirtScissor;
                _activeDrawGd = prevGd;

                SafeSetRealScissor(gd, savedRealScissor);

                if (wasOpen && !IsSbOpen(sb))
                {
                    try
                    {
                        if (prevScaling)
                            Hook_CtxBegin(ctx, savedRast);
                        else
                            CallOrigCtxBegin(ctx, savedRast);
                    }
                    catch
                    {
                        try { CallOrigCtxBegin(ctx, null); } catch { }
                    }
                }
            }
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

        public static Point ClampWindowDragPosition(Point desiredPos, int winW, int titleH, int vpW, int vpH, float scale, float anchorX, float anchorY)
        {
            if (vpW <= 0) vpW = 1920;
            if (vpH <= 0) vpH = 1080;
            if (winW < 64) winW = 200;
            if (titleH < 20) titleH = 26;
            if (scale < 0.25f) scale = 1.0f;

            // Compute visible viewport edges in window's logical coordinate space
            float inv = 1.0f / scale;
            float minScreenX = anchorX + (0f - anchorX) * inv;
            float maxScreenX = anchorX + (vpW - anchorX) * inv;
            float minScreenY = anchorY + (0f - anchorY) * inv;
            float maxScreenY = anchorY + (vpH - anchorY) * inv;

            int grabMarginX = Math.Min(80, Math.Max(40, winW / 4));
            int minX = (int)Math.Ceiling(minScreenX) - (winW - grabMarginX);
            int maxX = (int)Math.Floor(maxScreenX) - grabMarginX;
            int minY = (int)Math.Ceiling(minScreenY);
            int maxY = (int)Math.Floor(maxScreenY) - Math.Max(28, titleH);

            int x = desiredPos.X;
            int y = desiredPos.Y;
            if (x < minX) x = minX; else if (x > maxX) x = maxX;
            if (y < minY) y = minY; else if (y > maxY) y = maxY;
            return new Point(x, y);
        }

        /// <summary>
        /// Recognizes FlippySwitchy's SurviveTheUnderrail HUD button & status indicator tiles
        /// (placed in ci3.p directly beneath the top-right Map button) so they scale cleanly with System Menu.
        /// </summary>
        public static bool IsFlippySwitchySystemMenuTile(Type t)
        {
            if (t == null) return false;
            return t.Name == "Tile" && t.DeclaringType != null && t.DeclaringType.Name == "SurvivalInterface";
        }

        /// <summary>
        /// Recognizes FlippySwitchy's SurviveTheUnderrail SurvivalWindow (a9t subclass) so it is
        /// seamlessly draggable by its title bar alongside Underrail's side/corner panels.
        /// </summary>
        public static bool IsFlippySwitchyDraggableWindow(Type t)
        {
            if (t == null) return false;
            return t.Name == "SurvivalWindow";
        }

        private static bool IsInventoryWindow(object ctrl)
        {
            if (ctrl == null) return false;
            Type t = ctrl.GetType();
            if (_inventoryWindowTypes.Contains(t))
                return true;
            if (_refl != null && _refl.WindowBaseType != null &&
                _refl.WindowBaseType.IsAssignableFrom(t) && IsFlippySwitchyDraggableWindow(t))
            {
                _inventoryWindowTypes.Add(t);
                return true;
            }
            return false;
        }

        private static bool IsPointInControl(object hudRoot, object ctrl, MouseState rawMs)
        {
            if (ctrl == null || !_getVisible(ctrl)) return false;
            int w = GetControlWidth(ctrl);
            int h = GetControlHeight(ctrl);
            if (w <= 0 || h <= 0) return false;
            Point pos = _getLocalPos(ctrl);

            Point pt = new Point(rawMs.X, rawMs.Y);
            WidgetTransform wt;
            if (TryGetWidgetTransform(hudRoot, ctrl, _lastViewportW, _lastViewportH, out wt))
                pt = InverseTransformPoint(rawMs.X, rawMs.Y, wt.Scale, wt.AnchorX, wt.AnchorY);

            return pt.X >= pos.X && pt.X < pos.X + w && pt.Y >= pos.Y && pt.Y < pos.Y + h;
        }

        private static void BringWindowToFront(IList children, object win)
        {
            if (children == null || win == null || _refl.WindowBaseType == null) return;
            int curIdx = -1;
            int lastWinIdx = -1;
            for (int i = 0; i < children.Count; i++)
            {
                object c = children[i];
                if (ReferenceEquals(c, win)) curIdx = i;
                if (c != null && _refl.WindowBaseType.IsAssignableFrom(c.GetType())) lastWinIdx = i;
            }
            if (curIdx >= 0 && lastWinIdx > curIdx)
            {
                children.RemoveAt(curIdx);
                children.Insert(lastWinIdx, win);
            }
        }

        /// <summary>
        /// Handles smooth title-bar dragging strictly for Inventory windows (Player Inventory, Container/Loot,
        /// Vehicle Cargo, Trade). Returns true while actively dragging so LeftButton can be masked cleanly.
        /// </summary>
        private static bool HandleInventoryWindowDrag(object hudRoot, object frame, IList children)
        {
            if (!_canDragInventory || _config == null || !_config.DraggableInventoryWindows || children == null)
            {
                _dragWindow = null;
                _prevLeftDown = false;
                return false;
            }

            MouseState rawMs = _getFrameMouse(frame);
            bool leftDown = (rawMs.LeftButton == ButtonState.Pressed);
            bool justPressed = leftDown && !_prevLeftDown;
            _prevLeftDown = leftDown;

            // Continue or end active drag
            if (_dragWindow != null)
            {
                bool stillAlive = leftDown && IsDirectChildOfHud(hudRoot, _dragWindow) &&
                                  _getVisible(_dragWindow) && _getEnabled(_dragWindow);
                if (!stillAlive)
                {
                    _dragWindow = null;
                    return false;
                }

                float scale = 1.0f, ax = 0f, ay = 0f;
                Point curMouse = new Point(rawMs.X, rawMs.Y);
                WidgetTransform wt;
                if (TryGetWidgetTransform(hudRoot, _dragWindow, _lastViewportW, _lastViewportH, out wt))
                {
                    scale = wt.Scale;
                    ax = wt.AnchorX;
                    ay = wt.AnchorY;
                    curMouse = InverseTransformPoint(rawMs.X, rawMs.Y, scale, ax, ay);
                }

                int winW = GetControlWidth(_dragWindow);
                int titleH = (_getTitleHeight != null) ? Math.Max(22, _getTitleHeight(_dragWindow)) : 26;
                Point desired = new Point(
                    _dragStartWinPos.X + (curMouse.X - _dragStartMouse.X),
                    _dragStartWinPos.Y + (curMouse.Y - _dragStartMouse.Y));
                Point clamped = ClampWindowDragPosition(desired, winW, titleH, _lastViewportW, _lastViewportH, scale, ax, ay);
                _setLocalPos(_dragWindow, clamped);
                return true;
            }

            if (!justPressed)
                return false;

            // Hit-test ci3 children top-to-bottom so topmost overlapping window wins
            for (int i = children.Count - 1; i >= 0; i--)
            {
                object child = children[i];
                if (child == null || !_getVisible(child)) continue;

                // Never steal clicks from playfield or HUD widgets below, but DO respect any higher window covering the title bar
                if (!IsInventoryWindow(child))
                {
                    if (_refl.WindowBaseType != null && _refl.WindowBaseType.IsAssignableFrom(child.GetType()) &&
                        IsPointInControl(hudRoot, child, rawMs))
                    {
                        break; // Another non-inventory modal window is on top at cursor!
                    }
                    continue;
                }

                if (!_getEnabled(child)) continue;

                Point logicalMouse = new Point(rawMs.X, rawMs.Y);
                WidgetTransform wt;
                if (TryGetWidgetTransform(hudRoot, child, _lastViewportW, _lastViewportH, out wt))
                    logicalMouse = InverseTransformPoint(rawMs.X, rawMs.Y, wt.Scale, wt.AnchorX, wt.AnchorY);

                Point winPos = _getLocalPos(child);
                int winW = GetControlWidth(child);
                int winH = GetControlHeight(child);
                if (winW <= 0 || winH <= 0) continue;

                // If click is inside this inventory window at all, check if it's on its Title Bar
                if (logicalMouse.X < winPos.X || logicalMouse.X >= winPos.X + winW ||
                    logicalMouse.Y < winPos.Y || logicalMouse.Y >= winPos.Y + winH)
                {
                    continue;
                }

                int titleH = (_getTitleHeight != null) ? Math.Max(22, _getTitleHeight(child)) : 26;
                if (logicalMouse.Y >= winPos.Y + titleH)
                    break; // Click was in the inventory body (item grid / buttons) — do not drag!

                // Exclude Close [X] button (a9t.b) so clicking [X] closes the window cleanly
                if (_getCloseButton != null)
                {
                    object closeBtn = _getCloseButton(child);
                    if (closeBtn != null && _getVisible(closeBtn))
                    {
                        Point cbLocal = _getLocalPos(closeBtn);
                        int cbW = GetControlWidth(closeBtn);
                        int cbH = GetControlHeight(closeBtn);
                        int cbX = winPos.X + cbLocal.X - 2;
                        int cbY = winPos.Y + cbLocal.Y - 2;
                        if (logicalMouse.X >= cbX && logicalMouse.X < cbX + cbW + 4 &&
                            logicalMouse.Y >= cbY && logicalMouse.Y < cbY + cbH + 4)
                        {
                            break;
                        }
                    }
                }

                // Start smooth title-bar drag!
                _dragWindow = child;
                _dragStartMouse = logicalMouse;
                _dragStartWinPos = winPos;
                BringWindowToFront(children, child);
                return true;
            }

            return false;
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

            // Mirror vanilla euz.ag5(e6d) gate: if blocked by modal (wo), disabled (zd), or hidden (a4), cancel drag & return!
            if (_getBlocked != null && (_getBlocked(self) || !_getEnabled(self) || !_getVisible(self)))
            {
                _dragWindow = null;
                _prevLeftDown = false;
                return;
            }

            IList origChildren = _getChildren(self);
            MouseState savedFrameMs = _getFrameMouse(frame);
            bool draggingInv = HandleInventoryWindowDrag(self, frame, origChildren);
            if (draggingInv)
            {
                // Mask LeftButton while dragging title bar so nothing beneath clicks/pans/starts item drag
                _setFrameMouse(frame, new MouseState(
                    savedFrameMs.X, savedFrameMs.Y, savedFrameMs.ScrollWheelValue,
                    ButtonState.Released, savedFrameMs.MiddleButton, savedFrameMs.RightButton,
                    savedFrameMs.XButton1, savedFrameMs.XButton2));
            }

            try
            {
                if (!HasAnyCustomScale() || _runHudSelfEvents == null || _getBlocked == null || origChildren == null)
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

                MouseState dispatchMs = _getFrameMouse(frame);
                for (int i = 0; i < _childSnapshot.Count; i++)
                {
                    object child = _childSnapshot[i];
                    if (child == null || !_getEnabled(child)) continue;

                    WidgetTransform wt;
                    if (TryGetWidgetTransform(self, child, _lastViewportW, _lastViewportH, out wt))
                    {
                        _setFrameMouse(frame, InverseTransformMouse(dispatchMs, wt));
                        try
                        {
                            _callVirtAg5(child, frame);
                        }
                        finally
                        {
                            _setFrameMouse(frame, dispatchMs);
                        }
                    }
                    else
                    {
                        _callVirtAg5(child, frame);
                    }
                }
                _childSnapshot.Clear();
            }
            finally
            {
                if (draggingInv)
                    _setFrameMouse(frame, savedFrameMs);
            }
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

        private static Action<object, object, object, object> CompileNonVirtAction3(MethodInfo mi)
        {
            ParameterInfo[] ps = mi.GetParameters();
            var dm = new DynamicMethod("ui_nva3_" + mi.Name, typeof(void), new[] { typeof(object), typeof(object), typeof(object), typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Castclass, ps[0].ParameterType);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Castclass, ps[1].ParameterType);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Castclass, ps[2].ParameterType);
            il.Emit(OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object, object, object, object>)dm.CreateDelegate(typeof(Action<object, object, object, object>));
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
