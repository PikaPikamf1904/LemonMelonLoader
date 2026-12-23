#if NET6_0_OR_GREATER
using System;
using System.Collections.Generic;

namespace MelonLoader.Fixes
{
    /// <summary>
    /// Pure AArch64 code analysis used to locate Il2CppInterop's class-injection hook targets in libil2cpp.so.
    /// <para>
    /// Il2CppInterop's finders walk call chains with <c>XrefScannerLowLevel.JumpTargets</c>, which only stops at
    /// <c>ret</c>. AArch64 compilers end many small functions with a tail call (<c>b</c>) instead, so the scan
    /// runs into the next function and the x86-derived "first/last/second-to-last xref" choices pick the wrong
    /// address. On Unity 6000.4 (NeonDrop) that selects a 4-byte thunk of a two-argument function for
    /// MetadataCache::GetTypeInfoFromTypeDefinitionIndex and the middle of an epilogue for
    /// Class::GetFieldDefaultValue. Detouring either corrupts code (Dobby writes 12-16 bytes).
    /// </para>
    /// <para>
    /// These resolvers follow the same chains but treat an unconditional <c>b</c> out of the function as a tail
    /// call, follow thunks to the real body, and validate the result. They return 0 when the expected shape is
    /// not found, so callers can fall back instead of hooking a guess. Memory is read through a delegate so the
    /// logic is testable on the host.
    /// </para>
    /// </summary>
    internal static class Arm64HookTargets
    {
        /// <summary>Reads one little-endian instruction word at an absolute address.</summary>
        internal delegate uint ReadInsn(long address);

        private const int MaxThunkDepth = 8;

        internal static bool IsB(uint insn) => (insn & 0xFC000000u) == 0x14000000u;
        internal static bool IsBL(uint insn) => (insn & 0xFC000000u) == 0x94000000u;
        // RET{,AA,AB} and BR/BRAA-style indirect jumps end the straight-line body.
        internal static bool IsRet(uint insn) => (insn & 0xFFFFFC1Fu) == 0xD65F0000u || insn == 0xD65F0BFFu || insn == 0xD65F0FFFu;
        internal static bool IsBr(uint insn) => (insn & 0xFFFFFC1Fu) == 0xD61F0000u;
        // cmn w0, #1  (adds wzr, w0, #1): the "index == kTypeIndexInvalid" check.
        internal const uint CmnW0Minus1 = 0x3100041Fu;
        // add x1, sp, #imm (64-bit ADD immediate, no shift, Rn = sp, Rd = x1): passes a stack out-parameter.
        internal static bool IsAddX1Sp(uint insn) => (insn & 0xFFC003FFu) == 0x910003E1u;
        // ldr x30, [sp], #imm / ldp x29, x30, [sp], #imm: restoring LR is an epilogue, never a function entry.
        internal static bool IsLrRestore(uint insn) =>
            (insn & 0xFFE00FFFu) == 0xF84007FEu ||           // ldr x30, [sp], #simm9 (post-index)
            ((insn & 0xFFC07FFFu) == 0xA8C07BFDu);           // ldp x29, x30, [sp], #imm (post-index)

        internal static long BranchTarget(long address, uint insn)
        {
            long imm26 = insn & 0x03FFFFFF;
            if ((imm26 & 0x02000000) != 0) imm26 -= 0x04000000;
            return address + imm26 * 4;
        }

        /// <summary>Follows <c>b</c> thunks (a first instruction that is an unconditional branch) to the real body.</summary>
        internal static long FollowThunks(ReadInsn read, long address)
        {
            for (int i = 0; i < MaxThunkDepth && address != 0; i++)
            {
                uint insn = read(address);
                if (!IsB(insn)) return address;
                address = BranchTarget(address, insn);
            }
            return address;
        }

        /// <summary>
        /// Calls made by the straight-line body starting at <paramref name="start"/>: every <c>bl</c> target, plus
        /// a final unconditional <c>b</c> that leaves [start, start + 4*maxInsns) (a tail call). Stops at
        /// <c>ret</c>, <c>br</c> or that tail call. Branches inside the window are local jumps and are skipped.
        /// </summary>
        internal static List<long> BodyCalls(ReadInsn read, long start, int maxInsns)
        {
            var calls = new List<long>();
            long end = start + 4L * maxInsns;
            for (long pc = start; pc < end; pc += 4)
            {
                uint insn = read(pc);
                if (IsRet(insn) || IsBr(insn))
                    break;
                if (IsBL(insn))
                {
                    calls.Add(BranchTarget(pc, insn));
                    continue;
                }
                if (IsB(insn))
                {
                    long target = BranchTarget(pc, insn);
                    if (target >= start && target < end)
                        continue; // local jump
                    calls.Add(target);
                    break; // tail call ends the body
                }
            }
            return calls;
        }

