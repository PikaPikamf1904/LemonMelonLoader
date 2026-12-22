using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2CppInterop.Runtime;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    /// <summary>
    /// External/patches/Il2CppInterop/0001: the native struct a hook declares decides how the runtime passes it on ARM64.
    /// The calls themselves need an ARM64 game: Compat/fixtures/NativeStructs.
    /// </summary>
    public class NativeStructTests
    {
        private static readonly Type Helpers = typeof(IL2CPP).Assembly.GetType("Il2CppInterop.Runtime.Injection.TrampolineHelpers", true);

        private static Type[] Select(int size, int align, params Type[] floats)
            => (Type[])Helpers.GetMethod("SelectFields", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { size, align, floats.Length == 0 ? null : new List<Type>(floats) });

        [Fact]
        public void UpToFourEqualFloatsKeepTheirTypes()
        {
            Assert.Equal(new[] { typeof(float), typeof(float), typeof(float) }, Select(12, 4, typeof(float), typeof(float), typeof(float)));
            Assert.Equal(new[] { typeof(double), typeof(double) }, Select(16, 8, typeof(double), typeof(double)));
        }

        [Fact]
        public void OtherStructsUseIntegersOnly()
        {
            Assert.All(Select(20, 4, Enumerable.Repeat(typeof(float), 5).ToArray()), t => Assert.Equal(typeof(int), t));
            Assert.All(Select(16, 8, typeof(float), typeof(double)), t => Assert.Equal(typeof(long), t));
            // two floats with a gap, as an explicit layout can have
            Assert.All(Select(16, 4, typeof(float), typeof(float)), t => Assert.Equal(typeof(int), t));
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(8, 8)]
        [InlineData(12, 4)]
        [InlineData(16, 8)]
        [InlineData(72, 8)]
        [InlineData(6, 2)]
        [InlineData(7, 4)] // packed: must not grow
        [InlineData(32, 16)]
        public void SizeIsExact(int size, int align)
            => Assert.Equal(size, Select(size, align).Sum(t => System.Runtime.InteropServices.Marshal.SizeOf(t)));

        [Fact]
        public void StructsByValueOnlyOnArm64()
            => Assert.Equal(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64,
                (bool)Helpers.GetField("StructsByValue", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null));

        [Theory]
        [InlineData(16, 8, 16)]
        [InlineData(17, 8, 24)] // a reference after a bool
        [InlineData(17, 1, 17)]
        [InlineData(18, 4, 20)]
        public void InjectedFieldsAreAligned(int offset, int align, int expected)
            => Assert.Equal(expected, (int)typeof(Il2CppInterop.Runtime.Injection.ClassInjector)
                .GetMethod("AlignUp", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { offset, align }));
    }
}
