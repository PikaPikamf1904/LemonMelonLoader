using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Common.XrefScans;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    /// <summary>The scan behind CallerCount, UsedBy and XrefScan, on synthetic AArch64 code.</summary>
    public class XrefScanTests
    {
        private const uint Nop = 0xD503201F, Ret = 0xD65F03C0, Movi = 0x4F000400, MrsTpidr = 0xD53BD048, BlrX8 = 0xD63F0100, BrX16 = 0xD61F0200;
        private static uint B(int from, int to) => 0x14000000u | (uint)((to - from) & 0x03FFFFFF);
        private static uint BL(int from, int to) => 0x94000000u | (uint)((to - from) & 0x03FFFFFF);
        private static uint Cbz(int from, int to) => 0xB4000000u | (uint)(((to - from) & 0x7FFFF) << 5);

        /// <summary>Targets of the calls and jumps out of the code, as instruction indices.</summary>
        private static unsafe long[] Scan(uint[] code, int knownLength)
        {
            var scan = typeof(XrefScanner).GetMethod("XrefScanWholeMethod", BindingFlags.NonPublic | BindingFlags.Static)!;
            IntPtr memory = Marshal.AllocHGlobal(code.Length * 4);
            try
            {
                MemoryMarshal.AsBytes(code.AsSpan()).CopyTo(new Span<byte>((void*)memory, code.Length * 4));
                return ((IEnumerable)scan.Invoke(null, new object[] { memory, knownLength * 4 })!).Cast<XrefInstance>()
                    .Select(x => ((long)x.Pointer - (long)memory) / 4).ToArray();
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        [Fact]
        public void CallsAfterVectorAndSystemInstructionsAreFound()
            => Assert.Equal(new long[] { 100, 200, 300 }, Scan(new[] { BL(0, 100), Movi, BL(2, 200), MrsTpidr, B(4, 300) }, 5));

        [Fact]
        public void CallsAfterAnEarlyReturnAreFound()
            => Assert.Equal(new long[] { 100 }, Scan(new[] { Cbz(0, 2), Ret, BL(2, 100), Ret }, 4));

        [Fact]
        public void OnlyOtherMethodsAndRecursionCount()
            => Assert.Equal(new long[] { 0, 100 }, Scan(new[] { Cbz(0, 3), BlrX8, B(2, 4), BL(3, 0), BL(4, 100), BrX16 }, 6));

        [Fact]
        public void CodeBehindTheMethodIsNotTakenForIt()
        {
            // The next known method is far away: what lies between belongs to generic instances.
            var code = Enumerable.Repeat(Nop, 5000).ToArray();
            code[0] = Cbz(0, 3); code[1] = BL(1, 9000); code[2] = Ret; code[3] = BL(3, 9001); code[4] = Ret;
            code[6] = BL(6, 9002); code[7] = Ret;
            Assert.Equal(new long[] { 9000, 9001 }, Scan(code, code.Length));
        }
    }
}
