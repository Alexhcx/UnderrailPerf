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
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Logging;
using BepInEx.NET.Common;
using HarmonyLib;
using Microsoft.Xna.Framework;
using UnderrailPerf.Core;

namespace UnderrailPerf.BepInExPlugin
{
    /// <summary>
    /// Native BepInEx 6 (.NET Framework x86) plugin adapter for UnderrailPerf.
    /// Fully compatible with White Grey's Flippy Switchy Underrail Plugin (and Softcore)
    /// when launched via BepInEx.NET.Framework.Launcher.exe, and safe to coexist with Life on Rails.
    ///
    /// Install into: <Underrail>\BepInEx\plugins\UnderrailPerf\
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class UnderrailPerfBepInExPlugin : BasePlugin
    {
        public const string PluginGuid = "alexhcx.underrailperf";
        public const string PluginName = "UnderrailPerf";
        public const string PluginVersion = "1.2.0";

        private const string AppDomainBootstrapKey = "UnderrailPerf.Bootstrapped";

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static ManualLogSource _log;
        private static Harmony _harmony;
        private static string _pluginDir;
        private static bool _preparedGame;
        private static bool _ownsBootstrap;
        private static bool _resolverInstalled;

        public override void Load()
        {
            _log = Log;
            _preparedGame = false;
            _ownsBootstrap = false;
            _pluginDir = Path.GetDirectoryName(typeof(UnderrailPerfBepInExPlugin).Assembly.Location);

            if (AppDomain.CurrentDomain.GetData(AppDomainBootstrapKey) != null)
            {
                _log.LogInfo("UnderrailPerf already bootstrapped by another loader (e.g. Life on Rails); skipping duplicate init.");
                return;
            }

            // Ensure UnderrailPerf.Core.dll is resolved from BepInEx\plugins\UnderrailPerf\ BEFORE JITting BootstrapCore!
            if (!_resolverInstalled)
            {
                _resolverInstalled = true;
                AppDomain.CurrentDomain.AssemblyResolve += OnResolvePluginDependency;
            }

            EnablePerMonitorDpiAwareness();

            string gameDir = ResolveGameDirectory();
            Assembly underrailAsm = ResolveUnderrailAssembly(gameDir);
            if (underrailAsm == null)
            {
                _log.LogError("Could not locate underrail.exe assembly in AppDomain or GameRootPath (" + gameDir + "). UnderrailPerf disabled.");
                return;
            }

            BootstrapCore(underrailAsm, _pluginDir, gameDir);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void BootstrapCore(Assembly underrailAsm, string modDir, string gameDir)
        {
            if (UnderrailPerfMod.IsAlreadyBootstrappedInProcess())
            {
                _log.LogInfo("UnderrailPerf already bootstrapped; skipping duplicate hooks.");
                return;
            }

            _log.LogInfo("Bootstrapping UnderrailPerf v" + PluginVersion + " (BepInEx 6) from: " + modDir);
            if (!UnderrailPerfMod.Bootstrap(underrailAsm, modDir, gameDir))
            {
                _log.LogInfo("UnderrailPerf already bootstrapped; skipping duplicate hooks.");
                return;
            }
            _ownsBootstrap = true;

            // Patch Microsoft.Xna.Framework.Game.Run() via Harmony so PrepareGameInstance(game)
            // runs AFTER new enu() constructs GraphicsDeviceManager and BEFORE RunGame() creates D3D9!
            MethodInfo gameRun = typeof(Game).GetMethod("Run", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (gameRun != null)
            {
                _harmony = new Harmony(PluginGuid);
                MethodInfo prefix = typeof(UnderrailPerfBepInExPlugin).GetMethod("OnGameRunPrefix", BindingFlags.NonPublic | BindingFlags.Static);
                _harmony.Patch(gameRun, prefix: new HarmonyMethod(prefix));
                _log.LogInfo("Patched Microsoft.Xna.Framework.Game.Run() for early HiDef GraphicsProfile setup.");
            }
            else
            {
                _log.LogWarning("Could not locate Game.Run(); PrepareGameInstance will fall back to Hook_Initialize.");
            }

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }

        public override bool Unload()
        {
            ShutdownCore();
            return base.Unload();
        }

        private static void OnProcessExit(object sender, EventArgs e)
        {
            ShutdownCore();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ShutdownCore()
        {
            if (!_ownsBootstrap) return;
            _ownsBootstrap = false;

            try { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; } catch { }
            try { if (_harmony != null) { _harmony.UnpatchSelf(); _harmony = null; } } catch { }
            try { UnderrailPerfMod.Shutdown(); } catch { }
            _preparedGame = false;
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
                if (_log != null)
                    _log.LogError("Error in PrepareGameInstance during Game.Run prefix: " + ex);
            }
        }

        private static Assembly OnResolvePluginDependency(object sender, ResolveEventArgs args)
        {
            try
            {
                if (string.IsNullOrEmpty(_pluginDir)) return null;
                string simpleName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(simpleName)) return null;
                string candidate = Path.Combine(_pluginDir, simpleName + ".dll");
                if (File.Exists(candidate))
                    return Assembly.LoadFrom(candidate);
            }
            catch { }
            return null;
        }

        private static string ResolveGameDirectory()
        {
            try
            {
                if (!string.IsNullOrEmpty(Paths.GameRootPath) && Directory.Exists(Paths.GameRootPath))
                    return Paths.GameRootPath;
            }
            catch { }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrEmpty(baseDir) && File.Exists(Path.Combine(baseDir, "underrail.exe")))
                return baseDir;

            return Directory.GetCurrentDirectory();
        }

        private static Assembly ResolveUnderrailAssembly(string gameDir)
        {
            // 1. Check already-loaded assemblies in current AppDomain (BepInEx preloader loads underrail.exe first)
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                try
                {
                    Assembly a = loaded[i];
                    string name = a.GetName().Name;
                    if (string.Equals(name, "underrail", StringComparison.OrdinalIgnoreCase))
                        return a;
                }
                catch { }
            }

            // 2. Fallback: load underrail.exe explicitly from GameRootPath
            if (!string.IsNullOrEmpty(gameDir))
            {
                string exePath = Path.Combine(gameDir, "underrail.exe");
                if (File.Exists(exePath))
                    return Assembly.LoadFrom(exePath);
            }

            return null;
        }

        private static void EnablePerMonitorDpiAwareness()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    if (_log != null) _log.LogInfo("Enabled Per-Monitor V2 DPI awareness for high-DPI mouse & backbuffer alignment.");
                    return;
                }
            }
            catch { }

            try
            {
                if (SetProcessDPIAware() && _log != null)
                    _log.LogInfo("Enabled System DPI awareness fallback.");
            }
            catch { }
        }
    }
}
