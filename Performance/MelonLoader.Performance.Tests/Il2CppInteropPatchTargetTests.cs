using System;
using System.Reflection;
using AsmResolver.DotNet;
using Il2CppInterop.Generator.Contexts;
using Il2CppInterop.Generator.Extensions;
using Il2CppInterop.HarmonySupport;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    /// <summary>
    /// MelonLoader/Fixes/Il2CppInteropFixes.cs patches Il2CppInterop internals by reflection. If a dependency bump
    /// renames or re-signatures one of them, the fix is silently skipped at runtime on device. These tests repeat the
    /// same lookups on the host so such a bump fails here instead.
    /// </summary>
    public class Il2CppInteropPatchTargetTests
    {
        private const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags PS = BindingFlags.Public | BindingFlags.Static;

        [Theory]
        [InlineData("SystemTypeFromIl2CppType")]
        [InlineData("GetIl2CppTypeFullName")]
        [InlineData("RewriteType")]
        [InlineData("IsTypeSupported")]
        [InlineData("ConvertMethodInfo")]
        public void ClassInjectorPrivateTargetsExist(string name)
            => Assert.NotNull(typeof(ClassInjector).GetMethod(name, NS));

        [Fact]
        public void RuntimeTargetsExist()
        {
            Assert.NotNull(typeof(ClassInjector).GetMethod("RegisterTypeInIl2Cpp", PS, new[] { typeof(Type), typeof(RegisterTypeOptions) }));
            Assert.NotNull(typeof(ILGeneratorEx).GetMethod("EmitObjectToPointer", PS));

            var helpers = typeof(ClassInjector).Assembly.GetType("Il2CppInterop.Runtime.Injection.InjectorHelpers");
            Assert.NotNull(helpers);
            Assert.NotNull(helpers.GetMethod("AddTypeToLookup", NS, new[] { typeof(Type), typeof(IntPtr) }));

            var patcher = typeof(HarmonySupport).Assembly.GetType("Il2CppInterop.HarmonySupport.Il2CppDetourMethodPatcher");
            Assert.NotNull(patcher);
            Assert.NotNull(patcher.GetMethod("ReportException", NS));
            GC.KeepAlive(typeof(IL2CPP));
        }

        [Fact]
        public void GeneratorTargetsExistWithExpectedParameterTypes()
        {
            var ctx = typeof(RewriteGlobalContext);
            var add = ctx.GetMethod("AddAssemblyContext", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(add);
            Assert.Equal(typeof(AssemblyRewriteContext), add.GetParameters()[1].ParameterType);

            Assert.NotNull(ctx.GetMethod("Dispose", BindingFlags.Public | BindingFlags.Instance));

            var getAsm = ctx.GetMethod("GetNewAssemblyForOriginal", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(getAsm);
            Assert.Equal(typeof(AssemblyDefinition), getAsm.GetParameters()[0].ParameterType);

            var tryType = ctx.GetMethod("TryGetNewTypeForOriginal", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(tryType);
            Assert.Equal(typeof(TypeDefinition), tryType.GetParameters()[0].ParameterType);
        }
    }
}
