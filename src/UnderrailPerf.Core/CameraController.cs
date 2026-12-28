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
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// High-FPS Modern Camera Engine for Underrail:
    /// 1. Frame-rate-independent exponential camera inertia/damping (144+ FPS silky pan & follow).
    /// 2. Pixel-exact 1:1 Grab-and-Drag Middle-Mouse panning (using Playfield.WorldToScreen 2x2 Jacobian
    ///    inverse, replacing vanilla's FPS-dependent joystick MMB drag while keeping hover/clicks 100% intact).
    /// 3. Smooth continuous zoom (Ctrl + Mouse Wheel or Free Wheel, 0.55x .. 2.25x, Ctrl+MMB reset to 1.00x)
    ///    driving Underrail's native Camera.Zoom + Playfield.SyncZoom + Playfield.RecalcViewport so
    ///    rendering, lighting, mouse picking, and 2x HD textures stay 100% subpixel-aligned.
    /// </summary>
    public static class CameraController
    {
        private static ModConfig _config;
        private static bool _ready;

        // Zero-allocation DynamicMethod delegates for Playfield (a7m/dnn) & Camera (c5m)
        private static Func<object, object> _getCamera;
        private static Func<object, Vector3> _camGetPos;
        private static Action<object, Vector3> _camSetPos;
        private static Func<object, Vector2> _camGetMinPos;
        private static Func<object, Vector2> _camGetMaxPos;
        private static Func<object, float> _camGetZoom;
        private static Action<object, float> _camSetZoom;
        private static Action<object, float> _camSetMinZoom;
        private static Action<object, float> _camSetMaxZoom;
        private static Action<object> _pfSyncZoom;
        private static Action<object> _pfRecalcViewport;
        private static Func<object, float, float, float, Vector2> _pfWorldToScreen;
        private static Action<object, bool> _pfSetMmbDragBool;
        private static Action<object, Nullable<Point>> _pfSetMmbDragAnchor;

        // Live Playfield / Camera tracking
        private static object _activePlayfield;
        private static object _lastPlayfield;
        private static object _lastCamera;
        private static int _staleFrames;

        // Smooth position & zoom state
        private static bool _hasState;
        private static Vector3 _targetPos;
        private static Vector3 _smoothPos;
        private static Vector3 _lastAppliedPos;
        private static float _targetZoom = 1.0f;
        private static float _smoothZoom = 1.0f;
        private static float _lastAppliedZoom = 1.0f;
        private static float _lastGameZoom = 1.0f;
        private static bool _zoomResetRequested;

        // Real mouse/keyboard state captured before Underrail input processing
        private static bool _hasInput;
        private static int _prevMouseX;
        private static int _prevMouseY;
        private static int _prevScrollWheel;
        private static ButtonState _prevMmb;
        private static bool _mmbDragging;
        private static float _pendingDragDx;
        private static float _pendingDragDy;
        private static int _pendingWheelDelta;
        private static bool _consumeWheelForGame;

        public static bool IsReady { get { return _ready; } }
        public static bool IsActive { get { return _ready && _activePlayfield != null && _staleFrames < 5; } }
        public static bool IsMmbDragging { get { return _mmbDragging; } }
        public static float CurrentZoom { get { return _smoothZoom; } }
        public static int ConsumedWheelDelta { get { return _consumeWheelForGame ? _pendingWheelDelta : 0; } }

        public static void Initialize(UnderrailReflection refl, ModConfig config)
        {
            _config = config;
            _ready = false;
            if (refl == null || refl.PlayfieldCameraField == null ||
                refl.CameraGetPositionMethod == null || refl.CameraSetPositionMethod == null)
            {
                ModLogger.Warn("CameraController: Camera interface methods not discovered; modern camera disabled.");
                return;
            }

            try
            {
                _getCamera = CompileFieldGetter<object>(refl.PlayfieldCameraField);
                _camGetPos = CompileInterfaceFunc0<Vector3>(refl.CameraGetPositionMethod);
                _camSetPos = CompileInterfaceAction1<Vector3>(refl.CameraSetPositionMethod);
                if (refl.CameraGetMinPosMethod != null) _camGetMinPos = CompileInterfaceFunc0<Vector2>(refl.CameraGetMinPosMethod);
                if (refl.CameraGetMaxPosMethod != null) _camGetMaxPos = CompileInterfaceFunc0<Vector2>(refl.CameraGetMaxPosMethod);
                if (refl.CameraGetZoomMethod != null) _camGetZoom = CompileInterfaceFunc0<float>(refl.CameraGetZoomMethod);
                if (refl.CameraSetZoomMethod != null) _camSetZoom = CompileInterfaceAction1<float>(refl.CameraSetZoomMethod);
                if (refl.CameraSetMinZoomMethod != null) _camSetMinZoom = CompileInterfaceAction1<float>(refl.CameraSetMinZoomMethod);
                if (refl.CameraSetMaxZoomMethod != null) _camSetMaxZoom = CompileInterfaceAction1<float>(refl.CameraSetMaxZoomMethod);
                if (refl.PlayfieldSyncZoomMethod != null) _pfSyncZoom = CompileAction0(refl.PlayfieldSyncZoomMethod);
                if (refl.PlayfieldRecalcViewportMethod != null) _pfRecalcViewport = CompileAction0(refl.PlayfieldRecalcViewportMethod);
                if (refl.PlayfieldWorldToScreenMethod != null) _pfWorldToScreen = CompileWorldToScreen(refl.PlayfieldWorldToScreenMethod);
                if (refl.PlayfieldMmbDragBoolField != null) _pfSetMmbDragBool = CompileFieldSetter<bool>(refl.PlayfieldMmbDragBoolField);
                if (refl.PlayfieldMmbDragAnchorField != null) _pfSetMmbDragAnchor = CompileFieldSetter<Nullable<Point>>(refl.PlayfieldMmbDragAnchorField);

                _ready = true;
                ModLogger.Info(string.Format(
                    "CameraController ready (SmoothPan=OK, Zoom={0}, 1:1 MMBDrag={1}, RecalcViewport={2}).",
                    (_camGetZoom != null && _camSetZoom != null && _pfSyncZoom != null) ? "OK" : "N/A",
                    (_pfWorldToScreen != null && _pfSetMmbDragBool != null) ? "OK" : "Basic",
                    _pfRecalcViewport != null ? "OK" : "N/A"));
            }
            catch (Exception ex)
            {
                ModLogger.Error("CameraController initialization failed", ex);
                _ready = false;
            }
        }

        public static void RequestZoomReset()
        {
            _zoomResetRequested = true;
        }

        public static void OnPlayfieldTick(object playfieldInstance)
        {
            if (!_ready || playfieldInstance == null) return;
            _activePlayfield = playfieldInstance;
            _staleFrames = 0;

            // Suppress vanilla's joystick MMB drag whenever ModernMmbDrag is active
            if (_config != null && _config.ModernMmbDrag && _pfSetMmbDragBool != null)
            {
                _pfSetMmbDragBool(playfieldInstance, false);
                if (_pfSetMmbDragAnchor != null)
                    _pfSetMmbDragAnchor(playfieldInstance, null);
            }
        }

        /// <summary>
        /// Captures real hardware keyboard/mouse deltas BEFORE Underrail processes its frame update.
        /// </summary>
        public static void CaptureInput(KeyboardState ks, MouseState ms, bool isMenuOpen)
        {
            _pendingDragDx = 0f;
            _pendingDragDy = 0f;
            _pendingWheelDelta = 0;
            _consumeWheelForGame = false;

            if (!_hasInput)
            {
                _hasInput = true;
                _prevMouseX = ms.X;
                _prevMouseY = ms.Y;
                _prevScrollWheel = ms.ScrollWheelValue;
                _prevMmb = ms.MiddleButton;
                _mmbDragging = false;
                return;
            }

            int dx = ms.X - _prevMouseX;
            int dy = ms.Y - _prevMouseY;
            int dWheel = ms.ScrollWheelValue - _prevScrollWheel;

            _prevMouseX = ms.X;
            _prevMouseY = ms.Y;
            _prevScrollWheel = ms.ScrollWheelValue;

            if (!_ready || _config == null || isMenuOpen || !IsActive)
            {
                _mmbDragging = false;
                _prevMmb = ms.MiddleButton;
                return;
            }

            bool ctrlHeld = ks.IsKeyDown(Keys.LeftControl) || ks.IsKeyDown(Keys.RightControl);

            // Ctrl + Middle Click smoothly resets zoom to 1.00x
            if (ctrlHeld && ms.MiddleButton == ButtonState.Pressed && _prevMmb == ButtonState.Released && _config.EnableSmoothZoom)
            {
                _zoomResetRequested = true;
            }

            // Modern 1:1 Grab-and-Drag Middle-Mouse panning
            if (_config.ModernMmbDrag && !ctrlHeld)
            {
                if (ms.MiddleButton == ButtonState.Pressed)
                {
                    if (_mmbDragging)
                    {
                        // Guard against Alt-Tab / cursor warp spikes (> 400px in one frame)
                        if (Math.Abs(dx) < 400 && Math.Abs(dy) < 400)
                        {
                            _pendingDragDx = dx;
                            _pendingDragDy = dy;
                        }
                    }
                    _mmbDragging = true;
                }
                else
                {
                    _mmbDragging = false;
                }
            }
            else
            {
                _mmbDragging = false;
            }

            // Smooth Zoom via Mouse Wheel (Mode 1 = Ctrl+Wheel, Mode 2 = Free Wheel)
            if (_config.EnableSmoothZoom && _config.ZoomWheelMode > 0 && dWheel != 0)
            {
                bool trigger = (_config.ZoomWheelMode == 2) || (_config.ZoomWheelMode == 1 && ctrlHeld);
                if (trigger)
                {
                    _pendingWheelDelta = dWheel;
                    // Hide wheel notch from Underrail's UI/hotbar while Ctrl+Wheel zooming
                    _consumeWheelForGame = true;
                }
            }

            // Keep vanilla's joystick drag disabled before Underrail's MouseMove runs
            if (_config.ModernMmbDrag && _activePlayfield != null && _pfSetMmbDragBool != null)
            {
                _pfSetMmbDragBool(_activePlayfield, false);
                if (_pfSetMmbDragAnchor != null)
                    _pfSetMmbDragAnchor(_activePlayfield, null);
            }

            _prevMmb = ms.MiddleButton;
        }

        /// <summary>
        /// Runs right after Underrail's Game.Update (and before Game.Draw):
        /// integrates Underrail's own camera movement + 1:1 MMB drag + Smooth Zoom,
        /// applies frame-rate-independent exponential damping, and syncs Playfield viewport.
        /// </summary>
        public static void UpdateAfterGameTick(float dt, bool isMenuOpen)
        {
            if (!_ready || _config == null || _activePlayfield == null) return;

            _staleFrames++;
            if (_staleFrames > 4)
            {
                // Playfield is no longer ticking (e.g. player returned to Main Menu / Loading screen)
                _hasState = false;
                _activePlayfield = null;
                _lastPlayfield = null;
                _lastCamera = null;
                _smoothZoom = 1.0f;
                _targetZoom = 1.0f;
                return;
            }

            object cam = _getCamera(_activePlayfield);
            if (cam == null)
            {
                _hasState = false;
                return;
            }

            // Also keep vanilla MMB drag cleared in case MouseDown fired during origUpdate
            if (_config.ModernMmbDrag && _pfSetMmbDragBool != null)
            {
                _pfSetMmbDragBool(_activePlayfield, false);
                if (_pfSetMmbDragAnchor != null)
                    _pfSetMmbDragAnchor(_activePlayfield, null);
            }

            Vector3 curPos = _camGetPos(cam);
            float curZoom = _camGetZoom != null ? _camGetZoom(cam) : 1.0f;

            // Detect new Playfield or new Camera instance (save load / zone change) -> snap immediately!
            if (!_hasState || !ReferenceEquals(_activePlayfield, _lastPlayfield) || !ReferenceEquals(cam, _lastCamera))
            {
                _lastPlayfield = _activePlayfield;
                _lastCamera = cam;
                _targetPos = curPos;
                _smoothPos = curPos;
                _lastAppliedPos = curPos;
                _targetZoom = curZoom;
                _smoothZoom = curZoom;
                _lastAppliedZoom = curZoom;
                _lastGameZoom = curZoom;
                _hasState = true;
                return;
            }

            // Clamp dt for stability across hitches
            if (dt <= 0.0001f) dt = 1f / 60f;
            if (dt > 0.10f) dt = 0.10f;

            bool needsRecalc = false;

            // -----------------------------------------------------------------
            // 1. Position Integration + Exponential Smoothing + 1:1 MMB Drag
            // -----------------------------------------------------------------
            Vector3 gameDelta = curPos - _lastAppliedPos;
            float deltaSq = gameDelta.LengthSquared();

            if (deltaSq > 625.0f) // > 25 tiles jump (zone transition / cutscene snap) -> instant snap
            {
                _targetPos = curPos;
                _smoothPos = curPos;
                _lastAppliedPos = curPos;
            }
            else
            {
                if (deltaSq > 1e-8f)
                    _targetPos += gameDelta;

                // Apply pixel-exact 1:1 Grab-and-Drag MMB pan delta
                if (!isMenuOpen && (_pendingDragDx != 0f || _pendingDragDy != 0f))
                {
                    Vector2 isoDelta = ScreenDeltaToCameraDelta(_activePlayfield, _pendingDragDx, _pendingDragDy, curZoom);
                    _targetPos.X += isoDelta.X * _config.MmbDragSpeed;
                    _targetPos.Y += isoDelta.Y * _config.MmbDragSpeed;
                }

                // Clamp _targetPos to Camera's map bounds so pushing against an edge never builds lag!
                if (_camGetMinPos != null && _camGetMaxPos != null)
                {
                    Vector2 minP = _camGetMinPos(cam);
                    Vector2 maxP = _camGetMaxPos(cam);
                    if (maxP.X > minP.X)
                        _targetPos.X = Math.Max(minP.X, Math.Min(maxP.X, _targetPos.X));
                    if (maxP.Y > minP.Y)
                        _targetPos.Y = Math.Max(minP.Y, Math.Min(maxP.Y, _targetPos.Y));
                }

                if (_config.SmoothCamera)
                {
                    float stiffness = _mmbDragging
                        ? Math.Max(_config.CameraSmoothness * 2.4f, 30.0f)
                        : _config.CameraSmoothness;
                    float alpha = 1.0f - (float)Math.Exp(-stiffness * dt);
                    _smoothPos = Vector3.Lerp(_smoothPos, _targetPos, alpha);
                    if ((_targetPos - _smoothPos).LengthSquared() < 1e-6f)
                        _smoothPos = _targetPos;
                }
                else
                {
                    _smoothPos = _targetPos;
                }

                if ((_smoothPos - curPos).LengthSquared() > 1e-8f)
                {
                    _camSetPos(cam, _smoothPos);
                    Vector3 clamped = _camGetPos(cam);
                    _smoothPos = clamped;
                    _lastAppliedPos = clamped;
                    needsRecalc = true;
                }
                else
                {
                    _lastAppliedPos = curPos;
                }
            }

            // -----------------------------------------------------------------
            // 2. Smooth Continuous Zoom (native Camera.Zoom + SyncZoom + Recalc)
            //    Respects BOTH Underrail's native UI Zoom button/hotkeys AND Ctrl+Wheel!
            // -----------------------------------------------------------------
            if (_camGetZoom != null && _camSetZoom != null && _pfSyncZoom != null)
            {
                if (_config.EnableSmoothZoom)
                {
                    // Ensure engine's MinZoom/MaxZoom accommodate configured range (default 0.85x..3.00x)
                    if (_camSetMinZoom != null) _camSetMinZoom(cam, Math.Min(0.50f, _config.ZoomMin));
                    if (_camSetMaxZoom != null) _camSetMaxZoom(cam, Math.Max(3.00f, _config.ZoomMax));

                    // Detect genuine Underrail UI Zoom button / hotkey changes!
                    // Underrail may re-stamp its previous UI zoom (_lastGameZoom) during Update;
                    // ignore re-stamps of _lastGameZoom so Ctrl+Wheel smooth zoom never snaps back,
                    // while immediately adopting any genuinely NEW zoom value from the UI button!
                    bool changedFromOurs = Math.Abs(curZoom - _lastAppliedZoom) > 0.001f;
                    bool changedFromGame = Math.Abs(curZoom - _lastGameZoom) > 0.001f;
                    if (changedFromOurs && changedFromGame)
                    {
                        _lastGameZoom = curZoom;
                        if (_pendingWheelDelta == 0)
                            _targetZoom = curZoom;
                    }

                    if (_zoomResetRequested)
                    {
                        _targetZoom = 1.0f;
                        _zoomResetRequested = false;
                    }

                    if (_pendingWheelDelta != 0)
                    {
                        float notches = _pendingWheelDelta / 120.0f;
                        _targetZoom *= (float)Math.Pow(1.0 + _config.ZoomSpeed, notches);
                        _targetZoom = Math.Max(_config.ZoomMin, Math.Min(_config.ZoomMax, _targetZoom));
                    }

                    float zoomStiffness = Math.Max(6.0f, _config.CameraSmoothness * 0.95f);
                    float alphaZ = _config.SmoothCamera
                        ? (1.0f - (float)Math.Exp(-zoomStiffness * dt))
                        : 1.0f;
                    _smoothZoom = _smoothZoom + (_targetZoom - _smoothZoom) * alphaZ;
                    if (Math.Abs(_targetZoom - _smoothZoom) < 0.0005f)
                        _smoothZoom = _targetZoom;

                    if (Math.Abs(_smoothZoom - curZoom) > 0.0004f)
                    {
                        _camSetZoom(cam, _smoothZoom);
                        _pfSyncZoom(_activePlayfield);
                        _lastAppliedZoom = _camGetZoom(cam);
                        _smoothZoom = _lastAppliedZoom;
                        needsRecalc = true;
                    }
                    else
                    {
                        _lastAppliedZoom = curZoom;
                    }
                }
                else
                {
                    _targetZoom = curZoom;
                    _smoothZoom = curZoom;
                    _lastAppliedZoom = curZoom;
                    _lastGameZoom = curZoom;
                }
            }

            if (needsRecalc && _pfRecalcViewport != null)
            {
                _pfRecalcViewport(_activePlayfield);
            }
        }

        /// <summary>
        /// Converts a screen-space pixel drag (dx, dy) into exact isometric Camera.Position delta
        /// using the 2x2 Jacobian inverse of Playfield.WorldToScreen(x, y, 0).
        /// </summary>
        private static Vector2 ScreenDeltaToCameraDelta(object playfield, float dx, float dy, float zoom)
        {
            if (_pfWorldToScreen != null)
            {
                Vector2 p0 = _pfWorldToScreen(playfield, 0f, 0f, 0f);
                Vector2 px = _pfWorldToScreen(playfield, 1f, 0f, 0f) - p0;
                Vector2 py = _pfWorldToScreen(playfield, 0f, 1f, 0f) - p0;
                float det = px.X * py.Y - py.X * px.Y;
                if (Math.Abs(det) > 1e-3f)
                {
                    float dCamX = -(dx * py.Y - dy * py.X) / det;
                    float dCamY = -(px.X * dy - px.Y * dx) / det;
                    return new Vector2(dCamX, dCamY);
                }
            }

            // Fallback isometric conversion if WorldToScreen is unavailable
            float invZ = 1.0f / Math.Max(0.25f, zoom);
            float kX = 1.0f / 50.0f * invZ;
            float kY = 1.0f / 25.0f * invZ;
            return new Vector2(-(dx * kX + dy * kY) * 0.5f, -(dy * kY - dx * kX) * 0.5f);
        }

        // ====================================================================
        // Compiled zero-allocation DynamicMethod reflection helpers
        // ====================================================================
        private static Func<object, T> CompileFieldGetter<T>(FieldInfo fi)
        {
            var dm = new DynamicMethod("cam_get_" + fi.Name, typeof(T), new[] { typeof(object) }, fi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, fi.DeclaringType);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            return (Func<object, T>)dm.CreateDelegate(typeof(Func<object, T>));
        }

        private static Action<object, T> CompileFieldSetter<T>(FieldInfo fi)
        {
            var dm = new DynamicMethod("cam_set_" + fi.Name, typeof(void), new[] { typeof(object), typeof(T) }, fi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, fi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, fi);
            il.Emit(OpCodes.Ret);
            return (Action<object, T>)dm.CreateDelegate(typeof(Action<object, T>));
        }

        private static Func<object, T> CompileInterfaceFunc0<T>(MethodInfo mi)
        {
            var dm = new DynamicMethod("cam_call_" + mi.Name, typeof(T), new[] { typeof(object) }, typeof(CameraController), true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Callvirt, mi);
            il.Emit(OpCodes.Ret);
            return (Func<object, T>)dm.CreateDelegate(typeof(Func<object, T>));
        }

        private static Action<object, T> CompileInterfaceAction1<T>(MethodInfo mi)
        {
            var dm = new DynamicMethod("cam_call_" + mi.Name, typeof(void), new[] { typeof(object), typeof(T) }, typeof(CameraController), true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object, T>)dm.CreateDelegate(typeof(Action<object, T>));
        }

        private static Action<object> CompileAction0(MethodInfo mi)
        {
            var dm = new DynamicMethod("pf_call_" + mi.Name, typeof(void), new[] { typeof(object) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(mi.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<object>)dm.CreateDelegate(typeof(Action<object>));
        }

        private static Func<object, float, float, float, Vector2> CompileWorldToScreen(MethodInfo mi)
        {
            var dm = new DynamicMethod("pf_w2s", typeof(Vector2),
                new[] { typeof(object), typeof(float), typeof(float), typeof(float) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(mi.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Func<object, float, float, float, Vector2>)dm.CreateDelegate(typeof(Func<object, float, float, float, Vector2>));
        }
    }
}
