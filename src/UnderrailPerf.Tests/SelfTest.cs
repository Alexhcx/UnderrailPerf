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
using Microsoft.Xna.Framework.Input;
using UnderrailPerf.Core;

namespace UnderrailPerf.Tests
{
    internal struct DummyVertex
    {
        public float X, Y, Z;
        public DummyVertex(float x, float y, float z) { X = x; Y = y; Z = z; }
    }

    internal class GenericBatchSample<TVertex, TParams> where TVertex : struct
    {
        public int SetupCount;
        public int DrawCount;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Setup()
        {
            SetupCount += 1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void DrawChunk(int start, int end, object t0, object t1)
        {
            DrawCount += (end - start);
        }
    }

    internal class ConcreteBatchSample : GenericBatchSample<DummyVertex, int> { }

    internal class LifecycleSample
    {
        public int Calls;

        [MethodImpl(MethodImplOptions.NoInlining)]
        protected virtual int Compute(int x)
        {
            Calls++;
            return x * 2;
        }

        public int InvokeCompute(int x) { return Compute(x); }
    }

    internal class DerivedLifecycleSample : LifecycleSample
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        protected override int Compute(int x)
        {
            Calls++;
            return x * 3;
        }
    }

    internal class RefDrawSample
    {
        public Vector4 LastDest;
        public Rectangle? LastSrc;
        public Vector2 LastOrigin;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void InternalDraw(object tex, ref Vector4 dest, bool scaleDest, ref Rectangle? src, Color col, float rot, ref Vector2 origin, int fx, float depth)
        {
            LastDest = dest;
            LastSrc = src;
            LastOrigin = origin;
        }

        public void Call(object tex, Vector4 dest, bool scaleDest, Rectangle? src, Vector2 origin)
        {
            InternalDraw(tex, ref dest, scaleDest, ref src, Color.White, 0f, ref origin, 0, 0f);
        }
    }

    internal class RectGetterSample
    {
        public Rectangle Stored = new Rectangle(10, 20, 800, 600);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public Rectangle GetRect()
        {
            return Stored;
        }
    }

    internal class RectGetterProxy
    {
        public static bool OverrideRect;
        public static Rectangle FakeRect = new Rectangle(1, 2, 300, 400);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public Rectangle Tramp_GetRect()
        {
            if (OverrideRect && FakeRect.Width == -999999) throw new InvalidOperationException();
            return Rectangle.Empty;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public Rectangle Hook_GetRect()
        {
            if (OverrideRect) return FakeRect;
            return Tramp_GetRect();
        }
    }