        /// <summary>True if <paramref name="address"/> is not a usable detour site (a thunk, a return, or an epilogue).</summary>
        internal static bool IsUnsafeDetourSite(ReadInsn read, long address)
        {
            if (address == 0) return true;
            uint insn = read(address);
            return IsB(insn) || IsRet(insn) || IsBr(insn) || IsLrRestore(insn);
        }

        /// <summary>
        /// il2cpp_image_get_class -> Image::GetType = { GetAssemblyTypeHandle(image, index); tail GetTypeInfoFromHandle(handle) }
        /// -> GlobalMetadata::GetTypeInfoFromHandle = { index = (handle - base) / size; tail GetTypeInfoFromTypeDefinitionIndex(index) }.
        /// The result must start with the <c>cmn w0, #1</c> invalid-index check within its first 16 instructions.
        /// </summary>
        internal static long FindGetTypeInfoFromTypeDefinitionIndex(ReadInsn read, long imageGetClassApi)
        {
            if (imageGetClassApi == 0) return 0;
            long imageGetType = FollowThunks(read, imageGetClassApi);
            var getTypeCalls = BodyCalls(read, imageGetType, 32);
            if (getTypeCalls.Count != 2) return 0;

            long fromHandle = FollowThunks(read, getTypeCalls[1]);
            var fromHandleCalls = BodyCalls(read, fromHandle, 32);
            if (fromHandleCalls.Count != 1) return 0;

            long candidate = FollowThunks(read, fromHandleCalls[0]);
            if (IsUnsafeDetourSite(read, candidate)) return 0;
            for (int i = 0; i < 16; i++)
            {
                uint insn = read(candidate + 4L * i);
                if (insn == CmnW0Minus1) return candidate;
                if (IsRet(insn) || IsBr(insn)) break;
            }
            return 0;
        }

        /// <summary>
        /// il2cpp_field_static_get_value -> Field::StaticGetValue (a wrapper that tail-calls StaticGetValueInternal,
        /// or the internal body itself) -> the literal-field branch Field::GetDefaultFieldValue(field, value) =
        /// { type = 0; data = Class::GetFieldDefaultValue(field, &amp;type); BlobReader::GetConstantValueFromBlob(...) }.
        /// Exactly one callee of StaticGetValueInternal may have that shape (<c>add x1, sp, #imm</c> before its first
        /// call, two calls in total); its first call, followed through thunks, is Class::GetFieldDefaultValue.
        /// </summary>
        internal static long FindClassGetFieldDefaultValue(ReadInsn read, long fieldStaticGetValueApi)
        {
            if (fieldStaticGetValueApi == 0) return 0;
            long staticGetValue = FollowThunks(read, fieldStaticGetValueApi);

            // A short wrapper (e.g. "mov x2, xzr; b StaticGetValueInternal") tail-calls the internal body.
            long internalBody = staticGetValue;
            for (int i = 0; i < 4; i++)
            {
                long pc = staticGetValue + 4L * i;
                uint insn = read(pc);
                if (IsBL(insn) || IsRet(insn) || IsBr(insn)) break;
                if (IsB(insn)) { internalBody = FollowThunks(read, BranchTarget(pc, insn)); break; }
            }

            const int window = 64;
            long windowEnd = internalBody + 4L * window;
            var seen = new HashSet<long>();
            long found = 0;
            for (long pc = internalBody; pc < windowEnd; pc += 4)
            {
                uint insn = read(pc);
                if (IsRet(insn)) break;
                if (!IsB(insn) && !IsBL(insn)) continue;
                long target = BranchTarget(pc, insn);
                if (target >= internalBody && target < windowEnd) continue;
                if (!seen.Add(target)) continue;

                long result = MatchGetDefaultFieldValue(read, FollowThunks(read, target));
                if (result == 0) continue;
                if (found != 0 && found != result) return 0; // ambiguous: do not guess
                found = result;
            }
            return IsUnsafeDetourSite(read, found) ? 0 : found;
        }

        private static long MatchGetDefaultFieldValue(ReadInsn read, long function)
        {
            bool stackOutArg = false;
            var calls = new List<long>();
            long end = function + 4L * 24;
            for (long pc = function; pc < end; pc += 4)
            {
                uint insn = read(pc);
                if (IsRet(insn) || IsBr(insn)) break;
                if (IsAddX1Sp(insn) && calls.Count == 0) stackOutArg = true;
                if (IsBL(insn)) calls.Add(BranchTarget(pc, insn));
                else if (IsB(insn))
                {
                    long target = BranchTarget(pc, insn);
                    if (target >= function && target < end) continue;
                    calls.Add(target);
                    break;
                }
            }
            if (!stackOutArg || calls.Count != 2) return 0;
            return FollowThunks(read, calls[0]);
        }
    }
}
#endif
