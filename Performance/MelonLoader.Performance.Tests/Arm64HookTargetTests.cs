using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Common.XrefScans;
using Il2CppInterop.Runtime.Injection;
using MelonLoader.Fixes;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    /// <summary>
    /// Synthetic AArch64 layouts reproducing what NeonDrop's libil2cpp.so (Unity 6000.4.2f1) contains around the
    /// class-injection hook targets. Addresses differ; instruction shapes match the disassembly recorded in
    /// ANDROID_VALIDATION.md.
    /// </summary>
    public class Arm64HookTargetTests
    {
        private const uint Nop = 0xD503201F, Ret = 0xD65F03C0, MovX19X0 = 0xAA0003F3, MovX2Xzr = 0xAA1F03E2;
        private const uint StrX30Pre = 0xF81E0FFE;   // str x30, [sp, #-0x20]!
        private const uint LdrX30Post = 0xF84107FE;  // ldr x30, [sp], #0x10
        private const uint LdpX29X30Post = 0xA8C17BFD; // ldp x29, x30, [sp], #0x10
        private const uint SubSp = 0xD102C3FF;       // sub sp, sp, #0xb0
        private const uint CmnW0 = 0x3100041F;       // cmn w0, #1
        private const uint AddX1Sp8 = 0x910023E1;    // add x1, sp, #8

        private sealed class Code
        {
            public readonly Dictionary<long, uint> Words = new();
            public Code At(long address, params uint[] words)
            {
                for (int i = 0; i < words.Length; i++) Words[address + 4L * i] = words[i];
                return this;
            }
            public uint Read(long address) => Words.TryGetValue(address, out uint w) ? w : Nop;
        }

        private static uint B(long from, long to) => 0x14000000u | (uint)(((to - from) / 4) & 0x03FFFFFF);
        private static uint BL(long from, long to) => 0x94000000u | (uint)(((to - from) / 4) & 0x03FFFFFF);

        // il2cpp_image_get_class -> b Image::GetType = { bl GetAssemblyTypeHandle(thunk); b GetTypeInfoFromHandle(thunk) }
        // GetTypeInfoFromHandle -> b GlobalMetadata::GetTypeInfoFromHandle = { ...; b GetTypeInfoFromTypeDefinitionIndex }
        private static Code TypeInfoLayout(bool withInvalidIndexCheck = true)
        {
            var c = new Code();
            c.At(0x1000, B(0x1000, 0x2000));                                                  // export thunk
            c.At(0x2000, StrX30Pre, BL(0x2004, 0x3000), LdrX30Post, B(0x200C, 0x4000));       // Image::GetType (no ret)
            c.At(0x2010, SubSp, BL(0x2014, 0x9000), BL(0x2018, 0x9100), Ret);                 // next function (scan overrun)
            c.At(0x3000, B(0x3000, 0x3800), B(0x3004, 0x3900), B(0x3008, 0x3A00));            // GetAssemblyTypeHandle thunk + neighbours
            c.At(0x3800, 0xF9401408, Ret);                                                    // GlobalMetadata::GetAssemblyTypeHandle(image, index)
            c.At(0x4000, B(0x4000, 0x5000), B(0x4004, 0x5100));                               // MetadataCache::GetTypeInfoFromHandle thunk
            c.At(0x5000, 0x90000008, 0xF9400108, 0xCB080008, 0x9AC90D00, B(0x5010, 0x6000)); // index = ...; tail call
            c.At(0x6000, SubSp, 0xF90033FE, withInvalidIndexCheck ? CmnW0 : Nop, 0x54000000, MovX19X0, Ret);
            return c;
        }

        [Fact]
        public void TypeInfoFinderFollowsTailCallsToTheIndexFunction()
        {
            var c = TypeInfoLayout();
            Assert.Equal(0x6000, Arm64HookTargets.FindGetTypeInfoFromTypeDefinitionIndex(c.Read, 0x1000));
        }

        [Fact]
        public void TypeInfoFinderRejectsACandidateWithoutTheInvalidIndexCheck()
        {
            var c = TypeInfoLayout(withInvalidIndexCheck: false);
            Assert.Equal(0, Arm64HookTargets.FindGetTypeInfoFromTypeDefinitionIndex(c.Read, 0x1000));
        }

        [Fact]
        public void TypeInfoFinderRejectsAnUnexpectedImageGetTypeShape()
        {
            var c = TypeInfoLayout();
            c.At(0x2000, StrX30Pre, BL(0x2004, 0x3000), BL(0x2008, 0x3000), LdrX30Post, B(0x2010, 0x4000));
            Assert.Equal(0, Arm64HookTargets.FindGetTypeInfoFromTypeDefinitionIndex(c.Read, 0x1000));
        }

        // il2cpp_field_static_get_value -> b Field::StaticGetValue = { mov x2, xzr; b StaticGetValueInternal }
        // StaticGetValueInternal: literal fields tail-call Field::GetDefaultFieldValue = { add x1, sp, #8; bl Class::GetFieldDefaultValue (thunk); bl GetConstantValueFromBlob; ret }
        private static Code FieldLayout()
        {
            var c = new Code();
            c.At(0x1000, B(0x1000, 0x2000));
            c.At(0x2000, MovX2Xzr, B(0x2004, 0x2008));                                         // StaticGetValue wrapper
            c.At(0x2008, StrX30Pre, MovX19X0, BL(0x2010, 0x7000), 0x36300008, B(0x2018, 0x2040),
                         B(0x201C, 0x3000),                                                   // literal: tail call GetDefaultFieldValue
                         BL(0x2020, 0x7100), B(0x2024, 0x2040), BL(0x2028, 0x7200));
            c.At(0x2040, MovX19X0, LdrX30Post, B(0x2048, 0x7300));                             // ends with a tail call, no ret
            c.At(0x3000, StrX30Pre, MovX19X0, AddX1Sp8, 0xF90007FF, BL(0x3010, 0x4000), MovX19X0, BL(0x3018, 0x7400), LdrX30Post, Ret);
            c.At(0x4000, B(0x4000, 0x4800), StrX30Pre);                                        // Class::GetFieldDefaultValue thunk, next fn right after
            c.At(0x4800, SubSp, 0xF90033FE, MovX19X0, Ret);                                    // GlobalMetadata::GetFieldDefaultValue body
            c.At(0x7000, MovX19X0, Ret);
            c.At(0x7100, AddX1Sp8, BL(0x7104, 0x7500), Ret);                                   // one call only: not the shape
            c.At(0x7200, MovX19X0, Ret);
            c.At(0x7300, MovX19X0, Ret);
            return c;
        }

        [Fact]
        public void FieldDefaultValueFinderReturnsTheRealBodyNotTheThunk()
        {
            var c = FieldLayout();
            Assert.Equal(0x4800, Arm64HookTargets.FindClassGetFieldDefaultValue(c.Read, 0x1000));
        }

        [Fact]
        public void FieldDefaultValueFinderRefusesToGuessWhenTwoCalleesMatch()
        {
            var c = FieldLayout();
            c.At(0x7100, AddX1Sp8, BL(0x7104, 0x7500), BL(0x7108, 0x7600), Ret);              // a second matching shape
            Assert.Equal(0, Arm64HookTargets.FindClassGetFieldDefaultValue(c.Read, 0x1000));
        }

        [Theory]
        [InlineData(0x14000010u, true)]   // b
        [InlineData(Ret, true)]
        [InlineData(LdrX30Post, true)]
        [InlineData(LdpX29X30Post, true)]
        [InlineData(0xD61F0220u, true)]   // br x17
        [InlineData(StrX30Pre, false)]
        [InlineData(SubSp, false)]
        [InlineData(0xA9BF7BFDu, false)]  // stp x29, x30, [sp, #-0x10]!
        public void UnsafeDetourSites(uint insn, bool unsafeSite)
        {
            var c = new Code().At(0x1000, insn);
            Assert.Equal(unsafeSite, Arm64HookTargets.IsUnsafeDetourSite(c.Read, 0x1000));
        }

        /// <summary>
        /// Root cause: Il2CppInterop's JumpTargets only stops at ret, so on Image::GetType (which ends in a tail call)
        /// it also returns the next function's calls, and the upstream "Length == 2 ? Last : First" choice lands on
        /// the GetAssemblyTypeHandle thunk, a two-argument function, instead of GetTypeInfoFromHandle.
        /// </summary>
        [Fact]
        public unsafe void UpstreamScannerOverrunsATailCallOnTheSameLayout()
        {
            var c = TypeInfoLayout();
            const int size = 0x7000;
            byte* mem = (byte*)NativeMemory.AllocZeroed(size);
            try
            {
                for (int off = 0; off < size; off += 4) *(uint*)(mem + off) = Nop;
                long bias = (long)mem;
                foreach (var kv in c.Words) *(uint*)(mem + kv.Key) = kv.Value;
                // All branches are PC-relative, so the layout works unchanged at this base.

                nint imageGetType = XrefScannerLowLevel.JumpTargets((nint)(bias + 0x1000)).First();
                Assert.Equal(bias + 0x2000, imageGetType);
                var xrefs = XrefScannerLowLevel.JumpTargets(imageGetType).ToArray();
                Assert.True(xrefs.Length > 2, "the scan should run past the tail call into the next function");
                nint upstreamChoice = xrefs.Length == 2 ? xrefs.Last() : xrefs.First();
                Assert.Equal(bias + 0x3000, upstreamChoice); // the GetAssemblyTypeHandle thunk

                long ours = Arm64HookTargets.FindGetTypeInfoFromTypeDefinitionIndex(a => *(uint*)a, bias + 0x1000);
                Assert.Equal(bias + 0x6000, ours);
            }
            finally
            {
                NativeMemory.Free(mem);
            }
        }

        /// <summary>
        /// ScriptingMethodInvoke_Hook computes "load bias + ResolveFileRelativeSymbol(...)". A missing symbol resolves
        /// to 0 (not an exception), so upstream hooked the library's base. The fix relies on exactly this 0.
        /// </summary>
        [Fact]
        public void ElfSymbolLookupReturnsZeroForAMissingSymbol()
        {
            if (!OperatingSystem.IsLinux()) return;
            string so = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location), "libSystem.Native.so");
            Type elf = typeof(ClassInjector).Assembly.GetType("Il2CppInterop.Runtime.Injection.ElfSymbolHelpers");
            var resolve = elf.GetMethod("ResolveFileRelativeSymbol", BindingFlags.Public | BindingFlags.Static);
            Assert.Equal(IntPtr.Zero, (IntPtr)resolve.Invoke(null, new object[] { so, "_Z23scripting_method_invoke18ScriptingMethodPtr18ScriptingObjectPtrR18ScriptingArgumentsP21ScriptingExceptionPtrb" }));
            Assert.NotEqual(IntPtr.Zero, (IntPtr)resolve.Invoke(null, new object[] { so, "SystemNative_Read" }));
        }

        [Fact]
        public void PatchedHookFindersExist()
        {
            Assembly runtime = typeof(ClassInjector).Assembly;
            foreach (string name in Il2CppInteropHookFinderFixes.PatchedHookTypes)
            {
                Type t = runtime.GetType(name);
                Assert.True(t != null, name);
                MethodInfo m = t.GetMethod("FindTargetMethod", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
                Assert.True(m != null && m.ReturnType == typeof(IntPtr), name);
            }

            Type elf = runtime.GetType("Il2CppInterop.Runtime.Injection.ElfSymbolHelpers");
            Assert.NotNull(elf);
            var bias = elf.GetMethod("FindLoadBias", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(bias);
            Assert.Equal(new[] { typeof(string), typeof(string).MakeByRefType() }, bias.GetParameters().Select(p => p.ParameterType));
            var resolve = elf.GetMethod("ResolveFileRelativeSymbol", BindingFlags.Public | BindingFlags.Static);
            Assert.NotNull(resolve);
            Assert.Equal(typeof(IntPtr), resolve.ReturnType);
        }
    }
}