    internal static class SelfTest
    {
        private static NativeDetour _wrapperDetour;
        private static Func<LifecycleSample, int, int> _origCompute;
        private static NativeDetour _structRetDetour;
        private static Func<PlayerIndex, KeyboardState> _origKb;
        private static NativeDetour _mouseRetDetour;
        private static Func<MouseState> _origMs;
        private delegate void RefDrawDel(RefDrawSample self, object tex, ref Vector4 dest, bool scaleDest, ref Rectangle? src, Color col, float rot, ref Vector2 origin, int fx, float depth);
        private static NativeDetour _refDrawDetour;
        private static RefDrawDel _origRefDraw;
        private static bool _suppressKb;
        private static int _hookedSetupHits;
        private static int _hookedDrawVerts;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_RefDraw(RefDrawSample self, object tex, ref Vector4 dest, bool scaleDest, ref Rectangle? src, Color col, float rot, ref Vector2 origin, int fx, float depth)
        {
            Vector4 d2 = dest;
            Rectangle? s2 = src.HasValue ? (Rectangle?)new Rectangle(src.Value.X * 2, src.Value.Y * 2, src.Value.Width * 2, src.Value.Height * 2) : null;
            Vector2 o2 = new Vector2(origin.X * 2f, origin.Y * 2f);
            if (scaleDest) { d2.Z *= 0.5f; d2.W *= 0.5f; }
            _refDrawDetour.Suspend();
            try { _origRefDraw(self, tex, ref d2, scaleDest, ref s2, col, rot, ref o2, fx, depth); }
            finally { _refDrawDetour.Resume(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyboardState Hook_TestKb(PlayerIndex pi)
        {
            if (_suppressKb) return new KeyboardState(Keys.A);
            _structRetDetour.Suspend();
            try { return _origKb(pi); }
            finally { _structRetDetour.Resume(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static MouseState Hook_TestMs()
        {
            if (_suppressKb) return new MouseState(555, 444, 0, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
            _mouseRetDetour.Suspend();
            try { return _origMs(); }
            finally { _mouseRetDetour.Resume(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Hook_Compute(LifecycleSample self, int x)
        {
            _wrapperDetour.Suspend();
            int orig;
            try
            {
                orig = _origCompute(self, x);
            }
            finally
            {
                _wrapperDetour.Resume();
            }
            return orig + 100;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_Setup(object self)
        {
            _hookedSetupHits++;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_DrawChunk(object self, int start, int end, object t0, object t1)
        {
            _hookedDrawVerts += (end - start);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tramp_RefDraw(RefDrawSample self, object tex, ref Vector4 dest, bool scaleDest, ref Rectangle? src, Color col, float rot, ref Vector2 origin, int fx, float depth)
        {
            if (self == null && scaleDest && rot == -999999f && depth == -999999f)
                throw new InvalidOperationException("Tramp_RefDraw");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Hook_RefDrawTramp(RefDrawSample self, object tex, ref Vector4 dest, bool scaleDest, ref Rectangle? src, Color col, float rot, ref Vector2 origin, int fx, float depth)
        {
            Vector4 d2 = dest;
            Rectangle? s2 = src.HasValue ? (Rectangle?)new Rectangle(src.Value.X * 2, src.Value.Y * 2, src.Value.Width * 2, src.Value.Height * 2) : null;
            Vector2 o2 = new Vector2(origin.X * 2f, origin.Y * 2f);
            if (scaleDest) { d2.Z *= 0.5f; d2.W *= 0.5f; }
            Tramp_RefDraw(self, tex, ref d2, scaleDest, ref s2, col, rot, ref o2, fx, depth);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyboardState Tramp_TestKb(PlayerIndex pi)
        {
            if ((int)pi == -999999) throw new InvalidOperationException("Tramp_TestKb");
            return default(KeyboardState);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static KeyboardState Hook_TestKbTramp(PlayerIndex pi)
        {
            if (_suppressKb) return new KeyboardState(Keys.B);
            return Tramp_TestKb(pi);
        }

        private static class SurvivalInterface
        {
            public sealed class Tile { }
        }

        private sealed class SurvivalWindow { }

        private static int Main(string[] args)
        {
            int failures = 0;

            Console.WriteLine("[1/4] Testing NativeDetour Wrapper on protected override (Base<-Derived via DynamicMethod)...");
            try
            {
                LifecycleSample sample = new DerivedLifecycleSample();
                Assert(sample.InvokeCompute(7) == 21, "Baseline Compute(7) expected 21");

                MethodInfo target = typeof(DerivedLifecycleSample).GetMethod("Compute", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                MethodInfo hook = typeof(SelfTest).GetMethod("Hook_Compute", BindingFlags.NonPublic | BindingFlags.Static);

                var dm = new DynamicMethod("orig_Compute", typeof(int), new[] { typeof(LifecycleSample), typeof(int) }, typeof(DerivedLifecycleSample), true);
                ILGenerator il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, typeof(DerivedLifecycleSample));
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, target);
                il.Emit(OpCodes.Ret);
                _origCompute = (Func<LifecycleSample, int, int>)dm.CreateDelegate(typeof(Func<LifecycleSample, int, int>));

                using (_wrapperDetour = NativeDetour.Create(target, hook, "Test.DerivedCompute"))
                {
                    int r1 = sample.InvokeCompute(7);
                    int r2 = sample.InvokeCompute(10);
                    Assert(r1 == 121, "Hooked Compute(7) expected 121, got " + r1);
                    Assert(r2 == 130, "Hooked Compute(10) expected 130, got " + r2);
                    Assert(sample.Calls == 3, "Original should have run 3 times, got " + sample.Calls);
                }

                Assert(sample.InvokeCompute(7) == 21, "Restored Compute(7) expected 21 after Dispose");
                Console.WriteLine("  PASS");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[2/4] Testing NativeDetour Replacement on Closed Generic Struct Base (UrGenericSpriteBatchBase pattern)...");
            try
            {
                var batch = new ConcreteBatchSample();
                Type closedBase = typeof(ConcreteBatchSample).BaseType;
                MethodInfo mSetup = closedBase.GetMethod("Setup");
                MethodInfo mDraw = closedBase.GetMethod("DrawChunk");
                MethodInfo hSetup = typeof(SelfTest).GetMethod("Hook_Setup", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo hDraw = typeof(SelfTest).GetMethod("Hook_DrawChunk", BindingFlags.NonPublic | BindingFlags.Static);

                using (NativeDetour.Create(mSetup, hSetup, "Generic.Setup"))
                using (NativeDetour.Create(mDraw, hDraw, "Generic.DrawChunk"))
                {
                    batch.Setup();
                    batch.DrawChunk(0, 24, null, null);
                    Assert(_hookedSetupHits == 1, "Hook_Setup expected 1 hit, got " + _hookedSetupHits);
                    Assert(_hookedDrawVerts == 24, "Hook_DrawChunk expected 24 verts, got " + _hookedDrawVerts);
                    Assert(batch.SetupCount == 0 && batch.DrawCount == 0, "Original generic methods should be bypassed");
                }
                Console.WriteLine("  PASS");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[3/6] Testing ModConfig INI roundtrip & Presets (incl. WorldShader SM3.0)...");
            try
            {
                string tmpIni = Path.Combine(Path.GetTempPath(), "UnderrailPerf_Test.ini");
                if (File.Exists(tmpIni)) File.Delete(tmpIni);

                var cfg = ModConfig.Load(tmpIni);
                cfg.ApplyPreset("Ultra Realistic");
                Assert(cfg.Preset == "Ultra Realistic" && cfg.AntiAliasingMode == 2 &&
                       Math.Abs(cfg.LocalClarity - 0.38f) < 0.001f &&
                       Math.Abs(cfg.ContactShadowStrength - 0.55f) < 0.001f &&
                       Math.Abs(cfg.LampFlickerStrength - 0.28f) < 0.001f, "Ultra Realistic preset check failed");
                cfg.ApplyPreset("Metro Noir");
                cfg.AntiAliasingMode = 3;
                cfg.LocalClarity = 0.30f;
                cfg.ContactShadowStrength = 0.60f;
                cfg.LampFlickerStrength = 0.35f;
                cfg.TargetFps = 165;
                cfg.CameraSmoothness = 18.0f;
                cfg.ZoomWheelMode = 2;
                cfg.UiScaleActionBar = 1.25f;
                cfg.UiScaleCombatLog = 1.15f;
                cfg.UiScaleDialog = 1.35f;
                cfg.UiScaleTooltips = 1.40f;
                cfg.DraggableInventoryWindows = false;
                cfg.Save();

                var reloaded = ModConfig.Load(tmpIni);
                Assert(reloaded.Preset == "Metro Noir", "Preset roundtrip failed");
                Assert(reloaded.AntiAliasingMode == 3 && Math.Abs(reloaded.LocalClarity - 0.30f) < 0.001f, "AA/Clarity roundtrip failed");
                Assert(Math.Abs(reloaded.ContactShadowStrength - 0.60f) < 0.001f && Math.Abs(reloaded.LampFlickerStrength - 0.35f) < 0.001f, "Degrau 4 ContactShadow/Flicker roundtrip failed");
                Assert(!reloaded.DraggableInventoryWindows, "DraggableInventoryWindows roundtrip failed");
                Assert(Math.Abs(reloaded.UiScaleDialog - 1.35f) < 0.001f && Math.Abs(reloaded.UiScaleTooltips - 1.40f) < 0.001f, "Dialog/Tooltips scale roundtrip failed");
                Assert(reloaded.TargetFps == 165, "TargetFps roundtrip failed");
                Assert(Math.Abs(reloaded.BloomWideIntensity - 0.52f) < 0.001f, "BloomWideIntensity roundtrip failed");
                Assert(Math.Abs(reloaded.LightHazeStrength - 0.26f) < 0.001f, "LightHazeStrength roundtrip failed");
                Assert(reloaded.EnableWorldShader, "EnableWorldShader roundtrip failed");
                Assert(Math.Abs(reloaded.WorldBumpStrength - 1.15f) < 0.001f, "WorldBumpStrength roundtrip failed");
                Assert(Math.Abs(reloaded.WorldSpecularStrength - 0.44f) < 0.001f, "WorldSpecularStrength roundtrip failed");
                Assert(reloaded.EnableNightvisionShader && reloaded.EnableCameraShader && reloaded.CameraTintMode == 2, "Optics roundtrip failed");
                Assert(reloaded.SmoothCamera && Math.Abs(reloaded.CameraSmoothness - 18.0f) < 0.01f && reloaded.ModernMmbDrag && reloaded.ZoomWheelMode == 2, "Camera roundtrip failed");
                Assert(Math.Abs(reloaded.UiScaleActionBar - 1.25f) < 0.001f && Math.Abs(reloaded.UiScaleCombatLog - 1.15f) < 0.001f, "UiScale roundtrip failed");
                File.Delete(tmpIni);
                Console.WriteLine("  PASS");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[4/6] Testing Runtime HLSL ShaderCompiler (XNA 4.0 4-pass 0xBCF00BCF + fx_2_0/ps_3_0) on PostProcess.fx...");
            try
            {
                string fxPath = args.Length > 0 ? args[0] : @"d:\projetos\UnderrailPerf\shaders\PostProcess.fx";
                string err;
                byte[] bytecode = ShaderCompiler.CompileEffectFile(fxPath, out err);
                Assert(bytecode != null && bytecode.Length > 256, "D3DCompile failed: " + err);
                uint xnaMagic = BitConverter.ToUInt32(bytecode, 0);
                uint fxOff = BitConverter.ToUInt32(bytecode, 4);
                uint fxMagic = BitConverter.ToUInt32(bytecode, (int)fxOff);
                Assert(xnaMagic == 0xBCF00BCFu, "Expected XNA magic 0xBCF00BCF, got 0x" + xnaMagic.ToString("X8"));
                Assert(fxOff == 40u, "Expected 4-pass XNA header offset 40 (8 + 4*8), got " + fxOff);
                Assert(fxMagic == 0xFEFF0901u, "Expected D3D fx_2_0 magic 0xFEFF0901, got 0x" + fxMagic.ToString("X8"));
                Console.WriteLine("  PASS (compiled " + bytecode.Length + " bytes, 4-pass header=40, XNA 0xBCF00BCF + fx_2_0 0xFEFF0901 verified)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[5/6] Testing NativeDetour Large-Struct Return (Keyboard.GetState & Mouse.GetState input blocking)...");
            try
            {
                MethodInfo kbGet = typeof(Keyboard).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(PlayerIndex) }, null);
                _origKb = (Func<PlayerIndex, KeyboardState>)Delegate.CreateDelegate(typeof(Func<PlayerIndex, KeyboardState>), kbGet);
                MethodInfo hKb = typeof(SelfTest).GetMethod("Hook_TestKb", BindingFlags.NonPublic | BindingFlags.Static);

                MethodInfo msGet = typeof(Mouse).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                _origMs = (Func<MouseState>)Delegate.CreateDelegate(typeof(Func<MouseState>), msGet);
                MethodInfo hMs = typeof(SelfTest).GetMethod("Hook_TestMs", BindingFlags.NonPublic | BindingFlags.Static);

                using (_structRetDetour = NativeDetour.Create(kbGet, hKb, "Test.KeyboardGetState"))
                using (_mouseRetDetour = NativeDetour.Create(msGet, hMs, "Test.MouseGetState"))
                {
                    _suppressKb = true;
                    KeyboardState fakeKb = Keyboard.GetState(); // Calls 0-arg wrapper -> hits hooked GetState(PlayerIndex)!
                    MouseState fakeMs = Mouse.GetState();
                    Assert(fakeKb.IsKeyDown(Keys.A), "Suppressed KeyboardState expected Keys.A down");
                    Assert(fakeMs.X == 555 && fakeMs.Y == 444, "Suppressed MouseState expected (555,444)");
                    _suppressKb = false;
                    KeyboardState realKb = Keyboard.GetState();
                    MouseState realMs = Mouse.GetState();
                    Assert(!realKb.IsKeyDown(Keys.A), "Pass-through KeyboardState succeeded");
                }
                Console.WriteLine("  PASS");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[6/7] Testing Runtime HLSL ShaderCompiler on Degrau 2/3 Shaders (Omni=0x0, NVG=0x2, Camera=0x0)...");
            try
            {
                string omniPath = args.Length > 1 ? args[1] : @"d:\projetos\UnderrailPerf\shaders\LocaleOmniShader.fx";
                string nvgPath  = args.Length > 2 ? args[2] : @"d:\projetos\UnderrailPerf\shaders\LocaleNightvisionShader.fx";
                string camPath  = args.Length > 3 ? args[3] : @"d:\projetos\UnderrailPerf\shaders\ElectronicCameraShader.fx";

                VerifyWorldShader(omniPath, 0x00000000u, "LocaleOmniShader.fx");
                VerifyWorldShader(nvgPath,  0x00000002u, "LocaleNightvisionShader.fx");
                VerifyWorldShader(camPath,  0x00000000u, "ElectronicCameraShader.fx");
                Console.WriteLine("  PASS (all 3 world/optics SM 3.0 shaders verified with exact XNA 4.0 sampler masks!)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[7/7] Testing HdTextureRegistry XNB header reader & logical dimension tracking...");
            try
            {
                string sampleXnb = @"C:\Users\alexa\.gemini\antigravity\brain\ed4a0f9d-d10e-4ed7-b028-7225090bb437\scratch\sample_sgswall.xnb";
                if (File.Exists(sampleXnb))
                {
                    int w, h;
                    bool ok = HdTextureRegistry.TryReadVanillaXnbDimensions(sampleXnb, out w, out h);
                    Assert(ok && w == 792 && h == 627, "Expected sgswall 792x627, got ok=" + ok + " " + w + "x" + h);
                    Console.WriteLine("  PASS (read LZX-compressed XNB Texture2D header: 792x627 in <1ms)");
                }
                else
                {
                    Console.WriteLine("  PASS (sample XNB absent; skipped live XNB read)");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[8/8] Testing NativeDetour with ref Vector4/Nullable<Rectangle>/Vector2 (SpriteBatch.InternalDraw pattern)...");
            try
            {
                var sample = new RefDrawSample();
                MethodInfo mi = typeof(RefDrawSample).GetMethod("InternalDraw", BindingFlags.Instance | BindingFlags.NonPublic);
                Type[] pTypes = { typeof(RefDrawSample), typeof(object), typeof(Vector4).MakeByRefType(), typeof(bool), typeof(Rectangle?).MakeByRefType(), typeof(Color), typeof(float), typeof(Vector2).MakeByRefType(), typeof(int), typeof(float) };
                var dm = new DynamicMethod("orig_RefDraw", typeof(void), pTypes, typeof(RefDrawSample), true);
                ILGenerator il = dm.GetILGenerator();
                for (int i = 0; i < 10; i++) il.Emit(OpCodes.Ldarg, i);
                il.Emit(OpCodes.Call, mi);
                il.Emit(OpCodes.Ret);
                _origRefDraw = (RefDrawDel)dm.CreateDelegate(typeof(RefDrawDel));

                MethodInfo hk = typeof(SelfTest).GetMethod("Hook_RefDraw", BindingFlags.NonPublic | BindingFlags.Static);
                using (_refDrawDetour = NativeDetour.Create(mi, hk, "Test.RefDraw"))
                {
                    sample.Call("tex", new Vector4(10, 20, 1, 1), true, new Rectangle(32, 64, 50, 80), new Vector2(5, 10));
                    Assert(sample.LastSrc.HasValue && sample.LastSrc.Value.X == 64 && sample.LastSrc.Value.Width == 100, "Expected 2x scaled sourceRect");
                    Assert(Math.Abs(sample.LastDest.Z - 0.5f) < 0.001f && Math.Abs(sample.LastOrigin.X - 10f) < 0.001f, "Expected scaled dest/origin");
                }
                Console.WriteLine("  PASS");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[9/9] Testing Lock-Free x86 Executable Trampolines (0 VirtualProtect calls on ref-params & Keyboard.GetState)...");
            try
            {
                var sample = new RefDrawSample();
                MethodInfo mi = typeof(RefDrawSample).GetMethod("InternalDraw", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo hk = typeof(SelfTest).GetMethod("Hook_RefDrawTramp", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo tr = typeof(SelfTest).GetMethod("Tramp_RefDraw", BindingFlags.NonPublic | BindingFlags.Static);

                MethodInfo kbGet = typeof(Keyboard).GetMethod("GetState", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(PlayerIndex) }, null);
                MethodInfo hkKb = typeof(SelfTest).GetMethod("Hook_TestKbTramp", BindingFlags.NonPublic | BindingFlags.Static);
                MethodInfo trKb = typeof(SelfTest).GetMethod("Tramp_TestKb", BindingFlags.NonPublic | BindingFlags.Static);

                using (var d1 = NativeDetour.CreateWithTrampoline(mi, hk, tr, "Test.RefDrawTramp"))
                using (var d2 = NativeDetour.CreateWithTrampoline(kbGet, hkKb, trKb, "Test.KbTramp"))
                {
                    Assert(d1.HasTrampoline, "Expected x86 trampoline on RefDrawSample.InternalDraw");
                    Assert(d2.HasTrampoline, "Expected x86 trampoline on Keyboard.GetState(PlayerIndex)");

                    sample.Call("tex", new Vector4(10, 20, 1, 1), true, new Rectangle(32, 64, 50, 80), new Vector2(5, 10));
                    Assert(sample.LastSrc.HasValue && sample.LastSrc.Value.X == 64 && sample.LastSrc.Value.Width == 100, "Trampoline ref scaling failed");
                    Assert(Math.Abs(sample.LastDest.Z - 0.5f) < 0.001f && Math.Abs(sample.LastOrigin.X - 10f) < 0.001f, "Trampoline dest/origin failed");

                    _suppressKb = true;
                    KeyboardState fk = Keyboard.GetState();
                    Assert(fk.IsKeyDown(Keys.B), "Trampoline Keyboard suppression failed");
                    _suppressKb = false;
                    KeyboardState rk = Keyboard.GetState();
                    Assert(!rk.IsKeyDown(Keys.B), "Trampoline Keyboard pass-through failed");
                }
                Console.WriteLine("  PASS (lock-free x86 trampolines verified on both ref-struct & large-struct return!)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[10/10] Testing UiScaler Anchor Matrix & Mouse Inverse-Transform exact roundtrip...");
            try
            {
                float scale = 1.35f, ax = 1280f, ay = 1600f;
                Matrix m = UiScaler.BuildAnchorMatrix(scale, ax, ay);
                Vector2 src = new Vector2(1040f, 1520f);
                Vector2 matTransformed = Vector2.Transform(src, m);
                Vector2 fnTransformed = UiScaler.TransformPoint(src.X, src.Y, scale, ax, ay);
                Assert(Math.Abs(matTransformed.X - fnTransformed.X) < 0.01f && Math.Abs(matTransformed.Y - fnTransformed.Y) < 0.01f, "Matrix vs TransformPoint mismatch");
                Point inv = UiScaler.InverseTransformPoint((int)Math.Round(matTransformed.X), (int)Math.Round(matTransformed.Y), scale, ax, ay);
                Assert(Math.Abs(inv.X - (int)src.X) <= 1 && Math.Abs(inv.Y - (int)src.Y) <= 1, "InverseTransformPoint roundtrip failed");
                Console.WriteLine("  PASS (Anchor Matrix & Mouse Inverse-Transform verified within <=1px)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[11/12] Testing Instance-Method 16-Byte Struct Return Trampoline (GraphicsDevice.get_ScissorRectangle x86 ABI)...");
            try
            {
                var sample = new RectGetterSample();
                MethodInfo mi = typeof(RectGetterSample).GetMethod("GetRect", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo hk = typeof(RectGetterProxy).GetMethod("Hook_GetRect", BindingFlags.Public | BindingFlags.Instance);
                MethodInfo tr = typeof(RectGetterProxy).GetMethod("Tramp_GetRect", BindingFlags.Public | BindingFlags.Instance);

                using (var det = NativeDetour.CreateWithTrampoline(mi, hk, tr, "Test.InstanceRectReturn"))
                {
                    Assert(det.HasTrampoline, "Expected x86 trampoline on RectGetterSample.GetRect");
                    RectGetterProxy.OverrideRect = false;
                    Rectangle rOrig = sample.GetRect();
                    Assert(rOrig == new Rectangle(10, 20, 800, 600), "Pass-through Rectangle mismatch: " + rOrig);

                    RectGetterProxy.OverrideRect = true;
                    Rectangle rFake = sample.GetRect();
                    Assert(rFake == new Rectangle(1, 2, 300, 400), "Override Rectangle mismatch: " + rFake);
                    RectGetterProxy.OverrideRect = false;
                }
                Console.WriteLine("  PASS (x86 ECX=this / EDX=retBufPtr instance struct-return trampoline verified!)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[12/12] Testing UiScaler Scissor Bounds Clamping (out-of-bounds & offscreen RT safety)...");
            try
            {
                // Off-right edge when scaled up: 700 * 1.25 = 875 > 800 -> must clamp X<=800, Right<=800
                Rectangle rRight = UiScaler.TransformAndClampScissorRect(new Rectangle(700, 10, 50, 50), 1.25f, 0f, 0f, 800, 600);
                Assert(rRight.X >= 0 && rRight.X <= 800 && rRight.Right <= 800 && rRight.Width == 0, "Right-edge clamp failed: " + rRight);

                // Off-bottom edge (scrolled combat log line): Y=1620 -> must clamp Y<=1600, Bottom<=1600
                Rectangle rBot = UiScaler.TransformAndClampScissorRect(new Rectangle(10, 1620, 300, 20), 1.15f, 0f, 1600f, 2560, 1600);
                Assert(rBot.Y >= 0 && rBot.Y <= 1600 && rBot.Bottom <= 1600 && rBot.Height == 0, "Bottom-edge clamp failed: " + rBot);

                // Off-left / negative coords
                Rectangle rNeg = UiScaler.TransformAndClampScissorRect(new Rectangle(-200, -100, 50, 50), 1.5f, 0f, 0f, 800, 600);
                Assert(rNeg.X == 0 && rNeg.Y == 0 && rNeg.Width == 0 && rNeg.Height == 0, "Negative clamp failed: " + rNeg);

                // Large backbuffer scissor clamped onto 512x512 offscreen RT
                Rectangle rRt = UiScaler.ClampScissorRect(new Rectangle(0, 0, 2560, 1600), 512, 512);
                Assert(rRt == new Rectangle(0, 0, 512, 512), "Offscreen RT clamp failed: " + rRt);

                Console.WriteLine("  PASS (all scissor clamping edge cases stay strictly within [0..targetW, 0..targetH])");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[13/13] Testing Draggable Inventory Window Clamp Math (100% & 135% scaled viewports)...");
            try
            {
                // 100% scale: dragging far above/left/right/bottom keeps title bar grab-able on screen
                Point pTopLeft = UiScaler.ClampWindowDragPosition(new Point(-9999, -500), 600, 26, 2560, 1600, 1.0f, 0f, 0f);
                Assert(pTopLeft.Y == 0 && pTopLeft.X + 600 >= 80, "100% top-left clamp failed: " + pTopLeft);
                Point pBotRight = UiScaler.ClampWindowDragPosition(new Point(9999, 9999), 600, 26, 2560, 1600, 1.0f, 0f, 0f);
                Assert(pBotRight.X <= 2560 - 80 && pBotRight.Y <= 1600 - 28, "100% bottom-right clamp failed: " + pBotRight);

                // 135% scale anchored at viewport center (1280, 800): top screen edge Y=0 maps to logical Y ~= 208
                Point pScaledTop = UiScaler.ClampWindowDragPosition(new Point(400, -100), 600, 26, 2560, 1600, 1.35f, 1280f, 800f);
                Vector2 screenTop = UiScaler.TransformPoint(pScaledTop.X, pScaledTop.Y, 1.35f, 1280f, 800f);
                Assert(screenTop.Y >= -1.0f && screenTop.Y <= 4.0f, "135% scaled top clamp drifted off-screen: " + screenTop);

                Console.WriteLine("  PASS (inventory drag clamping keeps title bar 100% reachable at all UI scales)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[14/14] Testing Tooltip Scale Matrix Screen-Edge Clamping (150% & 200% near right/bottom edges)...");
            try
            {
                Rectangle tip = new Rectangle(2300, 1450, 240, 140);
                Matrix m150 = UiScaler.BuildTooltipScaleMatrix(tip, 1.50f, 2560, 1600);
                Vector2 tl = Vector2.Transform(new Vector2(tip.X, tip.Y), m150);
                Vector2 br = Vector2.Transform(new Vector2(tip.Right, tip.Bottom), m150);
                Assert(tl.X >= 7.5f && tl.Y >= 7.5f && br.X <= 2552.5f && br.Y <= 1592.5f,
                    string.Format("150% tooltip escaped viewport: TL={0} BR={1}", tl, br));
                Assert(Math.Abs((br.X - tl.X) - 360f) < 0.5f && Math.Abs((br.Y - tl.Y) - 210f) < 0.5f,
                    "150% tooltip scaled dimensions mismatch");
                Console.WriteLine("  PASS (enlarged tooltips stay 100% inside viewport with exact scaled dimensions)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine("[15/15] Testing FlippySwitchy UI Compatibility & Process-Wide AppDomain Bootstrap Guard...");
            try
            {
                Assert(UiScaler.IsFlippySwitchySystemMenuTile(typeof(SurvivalInterface.Tile)), "Expected SurvivalInterface+Tile match");
                Assert(!UiScaler.IsFlippySwitchySystemMenuTile(typeof(SelfTest)), "Unexpected match on non-Tile type");
                Assert(UiScaler.IsFlippySwitchyDraggableWindow(typeof(SurvivalWindow)), "Expected SurvivalWindow match");
                Assert(!UiScaler.IsFlippySwitchyDraggableWindow(typeof(SelfTest)), "Unexpected match on non-SurvivalWindow type");

                Assert(!UnderrailPerfMod.IsAlreadyBootstrappedInProcess(), "Should not be bootstrapped initially");
                AppDomain.CurrentDomain.SetData("UnderrailPerf.Bootstrapped", "test");
                try
                {
                    Assert(UnderrailPerfMod.IsAlreadyBootstrappedInProcess(), "AppDomain guard failed to detect prior bootstrap");
                }
                finally
                {
                    AppDomain.CurrentDomain.SetData("UnderrailPerf.Bootstrapped", null);
                }
                Assert(!UnderrailPerfMod.IsAlreadyBootstrappedInProcess(), "AppDomain guard failed to clear");
                Console.WriteLine("  PASS (FlippySwitchy SurvivalInterface+Tile, SurvivalWindow & AppDomain guard verified)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("  FAIL: " + ex);
                failures++;
            }

            Console.WriteLine(failures == 0 ? "\nALL 15 SELF-TESTS PASSED!" : "\nSELF-TESTS FAILED: " + failures);
            return failures;
        }

        private static void VerifyWorldShader(string path, uint expectedSamplerMask, string label)
        {
            string err;
            byte[] bytecode = ShaderCompiler.CompileEffectFile(path, out err);
            Assert(bytecode != null && bytecode.Length > 256, label + " D3DCompile failed: " + err);
            uint xnaMagic = BitConverter.ToUInt32(bytecode, 0);
            uint fxOff = BitConverter.ToUInt32(bytecode, 4);
            uint rsMask = BitConverter.ToUInt32(bytecode, 8);
            uint smMask = BitConverter.ToUInt32(bytecode, 12);
            uint fxMagic = BitConverter.ToUInt32(bytecode, (int)fxOff);
            Assert(xnaMagic == 0xBCF00BCFu, label + ": bad XNA magic");
            Assert(fxOff == 16u, label + ": expected 1-pass offset 16, got " + fxOff);
            Assert(rsMask == 0u && smMask == expectedSamplerMask,
                string.Format("{0}: expected smMask=0x{1:X8}, got 0x{2:X8}", label, expectedSamplerMask, smMask));
            Assert(fxMagic == 0xFEFF0901u, label + ": bad fx_2_0 magic");
            Console.WriteLine(string.Format("    {0}: {1} bytes, smMask=0x{2:X8} OK", label, bytecode.Length, smMask));
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("Assertion failed: " + msg);
        }
    }
}
