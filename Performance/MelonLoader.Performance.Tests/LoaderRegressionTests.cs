using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    // Synthetic Melon types: only their method tables are inspected, they are never instantiated.
    public class NoCallbacksMod : MelonMod { }
    public class UpdateOnlyMod : MelonMod { public override void OnUpdate() { } }
    public class InheritsUpdateMod : UpdateOnlyMod { }
    public class GuiAndFixedPlugin : MelonPlugin
    {
        public override void OnGUI() { }
        public override void OnFixedUpdate() { }
    }
    public class HidesUpdateMod : MelonMod { public new void OnUpdate() { } }
    public class SealedLateMod : MelonMod { public sealed override void OnLateUpdate() { } }

    public class MelonCallbackFilterTests
    {
        private static readonly Type Filter = typeof(MelonMod).Assembly.GetType("MelonLoader.MelonCallbackFilter", true);

        private static bool IsOverridden(Type t, string name)
            => (bool)Filter.GetMethod("IsOverridden", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { t, name });

        [Theory]
        [InlineData(typeof(NoCallbacksMod), "OnUpdate", false)]
        [InlineData(typeof(NoCallbacksMod), "OnGUI", false)]
        [InlineData(typeof(UpdateOnlyMod), "OnUpdate", true)]
        [InlineData(typeof(UpdateOnlyMod), "OnLateUpdate", false)]
        [InlineData(typeof(InheritsUpdateMod), "OnUpdate", true)]
        [InlineData(typeof(GuiAndFixedPlugin), "OnGUI", true)]
        [InlineData(typeof(GuiAndFixedPlugin), "OnFixedUpdate", true)]
        [InlineData(typeof(GuiAndFixedPlugin), "OnUpdate", false)]
        [InlineData(typeof(HidesUpdateMod), "OnUpdate", false)]
        [InlineData(typeof(SealedLateMod), "OnLateUpdate", true)]
        public void DetectsOverrides(Type type, string method, bool expected)
            => Assert.Equal(expected, IsOverridden(type, method));

        [Fact]
        public void NullTypeFallsBackToSubscribing() => Assert.True(IsOverridden(null, "OnUpdate"));
    }

    public class LaunchOptionParsingTests
    {
        // MelonLaunchOptions is static and process-wide, so run all parse cases in one test.
        [Fact]
        public void ArgumentsWithValuesAreParsed()
        {
            var t = typeof(MelonLaunchOptions);
            t.GetField("_cmd", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, new[]
            {
                "game.exe",
                "--melonloader.maxlogs", "7",
                "--melonloader.maxwarnings=3",
                "--melonloader.debug",
                "--melonloader.legacyframecallbacks",
                "--melonloader.agfregex", "--not-a-value",
                "--custom.flag=abc=def",
                "-custom.other", "v",
                "plainarg",
                "plainarg",
            });
            MelonLaunchOptions.ExternalArguments.Clear();
            MelonLaunchOptions.InternalArguments.Clear();
            t.GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);

            Assert.Equal(7, MelonLaunchOptions.Logger.MaxLogs);
            Assert.Equal(3, MelonLaunchOptions.Logger.MaxWarnings);
            Assert.True(MelonLaunchOptions.Core.IsDebug);
            Assert.True(MelonLaunchOptions.Core.LegacyFrameCallbacks);
            Assert.Null(MelonLaunchOptions.Il2CppAssemblyGenerator.ForceRegex);

            var ext = MelonLaunchOptions.ExternalArguments;
            Assert.True(ext.ContainsKey("melonloader.agfregex"));
            Assert.Null(ext["melonloader.agfregex"]);
            Assert.True(ext.ContainsKey("not-a-value"));
            Assert.Equal("abc=def", ext["custom.flag"]);
            Assert.Equal("v", ext["custom.other"]);
            Assert.True(ext.ContainsKey("plainarg")); // duplicate plain args no longer throw
            Assert.False(ext.ContainsKey("7"));       // consumed as a value, not re-parsed

            Assert.Equal("7", MelonLaunchOptions.InternalArguments["melonloader.maxlogs"]);

            // Android has no command line, so options come from a file. A missing file changes nothing.
            string file = System.IO.Path.GetTempFileName();
            System.IO.File.WriteAllText(file, "\uFEFF# comment\r\n\r\n--melonloader.maxlogs=5\r\n --melonloader.agfalwayscheck \n");
            t.GetMethod("AddFile", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { file + ".missing" });
            Assert.Equal(13, MelonLaunchOptions.CommandLineArgs.Length); // as given above
            t.GetMethod("AddFile", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { file });
            System.IO.File.Delete(file);
            t.GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            Assert.Equal(5, MelonLaunchOptions.Logger.MaxLogs);
            Assert.True(MelonLaunchOptions.Il2CppAssemblyGenerator.AlwaysCheck);
            t.GetNestedType("Il2CppAssemblyGenerator").GetProperty("AlwaysCheck").SetValue(null, false);

            // Reset the process-wide flag so other tests see defaults.
            t.GetNestedType("Core").GetProperty("LegacyFrameCallbacks").SetValue(null, false);
        }
    }
}
