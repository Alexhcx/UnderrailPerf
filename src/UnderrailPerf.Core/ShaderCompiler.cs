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
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Compiles HLSL Effect (.fx) source into Direct3D 9 fx_2_0 bytecode (supporting vs_3_0 / ps_3_0 passes)
    /// at runtime via Windows' built-in D3DCompiler_47.dll (or D3DCompiler_43.dll fallback).
    /// Bytecode can be fed directly into Microsoft.Xna.Framework.Graphics.Effect(GraphicsDevice, byte[]).
    /// </summary>
    public static class ShaderCompiler
    {
        private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = (1 << 15);
        private const uint D3DCOMPILE_ENABLE_BACKWARDS_COMPATIBILITY = (1 << 12);

        [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ID3DBlob
        {
            [PreserveSig]
            IntPtr GetBufferPointer();
            [PreserveSig]
            IntPtr GetBufferSize();
        }

        [DllImport("d3dcompiler_47.dll", EntryPoint = "D3DCompile", CallingConvention = CallingConvention.StdCall)]
        private static extern int D3DCompile47(
            [In] byte[] pSrcData,
            IntPtr srcDataSize,
            [MarshalAs(UnmanagedType.LPStr)] string pSourceName,
            IntPtr pDefines,
            IntPtr pInclude,
            [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
            [MarshalAs(UnmanagedType.LPStr)] string pTarget,
            uint flags1,
            uint flags2,
            out ID3DBlob ppCode,
            out ID3DBlob ppErrorMsgs);

        [DllImport("d3dcompiler_43.dll", EntryPoint = "D3DCompile", CallingConvention = CallingConvention.StdCall)]
        private static extern int D3DCompile43(
            [In] byte[] pSrcData,
            IntPtr srcDataSize,
            [MarshalAs(UnmanagedType.LPStr)] string pSourceName,
            IntPtr pDefines,
            IntPtr pInclude,
            [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint,
            [MarshalAs(UnmanagedType.LPStr)] string pTarget,
            uint flags1,
            uint flags2,
            out ID3DBlob ppCode,
            out ID3DBlob ppErrorMsgs);

        public static byte[] CompileEffectFile(string fxPath, out string errorLog)
        {
            errorLog = null;
            if (!File.Exists(fxPath))
            {
                errorLog = "Shader file not found: " + fxPath;
                return null;
            }
            string source = File.ReadAllText(fxPath, Encoding.UTF8);
            return CompileEffectSource(source, Path.GetFileName(fxPath), out errorLog);
        }

        public static byte[] CompileEffectSource(string hlslSource, string sourceName, out string errorLog)
        {
            errorLog = null;
            byte[] srcBytes = Encoding.ASCII.GetBytes(hlslSource);
            uint flags = D3DCOMPILE_OPTIMIZATION_LEVEL3 | D3DCOMPILE_ENABLE_BACKWARDS_COMPATIBILITY;

            ID3DBlob codeBlob = null;
            ID3DBlob errBlob = null;
            int hr;

            try
            {
                hr = D3DCompile47(srcBytes, (IntPtr)srcBytes.Length, sourceName ?? "shader.fx",
                    IntPtr.Zero, IntPtr.Zero, null, "fx_2_0", flags, 0, out codeBlob, out errBlob);
            }
            catch (DllNotFoundException)
            {
                hr = D3DCompile43(srcBytes, (IntPtr)srcBytes.Length, sourceName ?? "shader.fx",
                    IntPtr.Zero, IntPtr.Zero, null, "fx_2_0", flags, 0, out codeBlob, out errBlob);
            }

            try
            {
                if (errBlob != null)
                {
                    IntPtr errPtr = errBlob.GetBufferPointer();
                    int errLen = errBlob.GetBufferSize().ToInt32();
                    if (errPtr != IntPtr.Zero && errLen > 0)
                    {
                        byte[] errBytes = new byte[errLen];
                        Marshal.Copy(errPtr, errBytes, 0, errLen);
                        errorLog = Encoding.ASCII.GetString(errBytes).TrimEnd('\0', '\r', '\n');
                    }
                }

                if (hr != 0 || codeBlob == null)
                {
                    if (string.IsNullOrEmpty(errorLog))
                        errorLog = string.Format("D3DCompile failed with HRESULT 0x{0:X8}", hr);
                    return null;
                }

                IntPtr codePtr = codeBlob.GetBufferPointer();
                int codeLen = codeBlob.GetBufferSize().ToInt32();
                byte[] rawFx = new byte[codeLen];
                Marshal.Copy(codePtr, rawFx, 0, codeLen);
                int passCount = CountPassesInHlsl(hlslSource);
                uint samplerMask = DetectSamplerStateMask(hlslSource);
                return EnsureXnaEffectHeader(rawFx, passCount, samplerMask);
            }
            finally
            {
                if (codeBlob != null) Marshal.ReleaseComObject(codeBlob);
                if (errBlob != null) Marshal.ReleaseComObject(errBlob);
            }
        }

        public static int CountPassesInHlsl(string hlslSource)
        {
            if (string.IsNullOrEmpty(hlslSource)) return 1;
            // Strip /* ... */ and // ... comments before counting pass blocks
            string stripped = Regex.Replace(hlslSource, @"/\*.*?\*/", "", RegexOptions.Singleline);
            stripped = Regex.Replace(stripped, @"//[^\r\n]*", "");
            MatchCollection matches = Regex.Matches(stripped, @"\bpass\s+[A-Za-z_][A-Za-z0-9_]*\s*\{");
            return Math.Max(1, matches.Count);
        }

        /// <summary>
        /// Computes the exact XNA 4.0 samplerUsageMask bitmask from HLSL sampler declarations that define
        /// an explicit sampler_state { ... } block (e.g. s1 only -> 0x00000002 for LocaleNightvisionShader,
        /// none -> 0x00000000 for LocaleOmniShader/ElectronicCameraShader, s0..s2 -> 0x00000007 for PostProcess).
        /// </summary>
        public static uint DetectSamplerStateMask(string hlslSource)
        {
            if (string.IsNullOrEmpty(hlslSource)) return 0u;
            string stripped = Regex.Replace(hlslSource, @"/\*.*?\*/", "", RegexOptions.Singleline);
            stripped = Regex.Replace(stripped, @"//[^\r\n]*", "");
            if (stripped.IndexOf("sampler_state", StringComparison.OrdinalIgnoreCase) < 0)
                return 0u;

            uint mask = 0u;
            MatchCollection matches = Regex.Matches(
                stripped,
                @"register\s*\(\s*s(\d+)\s*\)\s*=\s*sampler_state\b",
                RegexOptions.IgnoreCase);
            foreach (Match m in matches)
            {
                int slot;
                if (int.TryParse(m.Groups[1].Value, out slot) && slot >= 0 && slot < 16)
                    mask |= (1u << slot);
            }
            return mask != 0u ? mask : 0x000000FFu;
        }

        /// <summary>
        /// XNA 4.0's Effect.CreateEffectFromCode validates a dynamic container header before raw D3D9 fx_2_0 bytecode:
        ///   [0..3]                 uint32 0xBCF00BCF (XNA 4.0 compiled effect magic)
        ///   [4..7]                 uint32 headerSize = 8 + passCount * 8 (offset to fx_2_0 bytecode)
        ///   For each pass (0..passCount-1):
        ///     [8 + i*8 + 0..3]     uint32 renderStateMask (0 = no fixed-function state overrides)
        ///     [8 + i*8 + 4..7]     uint32 samplerUsageMask (bitmask of s0..s15 used by this pass)
        ///   [headerSize..]         raw D3DCompile fx_2_0 bytecode (starts with 0xFEFF0901)
        /// </summary>
        public static byte[] EnsureXnaEffectHeader(byte[] bytes, int passCount = 1, uint samplerMask = 0x000000FFu)
        {
            if (bytes == null || bytes.Length < 4) return bytes;

            uint firstDword = BitConverter.ToUInt32(bytes, 0);
            if (firstDword == 0xBCF00BCFu)
                return bytes; // Already wrapped for XNA 4.0

            if (passCount < 1) passCount = 1;
            int headerSize = 8 + passCount * 8;
            byte[] wrapped = new byte[headerSize + bytes.Length];
            Buffer.BlockCopy(BitConverter.GetBytes(0xBCF00BCFu), 0, wrapped, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes((uint)headerSize), 0, wrapped, 4, 4);
            for (int i = 0; i < passCount; i++)
            {
                int off = 8 + i * 8;
                Buffer.BlockCopy(BitConverter.GetBytes(0u), 0, wrapped, off, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(samplerMask), 0, wrapped, off + 4, 4);
            }
            Buffer.BlockCopy(bytes, 0, wrapped, headerSize, bytes.Length);
            return wrapped;
        }
    }
}
