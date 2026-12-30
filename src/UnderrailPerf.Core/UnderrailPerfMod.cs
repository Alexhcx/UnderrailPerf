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
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Main orchestrator for UnderrailPerf.
    /// Installs lifecycle hooks on Underrail's XNA Game class (tb/enu), upgrades GraphicsProfile to HiDef,
    /// unlocks FPS, replaces ContentManager (ewl) for HD textures/shaders, attaches SpriteBatchOptimizer,
    /// hooks GraphicsDevice.SetRenderTarget for World-before-UI post-processing, and drives InGameOverlay.
    /// </summary>
    public static class UnderrailPerfMod
    {
        private static string _modDir;
        private static string _gameDir;
        private static ModConfig _config;
        private static UnderrailReflection _refl;
        private static PostProcessPipeline _postProcess;
        private static InGameOverlay _overlay;
        private static PerfContentManager _contentMgr;

        private static Game _game;
        private static GraphicsDeviceManager _gdm;

        private static NativeDetour _detourInit;
        private static NativeDetour _detourUpdate;
        private static NativeDetour _detourDraw;
        private static NativeDetour _detourSetContent;
        private static NativeDetour _detourSetRt;
        private static NativeDetour _detourBaseDir;
        private static NativeDetour _detourCameraScroll;
        private static NativeDetour _detourKeyboardGetState;
        private static NativeDetour _detourMouseGetState;

        // Bound delegates to invoke original methods while their detours are briefly suspended
        private static Action<Game> _origInitialize;
        private static Action<Game, GameTime> _origUpdate;
        private static Action<Game, GameTime> _origDraw;
        private static Action<Game, ContentManager> _origSetContent;
        private static Action<GraphicsDevice, RenderTarget2D> _origSetRt;
        private static Action<object> _origCameraScroll;
        private static Func<PlayerIndex, KeyboardState> _origKeyboardGetState;
        private static Func<MouseState> _origMouseGetState;

        // Fast DynamicMethod accessors for camera scroll speed normalization (a7m -> dnx.scrollSpeed)
        private static Func<object, object> _getScrollSettings;
        private static Func<object, float> _getScrollSpeed;
        private static Action<object, float> _setScrollSpeed;

        // Live frame delta-time & menu input suppression state
        private static float _currentUpdateDt = 1f / 60f;
        private static bool _suppressGameInput;
        private static int _lastRealScrollWheel;
        private static int _consumedWheelOffset;

        public static UnderrailReflection Reflection { get { return _refl; } }

        private const string AppDomainBootstrapKey = "UnderrailPerf.Bootstrapped";
        private static bool _initialized;

        /// <summary>
        /// Process-wide guard preventing duplicate initialization if both the BepInEx 6 plugin
        /// (UnderrailPerf.BepInEx.dll) and Life on Rails module (UnderrailPerf.Module.dll) are installed.
        /// </summary>
        public static bool IsAlreadyBootstrappedInProcess()
        {
            return _initialized || AppDomain.CurrentDomain.GetData(AppDomainBootstrapKey) != null;
        }

        public static bool Bootstrap(Assembly underrailAssembly, string modDir, string gameDir = null)
        {
            if (IsAlreadyBootstrappedInProcess())
                return false;

            _initialized = true;
            AppDomain.CurrentDomain.SetData(AppDomainBootstrapKey, modDir ?? "initialized");
            _modDir = modDir;
            _gameDir = !string.IsNullOrEmpty(gameDir) ? gameDir : Path.GetDirectoryName(underrailAssembly.Location);

            string iniPath = Path.Combine(modDir, "UnderrailPerf.ini");
            _config = ModConfig.Load(iniPath);
            ModLogger.Initialize(modDir, _config.LogVerbose);
            ModLogger.Info("UnderrailPerf v1.2 initializing from: " + modDir + " (GameDir=" + _gameDir + ")");

            // If launcher is run from outside the game folder (e.g. dist\), redirect AppDomain.BaseDirectory
            // so Underrail finds Data\, masterconfig.xml, Locale\Masks\*.pak, and DLC assets seamlessly!
            InstallBaseDirectoryRedirectIfNeeded();

            if (!_config.Enabled)
            {
                ModLogger.Info("Mod disabled via UnderrailPerf.ini (Enabled=false). Running vanilla Underrail.");
                return true;
            }

            _refl = new UnderrailReflection(underrailAssembly);
            _postProcess = new PostProcessPipeline(modDir, _config);
            _overlay = new InGameOverlay(_config, OnHotReloadShaders, ApplyFpsSettings);

            InstallGameLifecycleHooks();
            SpriteBatchOptimizer.InstallHooks(_refl, _config);
            CameraController.Initialize(_refl, _config);
            PerformanceOptimizer.Initialize(_config);
            UiScaler.Initialize(_refl, _config);
            return true;
        }

        private static void InstallBaseDirectoryRedirectIfNeeded()
        {
            try
            {
                string curBase = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
                string tgtGame = (_gameDir ?? "").TrimEnd('\\', '/');
                if (!string.IsNullOrEmpty(tgtGame) && !string.Equals(curBase, tgtGame, StringComparison.OrdinalIgnoreCase))
                {
                    if (!_gameDir.EndsWith("\\")) _gameDir += "\\";
                    PropertyInfo prop = typeof(AppDomain).GetProperty("BaseDirectory", BindingFlags.Public | BindingFlags.Instance);
                    MethodInfo getter = prop != null ? prop.GetGetMethod() : null;
                    if (getter != null)
                    {
                        MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_GetBaseDirectory", BindingFlags.NonPublic | BindingFlags.Static);
                        _detourBaseDir = NativeDetour.Create(getter, hook, "AppDomain.get_BaseDirectory");
                        ModLogger.Info("Redirected AppDomain.BaseDirectory -> " + _gameDir);
                    }
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Could not redirect AppDomain.BaseDirectory: " + ex.Message);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Hook_GetBaseDirectory(AppDomain self)
        {
            return _gameDir;
        }

        /// <summary>
        /// Pre-configures the instantiated Underrail Game object BEFORE game.Run() creates the D3D9 device.
        /// Guarantees GraphicsProfile.HiDef is active from the very first GraphicsDevice creation!
        /// </summary>
        public static void PrepareGameInstance(Game game)
        {
            if (game == null || _config == null || !_config.Enabled) return;

            _game = game;
            _gdm = _refl != null ? _refl.GetGraphicsDeviceManager(game) : null;

            if (_gdm != null)
            {
                if (_config.ForceHiDefProfile)
                {
                    _gdm.GraphicsProfile = GraphicsProfile.HiDef;
                    ModLogger.Info("Set GraphicsDeviceManager.GraphicsProfile = HiDef (before device creation).");
                }

                _gdm.SynchronizeWithVerticalRetrace = _config.VSync;

                _gdm.PreparingDeviceSettings += (sender, e) =>
                {
                    if (_config.ForceHiDefProfile)
                        e.GraphicsDeviceInformation.GraphicsProfile = GraphicsProfile.HiDef;
                    e.GraphicsDeviceInformation.PresentationParameters.RenderTargetUsage = RenderTargetUsage.PreserveContents;
                    PresentationParameters pp = e.GraphicsDeviceInformation.PresentationParameters;
                    ModLogger.Info(string.Format("PreparingDeviceSettings -> Profile={0}, BackBuffer={1}x{2}, FullScreen={3}",
                        e.GraphicsDeviceInformation.GraphicsProfile, pp.BackBufferWidth, pp.BackBufferHeight, pp.IsFullScreen));
                };
            }

            ApplyFpsSettings();
        }

        public static void ApplyFpsSettings()
        {
            if (_game == null || _config == null) return;
            try
            {
                if (_config.UnlockFps)
                {
                    if (_config.TargetFps <= 0 || (_config.EnablePreciseFramePacer && !_config.VSync))
                    {
                        // Let PerformanceOptimizer.PaceFrame() handle sub-millisecond Sleep(1)+SpinWait pacing
                        // (avoids XNA's choppy fixed-timestep sleep loop and IsRunningSlowly multi-Update hitches!)
                        _game.IsFixedTimeStep = false;
                    }
                    else
                    {
                        _game.IsFixedTimeStep = true;
                        _game.TargetElapsedTime = TimeSpan.FromTicks((long)(TimeSpan.TicksPerSecond / (double)_config.TargetFps));
                    }
                }
                else
                {
                    _game.IsFixedTimeStep = true;
                    _game.TargetElapsedTime = TimeSpan.FromTicks(166667); // XNA default 60 FPS
                }

                if (_gdm != null)
                    _gdm.SynchronizeWithVerticalRetrace = _config.VSync;

                PerformanceOptimizer.ResetFramePacer();
                PerformanceOptimizer.ApplyTimerAndGcSettings();

                ModLogger.Info(string.Format("FPS settings applied: UnlockFps={0}, TargetFps={1}, VSync={2}, PrecisePacer={3}, IsFixedTimeStep={4}",
                    _config.UnlockFps, _config.TargetFps, _config.VSync, _config.EnablePreciseFramePacer, _game.IsFixedTimeStep));
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Failed applying FPS settings: " + ex.Message);
            }
        }

        private static void OnHotReloadShaders()
        {
            bool postOk = _postProcess != null && _postProcess.LoadOrReloadShader();
            int worldCount;
            string worldStatus;
            bool worldOk = SpriteBatchOptimizer.ReloadAllWorldShaders(_modDir, out worldCount, out worldStatus);

            if (_overlay != null)
            {
                string msg;
                if (postOk && worldOk)
                    msg = "Reloaded PostProcess.fx + " + worldStatus + "!";
                else if (postOk)
                    msg = "PostProcess.fx reloaded (" + worldStatus + ")";
                else if (worldOk)
                    msg = worldStatus + " (PostFX: " + (_postProcess != null ? _postProcess.LastStatusMessage : "N/A") + ")";
                else
                    msg = (_postProcess != null ? _postProcess.LastStatusMessage : "PostFX N/A") + " | " + worldStatus;
                _overlay.ShowToast(msg, 3.5f);
            }
        }

        private static Action<Game> CreateInvoker0(MethodInfo mi)
        {
            var dm = new DynamicMethod("orig_" + mi.Name, typeof(void), new[] { typeof(Game) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            if (mi.DeclaringType != typeof(Game))
                il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<Game>)dm.CreateDelegate(typeof(Action<Game>));
        }

        private static Action<Game, TArg> CreateInvoker1<TArg>(MethodInfo mi)
        {
            var dm = new DynamicMethod("orig_" + mi.Name, typeof(void), new[] { typeof(Game), typeof(TArg) }, mi.DeclaringType, true);
            ILGenerator il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            if (mi.DeclaringType != typeof(Game))
                il.Emit(OpCodes.Castclass, mi.DeclaringType);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, mi);
            il.Emit(OpCodes.Ret);
            return (Action<Game, TArg>)dm.CreateDelegate(typeof(Action<Game, TArg>));
        }

        private static void InstallGameLifecycleHooks()
        {
            if (_refl.GameInitializeMethod != null)
            {
                _origInitialize = CreateInvoker0(_refl.GameInitializeMethod);
                MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_Initialize", BindingFlags.NonPublic | BindingFlags.Static);
                _detourInit = NativeDetour.Create(_refl.GameInitializeMethod, hook, "Game.Initialize");
                ModLogger.Info("Hooked Game.Initialize.");
            }

            if (_refl.GameUpdateMethod != null)
            {
                _origUpdate = CreateInvoker1<GameTime>(_refl.GameUpdateMethod);
                MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_Update", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo tramp = typeof(UnderrailPerfMod).GetMethod("Tramp_Update", BindingFlags.NonPublic | BindingFlags.Static);
                _detourUpdate = NativeDetour.CreateWithTrampoline(_refl.GameUpdateMethod, hook, tramp, "Game.Update");
                ModLogger.Info("Hooked Game.Update (Trampoline=" + _detourUpdate.HasTrampoline + ").");
            }

            if (_refl.GameDrawMethod != null)
            {
                _origDraw = CreateInvoker1<GameTime>(_refl.GameDrawMethod);
                MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_Draw", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo tramp = typeof(UnderrailPerfMod).GetMethod("Tramp_Draw", BindingFlags.NonPublic | BindingFlags.Static);
                _detourDraw = NativeDetour.CreateWithTrampoline(_refl.GameDrawMethod, hook, tramp, "Game.Draw");
                ModLogger.Info("Hooked Game.Draw (Trampoline=" + _detourDraw.HasTrampoline + ").");
            }

            // Intercept Game.set_Content so DynamicResourceManager receives our PerfContentManager
            // from the very moment tb::Initialize() assigns new ewl(...)!
            if (_config.EnableHdTextureOverrides || _config.EnableShaderOverrides)
            {
                PropertyInfo contentProp = typeof(Game).GetProperty("Content", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo setContent = contentProp != null ? contentProp.GetSetMethod(true) : null;
                if (setContent != null)
                {
                    _origSetContent = CreateInvoker1<ContentManager>(setContent);
                    MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_SetContent", BindingFlags.NonPublic | BindingFlags.Static);
                    _detourSetContent = NativeDetour.Create(setContent, hook, "Game.set_Content");
                    ModLogger.Info("Hooked Game.set_Content (early HD texture & custom shader interception).");
                }
            }

            // Intercept GraphicsDevice.SetRenderTarget(RenderTarget2D):
            // Underrail calls SetRenderTarget(null) at 0x00434281 right between World rendering and UI rendering!
            // Hooking this lets us composite World-Only post-processing onto the backbuffer right before UI draws
            // (keeping all HUD/dialog text 100% razor-sharp!) AND prevents LayeredCharacter from dropping _sceneRt.
            MethodInfo setRtMethod = typeof(GraphicsDevice).GetMethod(
                "SetRenderTarget",
                BindingFlags.Public | BindingFlags.Instance,
                null,
                new[] { typeof(RenderTarget2D) },
                null);
            if (setRtMethod != null)
            {
                var dm = new DynamicMethod("orig_SetRenderTarget", typeof(void),
                    new[] { typeof(GraphicsDevice), typeof(RenderTarget2D) }, typeof(GraphicsDevice), true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, setRtMethod);
                il.Emit(OpCodes.Ret);
                _origSetRt = (Action<GraphicsDevice, RenderTarget2D>)dm.CreateDelegate(typeof(Action<GraphicsDevice, RenderTarget2D>));

                MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_SetRenderTarget", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo tramp = typeof(UnderrailPerfMod).GetMethod("Tramp_SetRenderTarget", BindingFlags.NonPublic | BindingFlags.Static);
                _detourSetRt = NativeDetour.CreateWithTrampoline(setRtMethod, hook, tramp, "GraphicsDevice.SetRenderTarget");
                ModLogger.Info("Hooked GraphicsDevice.SetRenderTarget (World-before-UI compositing, Trampoline=" + _detourSetRt.HasTrampoline + ").");
            }

            // Hook Keyboard.GetState() and Mouse.GetState() so opening the Insert menu freezes all game input & camera pan
            InstallInputSuppressionHooks();

            // Hook Underrail's per-frame camera scroll tick (a7m::0x06000ce9) to normalize 60Hz scroll speed at high FPS
            InstallCameraScrollHook();
        }

        private static void InstallInputSuppressionHooks()
        {
            try
            {
                // Hook GetState(PlayerIndex) rather than the tiny 0-arg wrapper which x86 JIT inlines!
                MethodInfo kbGet = typeof(Keyboard).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(PlayerIndex) }, null);
                if (kbGet != null)
                {
                    _origKeyboardGetState = (Func<PlayerIndex, KeyboardState>)Delegate.CreateDelegate(typeof(Func<PlayerIndex, KeyboardState>), kbGet);
                    MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_KeyboardGetState", BindingFlags.NonPublic | BindingFlags.Static);
                    MethodInfo tramp = typeof(UnderrailPerfMod).GetMethod("Tramp_KeyboardGetState", BindingFlags.NonPublic | BindingFlags.Static);
                    _detourKeyboardGetState = NativeDetour.CreateWithTrampoline(kbGet, hook, tramp, "Keyboard.GetState(PlayerIndex)");
                    ModLogger.Info("Hooked Keyboard.GetState(PlayerIndex) (menu input blocking, Trampoline=" + _detourKeyboardGetState.HasTrampoline + ").");
                }

                MethodInfo msGet = typeof(Mouse).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (msGet != null)
                {
                    _origMouseGetState = (Func<MouseState>)Delegate.CreateDelegate(typeof(Func<MouseState>), msGet);
                    MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_MouseGetState", BindingFlags.NonPublic | BindingFlags.Static);
                    MethodInfo tramp = typeof(UnderrailPerfMod).GetMethod("Tramp_MouseGetState", BindingFlags.NonPublic | BindingFlags.Static);
                    _detourMouseGetState = NativeDetour.CreateWithTrampoline(msGet, hook, tramp, "Mouse.GetState");
                    ModLogger.Info("Hooked Mouse.GetState (menu edge-scroll & click blocking, Trampoline=" + _detourMouseGetState.HasTrampoline + ").");
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Failed installing input suppression hooks: " + ex.Message);
            }
        }

        private static void InstallCameraScrollHook()
        {
            try
            {
                if (_refl.TickCameraScrollMethod == null || _refl.PlayfieldScrollSettingsField == null || _refl.ScrollSpeedFloatField == null)
                {
                    ModLogger.Warn("Camera scroll methods not found; skipping high-FPS scroll speed normalization.");
                    return;
                }

                // Compile fast DynamicMethod invoker & field accessors
                MethodInfo tickMi = _refl.TickCameraScrollMethod;
                var dmInvoke = new DynamicMethod("orig_TickCameraScroll", typeof(void), new[] { typeof(object) }, tickMi.DeclaringType, true);
                ILGenerator il0 = dmInvoke.GetILGenerator();
                il0.Emit(OpCodes.Ldarg_0);
                il0.Emit(OpCodes.Castclass, tickMi.DeclaringType);
                il0.Emit(OpCodes.Call, tickMi);
                il0.Emit(OpCodes.Ret);
                _origCameraScroll = (Action<object>)dmInvoke.CreateDelegate(typeof(Action<object>));

                FieldInfo fSettings = _refl.PlayfieldScrollSettingsField;
                var dmGetSet = new DynamicMethod("get_ScrollSettings", typeof(object), new[] { typeof(object) }, fSettings.DeclaringType, true);
                ILGenerator il1 = dmGetSet.GetILGenerator();
                il1.Emit(OpCodes.Ldarg_0);
                il1.Emit(OpCodes.Castclass, fSettings.DeclaringType);
                il1.Emit(OpCodes.Ldfld, fSettings);
                il1.Emit(OpCodes.Ret);
                _getScrollSettings = (Func<object, object>)dmGetSet.CreateDelegate(typeof(Func<object, object>));

                FieldInfo fSpeed = _refl.ScrollSpeedFloatField;
                var dmGetSpd = new DynamicMethod("get_ScrollSpeed", typeof(float), new[] { typeof(object) }, fSpeed.DeclaringType, true);
                ILGenerator il2 = dmGetSpd.GetILGenerator();
                il2.Emit(OpCodes.Ldarg_0);
                il2.Emit(OpCodes.Castclass, fSpeed.DeclaringType);
                il2.Emit(OpCodes.Ldfld, fSpeed);
                il2.Emit(OpCodes.Ret);
                _getScrollSpeed = (Func<object, float>)dmGetSpd.CreateDelegate(typeof(Func<object, float>));

                var dmSetSpd = new DynamicMethod("set_ScrollSpeed", typeof(void), new[] { typeof(object), typeof(float) }, fSpeed.DeclaringType, true);
                ILGenerator il3 = dmSetSpd.GetILGenerator();
                il3.Emit(OpCodes.Ldarg_0);
                il3.Emit(OpCodes.Castclass, fSpeed.DeclaringType);
                il3.Emit(OpCodes.Ldarg_1);
                il3.Emit(OpCodes.Stfld, fSpeed);
                il3.Emit(OpCodes.Ret);
                _setScrollSpeed = (Action<object, float>)dmSetSpd.CreateDelegate(typeof(Action<object, float>));

                MethodInfo hook = typeof(UnderrailPerfMod).GetMethod("Hook_TickCameraScroll", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo tramp = typeof(UnderrailPerfMod).GetMethod("Tramp_TickCameraScroll", BindingFlags.NonPublic | BindingFlags.Static);
                _detourCameraScroll = NativeDetour.CreateWithTrampoline(tickMi, hook, tramp, "Playfield.TickCameraScroll");
                ModLogger.Info("Hooked Playfield.TickCameraScroll (60Hz delta-time normalization, Trampoline=" + _detourCameraScroll.HasTrampoline + ").");
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Failed installing camera scroll hook: " + ex.Message);
            }
        }

        // ====================================================================
        // Lock-free x86 trampoline stub slots (patched ONCE at startup to jump
        // straight into executable VirtualAlloc stubs — ZERO VirtualProtect/frame!)
        // ====================================================================
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_Update(Game self, GameTime gameTime)
        {
            if (self == null && gameTime == null) throw new InvalidOperationException("Tramp_Update");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_Draw(Game self, GameTime gameTime)
        {
            if (self == null && gameTime == null) throw new InvalidOperationException("Tramp_Draw");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_SetRenderTarget(GraphicsDevice gd, RenderTarget2D rt)
        {
            if (gd == null && rt == null) throw new InvalidOperationException("Tramp_SetRenderTarget");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyboardState Tramp_KeyboardGetState(PlayerIndex playerIndex)
        {
            if ((int)playerIndex == -999999) throw new InvalidOperationException("Tramp_KeyboardGetState");
            return default(KeyboardState);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static MouseState Tramp_MouseGetState()
        {
            if (_currentUpdateDt < -999999f) throw new InvalidOperationException("Tramp_MouseGetState");
            return default(MouseState);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_TickCameraScroll(object self)
        {
            if (self == null && _currentUpdateDt < -999999f) throw new InvalidOperationException("Tramp_TickCameraScroll");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyboardState Hook_KeyboardGetState(PlayerIndex playerIndex)
        {
            if (_suppressGameInput)
                return new KeyboardState();

            if (_detourKeyboardGetState != null && _detourKeyboardGetState.HasTrampoline)
                return Tramp_KeyboardGetState(playerIndex);

            _detourKeyboardGetState.Suspend();
            try
            {
                return _origKeyboardGetState(playerIndex);
            }
            finally
            {
                _detourKeyboardGetState.Resume();
            }
        }

        private static MouseState GetRealMouseState()
        {
            if (_detourMouseGetState == null)
                return Mouse.GetState();
            if (_detourMouseGetState.HasTrampoline)
                return Tramp_MouseGetState();
            if (_origMouseGetState == null)
                return Mouse.GetState();
            _detourMouseGetState.Suspend();
            try
            {
                return _origMouseGetState();
            }
            finally
            {
                _detourMouseGetState.Resume();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static MouseState Hook_MouseGetState()
        {
            if (_suppressGameInput)
            {
                int cx = 640, cy = 360;
                if (_game != null && _game.GraphicsDevice != null && !_game.GraphicsDevice.IsDisposed)
                {
                    cx = _game.GraphicsDevice.PresentationParameters.BackBufferWidth / 2;
                    cy = _game.GraphicsDevice.PresentationParameters.BackBufferHeight / 2;
                }
                return new MouseState(cx, cy, _lastRealScrollWheel - _consumedWheelOffset,
                    ButtonState.Released, ButtonState.Released, ButtonState.Released,
                    ButtonState.Released, ButtonState.Released);
            }

            MouseState ms;
            if (_detourMouseGetState != null && _detourMouseGetState.HasTrampoline)
            {
                ms = Tramp_MouseGetState();
            }
            else
            {
                _detourMouseGetState.Suspend();
                try
                {
                    ms = _origMouseGetState();
                }
                finally
                {
                    _detourMouseGetState.Resume();
                }
            }
            _lastRealScrollWheel = ms.ScrollWheelValue;
            if (_consumedWheelOffset != 0)
            {
                return new MouseState(ms.X, ms.Y, ms.ScrollWheelValue - _consumedWheelOffset,
                    ms.LeftButton, ms.MiddleButton, ms.RightButton, ms.XButton1, ms.XButton2);
            }
            return ms;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_TickCameraScroll(object self)
        {
            CameraController.OnPlayfieldTick(self);

            if (_overlay != null && _overlay.IsMenuOpen)
                return;

            // Skip edge-scroll while actively 1:1 MMB dragging so edges don't double-scroll
            if (CameraController.IsMmbDragging)
                return;

            if (_config != null && _config.NormalizeCameraScroll && _getScrollSettings != null)
            {
                object settings = _getScrollSettings(self);
                if (settings != null)
                {
                    float origSpeed = _getScrollSpeed(settings);
                    float dtScale = Math.Min(2.0f, Math.Max(0.01f, _currentUpdateDt * 60.0f));
                    _setScrollSpeed(settings, origSpeed * dtScale * _config.CameraScrollScale);
                    try
                    {
                        CallOrigCameraScroll(self);
                    }
                    finally
                    {
                        _setScrollSpeed(settings, origSpeed);
                    }
                    return;
                }
            }

            CallOrigCameraScroll(self);
        }

        private static void CallOrigCameraScroll(object self)
        {
            if (_detourCameraScroll != null && _detourCameraScroll.HasTrampoline)
            {
                Tramp_TickCameraScroll(self);
                return;
            }
            _detourCameraScroll.Suspend();
            try
            {
                _origCameraScroll(self);
            }
            finally
            {
                _detourCameraScroll.Resume();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_SetRenderTarget(GraphicsDevice gd, RenderTarget2D rt)
        {
            // Fast path: our own PostProcessPipeline passes, or not currently capturing a frame
            if (_postProcess == null || _postProcess.IsInternalRtSwitch || !_postProcess.IsCapturing)
            {
                CallOrigSetRt(gd, rt);
                return;
            }

            if (rt == null)
            {
                RenderTarget2D sceneRt = _postProcess.SceneRenderTarget;
                RenderTargetBinding[] active = gd.GetRenderTargets();
                if (active != null && active.Length > 0)
                {
                    if (active[0].RenderTarget == sceneRt)
                    {
                        // Underrail's World pass (0x00434281) just finished and is switching to backbuffer for UI/overlays!
                        // Composite the SM 3.0 post-processed World onto backbuffer now so UI draws razor-sharp on top!
                        _postProcess.EndSceneCaptureAndComposite();
                        return;
                    }
                    else
                    {
                        // Offscreen RT (e.g. LayeredCharacter 512x512 @ 0x00525f3c or screenshot RT) finishing:
                        // Return to _sceneRt instead of exposing the uninitialized backbuffer!
                        CallOrigSetRt(gd, sceneRt);
                        return;
                    }
                }
            }

            CallOrigSetRt(gd, rt);
        }

        private static void CallOrigSetRt(GraphicsDevice gd, RenderTarget2D rt)
        {
            if (_detourSetRt != null && _detourSetRt.HasTrampoline)
            {
                Tramp_SetRenderTarget(gd, rt);
                return;
            }
            _detourSetRt.Suspend();
            try
            {
                _origSetRt(gd, rt);
            }
            finally
            {
                _detourSetRt.Resume();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_SetContent(Game self, ContentManager value)
        {
            ContentManager toAssign = value;
            try
            {
                if (value != null && !(value is PerfContentManager) && self != null && self.GraphicsDevice != null)
                {
                    string rootDir = value.RootDirectory;
                    if (!Directory.Exists(rootDir) && !string.IsNullOrEmpty(_gameDir))
                    {
                        string candidate = Path.Combine(_gameDir, "Data");
                        if (Directory.Exists(candidate))
                            rootDir = candidate;
                    }
                    _contentMgr = new PerfContentManager(
                        value.ServiceProvider,
                        rootDir,
                        self.GraphicsDevice,
                        _modDir,
                        _config,
                        _gameDir);
                    toAssign = _contentMgr;
                    ModLogger.Info("Intercepted Game.Content assignment -> PerfContentManager (Root=" + rootDir + ").");
                }
            }
            catch (Exception ex)
            {
                ModLogger.Error("Error wrapping ContentManager in Hook_SetContent", ex);
                toAssign = value;
            }

            _detourSetContent.Suspend();
            try
            {
                _origSetContent(self, toAssign);
            }
            finally
            {
                _detourSetContent.Resume();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_Initialize(Game self)
        {
            if (_game == null)
                PrepareGameInstance(self);

            // Enforce HiDef before original Initialize loads shaders/textures
            if (_gdm != null && _config.ForceHiDefProfile && self.GraphicsDevice != null &&
                self.GraphicsDevice.GraphicsProfile != GraphicsProfile.HiDef)
            {
                try
                {
                    _gdm.GraphicsProfile = GraphicsProfile.HiDef;
                    _gdm.ApplyChanges();
                }
                catch (Exception ex)
                {
                    ModLogger.Warn("Could not switch to HiDef in Initialize: " + ex.Message);
                }
            }

            // Call original tb::Initialize()
            _detourInit.Suspend();
            try
            {
                _origInitialize(self);
            }
            finally
            {
                _detourInit.Resume();
            }

            // Swap Underrail's ContentManager (ewl) only if Hook_SetContent didn't already wrap it
            try
            {
                if ((_config.EnableHdTextureOverrides || _config.EnableShaderOverrides) &&
                    self.Content != null && !(self.Content is PerfContentManager))
                {
                    _contentMgr = new PerfContentManager(
                        self.Content.ServiceProvider,
                        self.Content.RootDirectory,
                        self.GraphicsDevice,
                        _modDir,
                        _config,
                        _gameDir);
                    self.Content = _contentMgr;
                    ModLogger.Info("Replaced Game.Content with PerfContentManager (Root=" + self.Content.RootDirectory + ").");
                }
            }
            catch (Exception ex)
            {
                ModLogger.Error("Failed swapping ContentManager", ex);
            }

            // Initialize PostProcessPipeline & InGameOverlay on the live GraphicsDevice
            try
            {
                if (self.GraphicsDevice != null)
                {
                    _postProcess.Initialize(self.GraphicsDevice);
                    _overlay.Initialize(self.GraphicsDevice);
                }
            }
            catch (Exception ex)
            {
                ModLogger.Error("Failed initializing graphics pipeline/overlay", ex);
            }

            // Re-apply FPS settings after Initialize in case gameconfig.xml overwrote VSync
            ApplyFpsSettings();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_Update(Game self, GameTime gameTime)
        {
            float dt = gameTime != null ? (float)gameTime.ElapsedGameTime.TotalSeconds : (1f / 60f);
            if (dt > 0.0005f && dt < 0.25f)
                _currentUpdateDt = dt;

            // Overlay & CameraController read real hardware input BEFORE suppressing game input
            _suppressGameInput = false;
            try
            {
                if (_overlay != null)
                    _overlay.Update(dt);

                bool menuNow = _overlay != null && _overlay.IsMenuOpen;
                KeyboardState realKs = Keyboard.GetState();
                MouseState realMs = GetRealMouseState();
                _lastRealScrollWheel = realMs.ScrollWheelValue;
                CameraController.CaptureInput(realKs, realMs, menuNow);
                int consumedWheel = CameraController.ConsumedWheelDelta;
                if (consumedWheel != 0)
                    _consumedWheelOffset += consumedWheel;
            }
            catch (Exception ex)
            {
                ModLogger.Debug("Overlay/Camera input error: " + ex.Message);
            }

            bool blockInput = _overlay != null && _overlay.IsMenuOpen;
            _suppressGameInput = blockInput;
            if (_detourUpdate != null && _detourUpdate.HasTrampoline)
            {
                try { Tramp_Update(self, gameTime); }
                finally { _suppressGameInput = false; }
            }
            else
            {
                _detourUpdate.Suspend();
                try
                {
                    _origUpdate(self, gameTime);
                }
                finally
                {
                    _detourUpdate.Resume();
                    _suppressGameInput = false;
                }
            }

            // Apply high-FPS smooth camera damping, 1:1 MMB drag, and continuous zoom right before Draw()
            try
            {
                CameraController.UpdateAfterGameTick(_currentUpdateDt, blockInput);
                PerformanceOptimizer.OnFrameCheckTransitions(CameraController.IsActive);
            }
            catch (Exception ex)
            {
                ModLogger.Debug("CameraController.UpdateAfterGameTick error: " + ex.Message);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_Draw(Game self, GameTime gameTime)
        {
            SpriteBatchOptimizer.BeginFrameStats();

            float dt = gameTime != null ? (float)gameTime.ElapsedGameTime.TotalSeconds : 0.016f;
            SpriteBatchOptimizer.AdvanceTime(dt);
            bool captured = false;
            try
            {
                if (_postProcess != null)
                    captured = _postProcess.BeginSceneCapture(dt);
            }
            catch (Exception ex)
            {
                ModLogger.Debug("BeginSceneCapture error: " + ex.Message);
                captured = false;
            }

            // Execute Underrail's full Draw() (renders World into _sceneRt; composites at 0x00434281 before UI!)
            bool blockInput = _overlay != null && _overlay.IsMenuOpen;
            _suppressGameInput = blockInput;
            if (_detourDraw != null && _detourDraw.HasTrampoline)
            {
                try { Tramp_Draw(self, gameTime); }
                finally { _suppressGameInput = false; }
            }
            else
            {
                _detourDraw.Suspend();
                try
                {
                    _origDraw(self, gameTime);
                }
                finally
                {
                    _detourDraw.Resume();
                    _suppressGameInput = false;
                }
            }

            // Apply SM 3.0 Post-Processing composite to backbuffer if still capturing
            // (Main Menu / Loading screens where World 0x00434281 didn't already composite before UI)
            if (captured && _postProcess != null && _postProcess.IsCapturing)
            {
                _postProcess.EndSceneCaptureAndComposite();
            }

            // Draw crisp HUD / Settings Overlay on top of final backbuffer
            try
            {
                if (_overlay != null)
                {
                    _overlay.Draw(_contentMgr, _postProcess);
                }
            }
            catch (Exception ex)
            {
                ModLogger.Debug("Overlay.Draw error: " + ex.Message);
            }

            // Hybrid Sleep(1) + SpinWait precision frame pacer (flat frametimes, zero 15.6ms jitter)
            if (_config != null)
                PerformanceOptimizer.PaceFrame(_config.TargetFps);

            try
            {
                if (_overlay != null)
                    _overlay.RecordFrameEnd();
            }
            catch { }
        }

        public static void Shutdown()
        {
            if (!_initialized) return;
            UiScaler.Shutdown();
            PerformanceOptimizer.Shutdown();
            try { if (_overlay != null) _overlay.Dispose(); } catch { }
            try { if (_postProcess != null) _postProcess.Dispose(); } catch { }
            SpriteBatchOptimizer.Shutdown();
            if (_detourInit != null) { _detourInit.Dispose(); _detourInit = null; }
            if (_detourUpdate != null) { _detourUpdate.Dispose(); _detourUpdate = null; }
            if (_detourDraw != null) { _detourDraw.Dispose(); _detourDraw = null; }
            if (_detourSetContent != null) { _detourSetContent.Dispose(); _detourSetContent = null; }
            if (_detourSetRt != null) { _detourSetRt.Dispose(); _detourSetRt = null; }
            if (_detourCameraScroll != null) { _detourCameraScroll.Dispose(); _detourCameraScroll = null; }
            if (_detourKeyboardGetState != null) { _detourKeyboardGetState.Dispose(); _detourKeyboardGetState = null; }
            if (_detourMouseGetState != null) { _detourMouseGetState.Dispose(); _detourMouseGetState = null; }
            if (_detourBaseDir != null) { _detourBaseDir.Dispose(); _detourBaseDir = null; }
            _initialized = false;
            try { AppDomain.CurrentDomain.SetData(AppDomainBootstrapKey, null); } catch { }
            ModLogger.Info("UnderrailPerf shut down cleanly.");
        }
    }
}
