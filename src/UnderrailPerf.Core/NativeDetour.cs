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
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace UnderrailPerf.Core
{
    /// <summary>
    /// Lightweight, self-contained x86 .NET Framework 4.0 CLR JIT method detour.
    /// Supports:
    /// 1. Direct full-replacement hooks (zero call overhead).
    /// 2. Lock-free executable x86 Trampoline hooks (CreateWithTrampoline): decodes complete x86
    ///    prologue instructions (>= 5 bytes) into an executable VirtualAlloc stub and patches a
    ///    matching C# trampoline stub method ONCE at startup — ZERO VirtualProtect / FlushInstructionCache
    ///    syscalls or TLB shootdowns per frame!
    /// 3. Automatic safe fallback to Suspend()/Resume() if an exotic/unrelocatable prologue is encountered.
    /// </summary>
    public sealed class NativeDetour : IDisposable
    {
        private const uint PAGE_EXECUTE_READWRITE = 0x40;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFree(IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushInstructionCache(IntPtr hProcess, IntPtr lpBaseAddress, UIntPtr dwSize);

        public static int ActiveTrampolineCount { get; private set; }

        private readonly object _sync = new object();
        private readonly IntPtr _targetPtr;
        private readonly IntPtr _replacementPtr;
        private readonly byte[] _originalBytes = new byte[5];
        private readonly byte[] _patchBytes = new byte[5];

        // Optional lock-free x86 trampoline state
        private IntPtr _trampolineMem;
        private IntPtr _trampolineStubPtr;
        private byte[] _trampolineStubOrigBytes;
        private bool _hasTrampoline;

        private bool _installed;
        private bool _disposed;

        public string Name { get; private set; }
        public bool IsInstalled { get { return _installed; } }
        public bool HasTrampoline { get { return _hasTrampoline; } }

        private NativeDetour(string name, IntPtr targetPtr, IntPtr replacementPtr)
        {
            Name = name;
            _targetPtr = targetPtr;
            _replacementPtr = replacementPtr;

            int rel = (int)((long)_replacementPtr - ((long)_targetPtr + 5));
            _patchBytes[0] = 0xE9;
            Array.Copy(BitConverter.GetBytes(rel), 0, _patchBytes, 1, 4);

            Marshal.Copy(_targetPtr, _originalBytes, 0, 5);
        }

        public static NativeDetour Create(MethodBase target, MethodBase replacement, string name = null)
        {
            return CreateInternal(target, replacement, null, name);
        }

        /// <summary>
        /// Creates a detour with a lock-free x86 trampoline routed through <paramref name="trampolineStub"/>.
        /// Calling <paramref name="trampolineStub"/> executes the original method with ZERO VirtualProtect calls!
        /// Check <see cref="HasTrampoline"/> — if false, fall back to Suspend()/Resume().
        /// </summary>
        public static NativeDetour CreateWithTrampoline(MethodBase target, MethodBase replacement, MethodBase trampolineStub, string name = null)
        {
            return CreateInternal(target, replacement, trampolineStub, name);
        }

        private static NativeDetour CreateInternal(MethodBase target, MethodBase replacement, MethodBase trampolineStub, string name)
        {
            if (target == null) throw new ArgumentNullException("target");
            if (replacement == null) throw new ArgumentNullException("replacement");
            if (IntPtr.Size != 4)
                throw new PlatformNotSupportedException("NativeDetour targets 32-bit (x86) .NET Framework 4.0 (Underrail).");

            PrepareMethodSafe(target);
            PrepareMethodSafe(replacement);
            if (trampolineStub != null) PrepareMethodSafe(trampolineStub);

            IntPtr targetPtr = target.MethodHandle.GetFunctionPointer();
            IntPtr replacementPtr = replacement.MethodHandle.GetFunctionPointer();
            if (targetPtr == IntPtr.Zero || replacementPtr == IntPtr.Zero)
                throw new InvalidOperationException("Failed to resolve JIT function pointer for " + target.Name);

            var detour = new NativeDetour(name ?? (target.DeclaringType.Name + "." + target.Name), targetPtr, replacementPtr);

            if (trampolineStub != null)
            {
                IntPtr stubPtr = trampolineStub.MethodHandle.GetFunctionPointer();
                if (stubPtr != IntPtr.Zero)
                    detour.TryBuildTrampoline(stubPtr);
            }

            detour.Install();
            return detour;
        }

        private void TryBuildTrampoline(IntPtr stubPtr)
        {
            try
            {
                byte[] sample = new byte[24];
                Marshal.Copy(_targetPtr, sample, 0, sample.Length);

                // Decode complete x86 instructions until >= 5 bytes are covered
                int copiedLen = 0;
                var relocOffsets = new List<int>(2);
                while (copiedLen < 5)
                {
                    bool isRel32;
                    int insLen = DecodeX86InstructionLength(sample, copiedLen, out isRel32);
                    if (insLen <= 0 || copiedLen + insLen > 20)
                        return; // Unknown or unrelocatable instruction; safely fall back to Suspend/Resume

                    if (isRel32)
                        relocOffsets.Add(copiedLen);
                    copiedLen += insLen;
                }

                // Allocate executable trampoline: [copied prologue bytes] + [E9 rel32 back to target + copiedLen]
                IntPtr mem = VirtualAlloc(IntPtr.Zero, (UIntPtr)64, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
                if (mem == IntPtr.Zero) return;

                byte[] trampBytes = new byte[copiedLen + 5];
                Array.Copy(sample, 0, trampBytes, 0, copiedLen);

                // Relocate any E8/E9 rel32 instructions copied into the trampoline
                for (int i = 0; i < relocOffsets.Count; i++)
                {
                    int off = relocOffsets[i];
                    int origRel = BitConverter.ToInt32(sample, off + 1);
                    long origAbsTarget = (long)_targetPtr + off + 5 + origRel;
                    long newRel = origAbsTarget - ((long)mem + off + 5);
                    Array.Copy(BitConverter.GetBytes((int)newRel), 0, trampBytes, off + 1, 4);
                }

                // Append JMP back to targetPtr + copiedLen
                long backTarget = (long)_targetPtr + copiedLen;
                long backRel = backTarget - ((long)mem + copiedLen + 5);
                trampBytes[copiedLen] = 0xE9;
                Array.Copy(BitConverter.GetBytes((int)backRel), 0, trampBytes, copiedLen + 1, 4);

                Marshal.Copy(trampBytes, 0, mem, trampBytes.Length);
                FlushInstructionCache(GetCurrentProcess(), mem, (UIntPtr)trampBytes.Length);

                // Patch trampolineStub entry point -> JMP mem
                byte[] stubOrig = new byte[5];
                Marshal.Copy(stubPtr, stubOrig, 0, 5);
                byte[] stubPatch = new byte[5];
                stubPatch[0] = 0xE9;
                int stubRel = (int)((long)mem - ((long)stubPtr + 5));
                Array.Copy(BitConverter.GetBytes(stubRel), 0, stubPatch, 1, 4);
                WriteBytes(stubPtr, stubPatch);

                _trampolineMem = mem;
                _trampolineStubPtr = stubPtr;
                _trampolineStubOrigBytes = stubOrig;
                _hasTrampoline = true;
                ActiveTrampolineCount++;
            }
            catch
            {
                if (_trampolineMem != IntPtr.Zero)
                {
                    try { VirtualFree(_trampolineMem, UIntPtr.Zero, MEM_RELEASE); } catch { }
                    _trampolineMem = IntPtr.Zero;
                }
                _hasTrampoline = false;
            }
        }

        /// <summary>
        /// Decodes common 32-bit x86 instructions produced by the .NET Framework 4.0 x86 JIT in method prologues.
        /// Returns instruction length in bytes, or 0 if unrecognized / short relative branch (triggers safe fallback).
        /// </summary>
        private static int DecodeX86InstructionLength(byte[] code, int offset, out bool isRel32Branch)
        {
            isRel32Branch = false;
            if (offset >= code.Length) return 0;

            int p = offset;
            // Optional legacy prefixes (operand size 0x66, REP/SSE 0xF2/0xF3)
            bool has66 = false;
            bool hasF2F3 = false;
            while (p < code.Length)
            {
                byte b = code[p];
                if (b == 0x66) { has66 = true; p++; }
                else if (b == 0xF2 || b == 0xF3) { hasF2F3 = true; p++; }
                else break;
            }
            if (p >= code.Length) return 0;

            byte op = code[p++];

            // 1-byte push/pop r32 (0x50..0x5F), nop (0x90)
            if (!has66 && !hasF2F3 && ((op >= 0x50 && op <= 0x5F) || op == 0x90))
                return p - offset;

            // 2-byte push imm8 (0x6A ib)
            if (!has66 && !hasF2F3 && op == 0x6A)
                return (p + 1 <= code.Length) ? (p + 1 - offset) : 0;

            // 5-byte push imm32 (0x68 id), mov r32, imm32 (0xB8..0xBF), mov eax, moffs32 (0xA1/0xA3)
            if (!has66 && !hasF2F3 && (op == 0x68 || (op >= 0xB8 && op <= 0xBF) || op == 0xA1 || op == 0xA3))
                return (p + 4 <= code.Length) ? (p + 4 - offset) : 0;

            // Relocatable 5-byte CALL rel32 (0xE8) or JMP rel32 (0xE9)
            if (!has66 && !hasF2F3 && (op == 0xE8 || op == 0xE9))
            {
                if (p + 4 > code.Length) return 0;
                isRel32Branch = true;
                return p + 4 - offset;
            }

            // Common ModRM ALU / MOV / TEST / CMP / LEA without immediate
            if (!hasF2F3 && (
                op == 0x8B || op == 0x89 || op == 0x8A || op == 0x88 ||
                op == 0x85 || op == 0x84 || op == 0x8D ||
                op == 0x33 || op == 0x31 || op == 0x39 || op == 0x3B ||
                op == 0x03 || op == 0x01 || op == 0x2B || op == 0x29 ||
                op == 0x23 || op == 0x21 || op == 0x0B || op == 0x09 ||
                op == 0xD9 || op == 0xDD))
            {
                int modLen = DecodeModRmLength(code, p);
                return modLen > 0 ? (p + modLen - offset) : 0;
            }

            // ModRM + imm8: 0x83 (ALU r/m32, imm8), 0x80 (ALU r/m8, imm8), 0xC6 (mov r/m8, imm8), 0xC1 (shift r/m32, imm8)
            if (!has66 && !hasF2F3 && (op == 0x83 || op == 0x80 || op == 0xC6 || op == 0xC1))
            {
                int modLen = DecodeModRmLength(code, p);
                return (modLen > 0 && p + modLen + 1 <= code.Length) ? (p + modLen + 1 - offset) : 0;
            }

            // ModRM + imm32: 0x81 (ALU r/m32, imm32), 0xC7 (mov r/m32, imm32)
            if (!hasF2F3 && (op == 0x81 || op == 0xC7))
            {
                int modLen = DecodeModRmLength(code, p);
                int imm = has66 ? 2 : 4;
                return (modLen > 0 && p + modLen + imm <= code.Length) ? (p + modLen + imm - offset) : 0;
            }

            // 0xF6 /0 (test r/m8, imm8) and 0xF7 /0 (test r/m32, imm32)
            if (!has66 && !hasF2F3 && (op == 0xF6 || op == 0xF7) && p < code.Length)
            {
                int reg = (code[p] >> 3) & 7;
                if (reg == 0 || reg == 1)
                {
                    int modLen = DecodeModRmLength(code, p);
                    int imm = (op == 0xF6) ? 1 : 4;
                    return (modLen > 0 && p + modLen + imm <= code.Length) ? (p + modLen + imm - offset) : 0;
                }
            }

            // 0xFF /0 (inc), /1 (dec), /6 (push r/m32) — exclude /2,/3,/4,/5 indirect calls/jmps
            if (!has66 && !hasF2F3 && op == 0xFF && p < code.Length)
            {
                int reg = (code[p] >> 3) & 7;
                if (reg == 0 || reg == 1 || reg == 6)
                {
                    int modLen = DecodeModRmLength(code, p);
                    return modLen > 0 ? (p + modLen - offset) : 0;
                }
            }

            // 2-byte 0x0F opcodes: movzx/movsx/imul/SSE movss/movsd/movups/movaps/xorps
            if (op == 0x0F && p < code.Length)
            {
                byte op2 = code[p++];
                if (op2 == 0xB6 || op2 == 0xB7 || op2 == 0xBE || op2 == 0xBF || op2 == 0xAF ||
                    op2 == 0x10 || op2 == 0x11 || op2 == 0x28 || op2 == 0x29 || op2 == 0x57 || op2 == 0x2E || op2 == 0x2F)
                {
                    int modLen = DecodeModRmLength(code, p);
                    return modLen > 0 ? (p + modLen - offset) : 0;
                }
            }

            // Unrecognized or short conditional/unconditional branch -> safe fallback!
            return 0;
        }

        private static int DecodeModRmLength(byte[] code, int p)
        {
            if (p >= code.Length) return 0;
            byte modrm = code[p];
            int mod = (modrm >> 6) & 3;
            int rm = modrm & 7;
            int len = 1;

            if (mod == 3) return len;

            if (rm == 4) // SIB byte follows
            {
                if (p + len >= code.Length) return 0;
                byte sib = code[p + len];
                len++;
                if (mod == 0 && (sib & 7) == 5)
                    len += 4; // disp32
            }
            else if (mod == 0 && rm == 5)
            {
                len += 4; // [disp32]
            }

            if (mod == 1) len += 1;
            else if (mod == 2) len += 4;

            return (p + len <= code.Length) ? len : 0;
        }

        private static void PrepareMethodSafe(MethodBase method)
        {
            Type dt = method.DeclaringType;
            var handles = new List<RuntimeTypeHandle>();
            if (dt != null && dt.IsGenericType && !dt.IsGenericTypeDefinition)
            {
                foreach (Type t in dt.GetGenericArguments())
                    handles.Add(t.TypeHandle);
            }
            if (method.IsGenericMethod && !method.IsGenericMethodDefinition)
            {
                foreach (Type t in method.GetGenericArguments())
                    handles.Add(t.TypeHandle);
            }

            if (handles.Count > 0)
                RuntimeHelpers.PrepareMethod(method.MethodHandle, handles.ToArray());
            else
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }

        public void Install()
        {
            lock (_sync)
            {
                if (_disposed || _installed) return;
                WriteBytes(_targetPtr, _patchBytes);
                _installed = true;
            }
        }

        public void Suspend()
        {
            lock (_sync)
            {
                if (!_installed) return;
                WriteBytes(_targetPtr, _originalBytes);
                _installed = false;
            }
        }

        public void Resume()
        {
            lock (_sync)
            {
                if (_disposed || _installed) return;
                WriteBytes(_targetPtr, _patchBytes);
                _installed = true;
            }
        }

        private static void WriteBytes(IntPtr addr, byte[] data)
        {
            uint oldProtect;
            if (!VirtualProtect(addr, (UIntPtr)data.Length, PAGE_EXECUTE_READWRITE, out oldProtect))
                throw new InvalidOperationException("VirtualProtect failed: " + Marshal.GetLastWin32Error());

            try
            {
                Marshal.Copy(data, 0, addr, data.Length);
                FlushInstructionCache(GetCurrentProcess(), addr, (UIntPtr)data.Length);
            }
            finally
            {
                uint tmp;
                VirtualProtect(addr, (UIntPtr)data.Length, oldProtect, out tmp);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                if (_installed)
                {
                    WriteBytes(_targetPtr, _originalBytes);
                    _installed = false;
                }
                if (_hasTrampoline)
                {
                    if (_trampolineStubPtr != IntPtr.Zero && _trampolineStubOrigBytes != null)
                    {
                        try { WriteBytes(_trampolineStubPtr, _trampolineStubOrigBytes); } catch { }
                    }
                    if (_trampolineMem != IntPtr.Zero)
                    {
                        try { VirtualFree(_trampolineMem, UIntPtr.Zero, MEM_RELEASE); } catch { }
                        _trampolineMem = IntPtr.Zero;
                    }
                    _hasTrampoline = false;
                    if (ActiveTrampolineCount > 0) ActiveTrampolineCount--;
                }
                _disposed = true;
            }
        }
    }
}
