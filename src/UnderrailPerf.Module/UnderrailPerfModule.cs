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
using System.Runtime.InteropServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using UnderrailModFramework;
using UnderrailPerf.Core;

namespace UnderrailPerf.Module
{
    /// <summary>
    /// Life on Rails (UnderrailModFramework / UnderrailModLoader.exe) module adapter for UnderrailPerf.
    /// Drop this folder into UnderrailMods\Modules\UnderrailPerf\ and launch via UnderrailModLoader.exe
    /// (works in both standalone Life on Rails mode and BepInEx coexistence mode!).
    /// </summary>
    public sealed class UnderrailPerfModule : IUnderrailModule
    {
        public string Id { get { return "UnderrailPerf"; } }
        public string Name { get { return "UnderrailPerf (Performance, SM 3.0 Visuals, Modern Camera & UI Scaler)"; } }
        public string Version { get { return "1.2.0"; } }
        public string Author { get { return "alexhcx"; } }
        public string Description
        {
            get
            {
                return "HiDef SM 3.0 upgrade, unlocked FPS, 1ms frame pacer, GPU vertex buffers, Degrau 1-4 post-processing " +
                       "(Multi-Mode AA, Contact Shadows, Lamp Flicker), World/NVG/CCTV SM 3.0 shaders, 2x/4x HD textures, " +
                       "modern camera, draggable windows, and per-element GPU UI/Dialog/Tooltip scaling.";
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static ModContext _context;
        private static bool _preparedGame;
        private static bool _ownsBootstrap;

        public void Initialize(ModContext context)
        {
            if (context == null || context.GameApi == null || context.GameApi.GameAssembly == null)
                throw new InvalidOperationException("UnderrailPerfModule requires a valid ModContext with GameAssembly.");

            _context = context;
            _preparedGame = false;
            _ownsBootstrap = false;

            if (UnderrailPerfMod.IsAlreadyBootstrappedInProcess())
            {
                context.Logger.Info("UnderrailPerf already bootstrapped by another loader (e.g. BepInEx); skipping duplicate initialization.");
                return;
            }

            // 1. Enable Per-Monitor V2 DPI awareness BEFORE underrail.exe creates its WinForms/XNA window
            //    (prevents Windows DPI virtualization from trapping the mouse cursor on high-DPI displays).
            EnablePerMonitorDpiAwareness(context.Logger);

            // 2. Ensure native DLLs in GameDirectory (e.g. csfml-*.dll, OpenAL32.dll) resolve cleanly
            string gameDir = context.GameDirectory;
            string modDir = context.ModuleDirectory;

            context.Logger.Info("Bootstrapping UnderrailPerf.Core from module dir: " + modDir);
            if (!UnderrailPerfMod.Bootstrap(context.GameApi.GameAssembly, modDir, gameDir))
            {
                context.Logger.Info("UnderrailPerf already bootstrapped; skipping duplicate hooks.");
                return;
            }
            _ownsBootstrap = true;

            // 3. Patch Microsoft.Xna.Framework.Game.Run() via Harmony so PrepareGameInstance(game)
            //    runs AFTER new enu() creates GraphicsDeviceManager and BEFORE RunGame() creates D3D9!
            MethodInfo gameRun = typeof(Game).GetMethod("Run", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (gameRun != null && context.Harmony != null)
            {
                MethodInfo prefix = typeof(UnderrailPerfModule).GetMethod("OnGameRunPrefix", BindingFlags.NonPublic | BindingFlags.Static);
                context.Harmony.Patch(gameRun, prefix: new HarmonyMethod(prefix));
                context.Logger.Info("Patched Microsoft.Xna.Framework.Game.Run() for early HiDef GraphicsProfile setup.");
            }
            else
            {
                context.Logger.Warn("Could not locate Game.Run(); PrepareGameInstance will fall back to Hook_Initialize.");
            }
        }

        public void Unload()
        {
            if (_ownsBootstrap)
            {
                try
                {
                    if (_context != null && _context.Harmony != null)
                        _context.Harmony.UnpatchAll(_context.Harmony.Id);
                }
                catch { }

                try
                {
                    UnderrailPerfMod.Shutdown();
                }
                catch { }
            }

            _ownsBootstrap = false;
            _preparedGame = false;
            _context = null;
        }

        private static void OnGameRunPrefix(Game __instance)
        {
            if (_preparedGame || __instance == null) return;
            _preparedGame = true;
            try
            {
                UnderrailPerfMod.PrepareGameInstance(__instance);
            }
            catch (Exception ex)
            {
                if (_context != null && _context.Logger != null)
                    _context.Logger.Error("Error in PrepareGameInstance during Game.Run prefix.", ex);
            }
        }

        private static void EnablePerMonitorDpiAwareness(UnderrailModFramework.ModLogger logger)
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    logger.Info("Enabled Per-Monitor V2 DPI awareness for high-DPI mouse & backbuffer alignment.");
                    return;
                }
            }
            catch { }

            try
            {
                if (SetProcessDPIAware())
                    logger.Info("Enabled System DPI awareness fallback.");
            }
            catch { }
        }
    }
}
