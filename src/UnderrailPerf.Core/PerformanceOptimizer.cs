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
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Extra Performance & Micro-Stutter Elimination Engine:
    /// 1. Windows 1ms Multimedia Timer Resolution (timeBeginPeriod(1)) — fixes 15.6ms Sleep jitter.
    /// 2. SustainedLowLatency GC Mode — eliminates blocking stop-the-world Gen-2 GC pauses during gameplay,
    ///    with opportunistic cleanup only on zone transitions / loading screens.
    /// 3. Hybrid Sleep(1) + SpinWait High-Precision Frame Pacer — replaces XNA's choppy fixed-timestep
    ///    wait loop and prevents XNA's IsRunningSlowly multi-update spiral.
    /// 4. Zero-Stall 1-Bit RAM Alpha-Mask Cache hooking Texture2D.GetData&lt;Color&gt; (called by a7m.a @ 0x06000CE4
    ///    on mouse hover!) — eliminates full D3D9 GPU->CPU PCIe pipeline flushes when hovering doors/objects/NPCs
    ///    AND fixes 2x/3x HD texture hit-test coordinates!
    /// </summary>
    public static class PerformanceOptimizer
    {
        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private sealed class AlphaMaskEntry
        {
            public int Width;
            public int Height;
            public byte[] Bits; // 1 bit per pixel (opaque if alpha > 16)
        }

        private delegate void TexGetDataColorDelegate(Texture2D self, int level, Rectangle? rect, Color[] data, int startIndex, int elementCount);

        private static ModConfig _config;
        private static bool _timerActive;
        private static GCLatencyMode _prevGcMode;
        private static bool _gcTuned;

        // Precision Frame Pacer state
        private static long _nextFrameTick;
        private static double _ticksPerSecond = Stopwatch.Frequency;

        // Zone-transition opportunistic GC state
        private static bool _wasInPlayfield;
        private static long _lastIdleGcTick;

        // Zero-stall 1-bit RAM alpha-mask cache for Texture2D.GetData<Color>(1x1)
        private static readonly object MaskSync = new object();
        private static readonly Dictionary<Texture2D, AlphaMaskEntry> AlphaMasks = new Dictionary<Texture2D, AlphaMaskEntry>(128);
        private static NativeDetour _detourGetDataColor;
        private static TexGetDataColorDelegate _origGetDataColor;
        private static bool _insideMaskBuild;

        public static long PreventedGpuStalls { get; private set; }
        public static bool GetDataCacheActive { get { return _detourGetDataColor != null && _detourGetDataColor.IsInstalled; } }
        public static bool HighPrecisionTimerActive { get { return _timerActive; } }
        public static bool LowLatencyGcActive { get { return _gcTuned; } }
        public static int CachedAlphaMaskCount { get { lock (MaskSync) return AlphaMasks.Count; } }

        public static void Initialize(ModConfig config)
        {
            _config = config;
            if (config == null) return;

            ApplyTimerAndGcSettings();

            if (config.CacheTextureReadbacks)
                InstallGetDataColorHook();
        }

        public static void ApplyTimerAndGcSettings()
        {
            if (_config == null) return;

            // 1. Windows 1ms Timer Resolution
            try
            {
                if (_config.HighPrecisionTimer && !_timerActive)
                {
                    if (timeBeginPeriod(1) == 0)
                    {
                        _timerActive = true;
                        ModLogger.Info("PerformanceOptimizer: Enabled Windows 1ms timer resolution (timeBeginPeriod(1)).");
                    }
                }
                else if (!_config.HighPrecisionTimer && _timerActive)
                {
                    timeEndPeriod(1);
                    _timerActive = false;
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Could not set Windows timer resolution: " + ex.Message);
            }

            // 2. .NET Low-Latency GC Mode (SustainedLowLatency = 3 on .NET 4.5-4.8 CLR)
            try
            {
                if (_config.LowLatencyGc && !_gcTuned)
                {
                    _prevGcMode = GCSettings.LatencyMode;
                    GCLatencyMode sustained = (GCLatencyMode)3; // GCLatencyMode.SustainedLowLatency
                    try
                    {
                        GCSettings.LatencyMode = sustained;
                    }
                    catch
                    {
                        GCSettings.LatencyMode = GCLatencyMode.Interactive;
                    }
                    _gcTuned = true;
                    ModLogger.Info("PerformanceOptimizer: Set GCSettings.LatencyMode = " + GCSettings.LatencyMode + " (prev=" + _prevGcMode + ").");
                }
                else if (!_config.LowLatencyGc && _gcTuned)
                {
                    GCSettings.LatencyMode = _prevGcMode;
                    _gcTuned = false;
                }
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Could not configure GCSettings.LatencyMode: " + ex.Message);
            }
        }

        public static void ResetFramePacer()
        {
            _nextFrameTick = 0;
        }

        /// <summary>
        /// Hybrid Sleep(1) + SpinWait precision frame pacer.
        /// Keeps CPU cool while eliminating Windows 15.6ms Sleep jitter and XNA IsRunningSlowly hitches.
        /// </summary>
        public static void PaceFrame(int targetFps)
        {
            if (_config == null || !_config.EnablePreciseFramePacer || !_config.UnlockFps || _config.VSync || targetFps <= 0)
            {
                _nextFrameTick = 0;
                return;
            }

            long frameTicks = (long)(_ticksPerSecond / targetFps);
            long now = Stopwatch.GetTimestamp();

            if (_nextFrameTick == 0 || now - _nextFrameTick > frameTicks * 3)
            {
                _nextFrameTick = now + frameTicks;
                return;
            }

            long spinMargin = (long)(_ticksPerSecond * (_timerActive ? 0.0018 : 0.0040));
            while (true)
            {
                now = Stopwatch.GetTimestamp();
                long remaining = _nextFrameTick - now;
                if (remaining <= 0) break;

                if (remaining > spinMargin)
                    Thread.Sleep(1);
                else
                    Thread.SpinWait(24);
            }

            _nextFrameTick += frameTicks;
        }

        /// <summary>
        /// Triggers a clean opportunistic GC only when leaving gameplay (loading screen / main menu)
        /// and periodically prunes disposed Texture2D entries from the alpha-mask cache.
        /// </summary>
        public static void OnFrameCheckTransitions(bool inPlayfield)
        {
            if (_wasInPlayfield && !inPlayfield)
            {
                PruneDisposedMasks();
                if (_config != null && _config.LowLatencyGc)
                {
                    long now = Stopwatch.GetTimestamp();
                    if ((now - _lastIdleGcTick) > (long)(_ticksPerSecond * 15.0))
                    {
                        _lastIdleGcTick = now;
                        try { GC.Collect(2, GCCollectionMode.Optimized); } catch { }
                    }
                }
            }
            _wasInPlayfield = inPlayfield;
        }

        public static void RegisterAlphaMask(Texture2D tex, byte[] bits, int width, int height)
        {
            if (tex == null || bits == null || width <= 0 || height <= 0) return;
            lock (MaskSync)
            {
                AlphaMasks[tex] = new AlphaMaskEntry { Width = width, Height = height, Bits = bits };
            }
        }

        private static void PruneDisposedMasks()
        {
            lock (MaskSync)
            {
                if (AlphaMasks.Count == 0) return;
                List<Texture2D> dead = null;
                foreach (var kv in AlphaMasks)
                {
                    if (kv.Key == null || kv.Key.IsDisposed)
                    {
                        if (dead == null) dead = new List<Texture2D>();
                        dead.Add(kv.Key);
                    }
                }
                if (dead != null)
                {
                    for (int i = 0; i < dead.Count; i++)
                        AlphaMasks.Remove(dead[i]);
                }
            }
        }

        private static void InstallGetDataColorHook()
        {
            try
            {
                // Find Texture2D.GetData<T>(int level, Rectangle? rect, T[] data, int startIndex, int elementCount)
                MethodInfo openGetData = null;
                foreach (MethodInfo mi in typeof(Texture2D).GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (mi.Name == "GetData" && mi.IsGenericMethodDefinition && mi.GetParameters().Length == 5)
                    {
                        openGetData = mi;
                        break;
                    }
                }
                if (openGetData == null) return;

                MethodInfo closedGetData = openGetData.MakeGenericMethod(typeof(Color));
                Type[] pTypes = { typeof(Texture2D), typeof(int), typeof(Rectangle?), typeof(Color[]), typeof(int), typeof(int) };
                var dm = new DynamicMethod("orig_TexGetDataColor", typeof(void), pTypes, typeof(Texture2D), true);
                ILGenerator il = dm.GetILGenerator();
                for (int i = 0; i < 6; i++) il.Emit(OpCodes.Ldarg, i);
                il.Emit(OpCodes.Call, closedGetData);
                il.Emit(OpCodes.Ret);
                _origGetDataColor = (TexGetDataColorDelegate)dm.CreateDelegate(typeof(TexGetDataColorDelegate));

                MethodInfo hook = typeof(PerformanceOptimizer).GetMethod("Hook_TexGetDataColor", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo tramp = typeof(PerformanceOptimizer).GetMethod("Tramp_TexGetDataColor", BindingFlags.NonPublic | BindingFlags.Static);
                _detourGetDataColor = NativeDetour.CreateWithTrampoline(closedGetData, hook, tramp, "Texture2D.GetData<Color>");
                ModLogger.Info("Hooked Texture2D.GetData<Color> (1-bit RAM alpha-mask cache eliminates mouse-hover GPU stalls, Trampoline=" + _detourGetDataColor.HasTrampoline + ").");
            }
            catch (Exception ex)
            {
                ModLogger.Warn("Could not hook Texture2D.GetData<Color>: " + ex.Message);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_TexGetDataColor(Texture2D self, int level, Rectangle? rect, Color[] data, int startIndex, int elementCount)
        {
            // Patched at runtime to jump to the executable x86 trampoline
            if (self == null && level == -999999 && startIndex == -999999 && elementCount == -999999)
                throw new InvalidOperationException("Trampoline not initialized");
        }

        private static void CallOrigGetDataColor(Texture2D self, int level, Rectangle? rect, Color[] data, int startIndex, int elementCount)
        {
            if (_detourGetDataColor != null && _detourGetDataColor.HasTrampoline)
            {
                Tramp_TexGetDataColor(self, level, rect, data, startIndex, elementCount);
                return;
            }
            _detourGetDataColor.Suspend();
            try
            {
                _origGetDataColor(self, level, rect, data, startIndex, elementCount);
            }
            finally
            {
                _detourGetDataColor.Resume();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_TexGetDataColor(Texture2D self, int level, Rectangle? rect, Color[] data, int startIndex, int elementCount)
        {
            // Intercept Underrail's 1x1 pixel mouse-hover hit-tests (a7m.a @ 0x06000CE4) on static Texture2Ds!
            // Never intercept RenderTarget2D (dynamic characters) or full-texture reads.
            if (!_insideMaskBuild && _config != null && _config.CacheTextureReadbacks &&
                level == 0 && elementCount == 1 && rect.HasValue &&
                rect.Value.Width == 1 && rect.Value.Height == 1 &&
                self != null && !self.IsDisposed && !(self is RenderTarget2D) &&
                self.Format == SurfaceFormat.Color &&
                data != null && startIndex >= 0 && startIndex < data.Length)
            {
                AlphaMaskEntry mask = GetOrBuildAlphaMask(self);
                if (mask != null)
                {
                    int px = rect.Value.X;
                    int py = rect.Value.Y;

                    // Automatically map 1x logical hit-test coordinates onto 2x/3x/4x HD texture masks!
                    int origW, origH;
                    if (HdTextureRegistry.HasScaledTextures && HdTextureRegistry.TryGetLogicalSize(self, out origW, out origH))
                    {
                        px = (int)Math.Round(px * ((float)mask.Width / origW));
                        py = (int)Math.Round(py * ((float)mask.Height / origH));
                    }

                    bool opaque = false;
                    if (px >= 0 && py >= 0 && px < mask.Width && py < mask.Height)
                    {
                        int idx = py * mask.Width + px;
                        opaque = (mask.Bits[idx >> 3] & (1 << (idx & 7))) != 0;
                    }
                    data[startIndex] = opaque ? Color.White : Color.Transparent;
                    PreventedGpuStalls++;
                    return;
                }
            }

            CallOrigGetDataColor(self, level, rect, data, startIndex, elementCount);
        }

        private static AlphaMaskEntry GetOrBuildAlphaMask(Texture2D tex)
        {
            AlphaMaskEntry entry;
            lock (MaskSync)
            {
                if (AlphaMasks.TryGetValue(tex, out entry))
                    return entry;
            }

            int w = tex.Width;
            int h = tex.Height;
            int total = w * h;
            if (total <= 0 || total > 16777216) return null; // Cap at 4096x4096

            try
            {
                _insideMaskBuild = true;
                Color[] pixels = new Color[total];
                CallOrigGetDataColor(tex, 0, null, pixels, 0, total);

                byte[] bits = new byte[(total + 7) >> 3];
                for (int i = 0; i < total; i++)
                {
                    if (pixels[i].A > 16)
                        bits[i >> 3] |= (byte)(1 << (i & 7));
                }

                entry = new AlphaMaskEntry { Width = w, Height = h, Bits = bits };
                lock (MaskSync)
                {
                    if (AlphaMasks.Count > 256) PruneDisposedMasks();
                    AlphaMasks[tex] = entry;
                }
                return entry;
            }
            catch
            {
                return null;
            }
            finally
            {
                _insideMaskBuild = false;
            }
        }

        public static void Shutdown()
        {
            if (_detourGetDataColor != null)
            {
                try { _detourGetDataColor.Dispose(); } catch { }
                _detourGetDataColor = null;
            }
            lock (MaskSync) AlphaMasks.Clear();

            if (_gcTuned)
            {
                try { GCSettings.LatencyMode = _prevGcMode; } catch { }
                _gcTuned = false;
            }
            if (_timerActive)
            {
                try { timeEndPeriod(1); } catch { }
                _timerActive = false;
            }
        }
    }
}
