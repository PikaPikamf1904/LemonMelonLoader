using System;
using System.Globalization;
using System.IO;
using MelonLoader.Performance.Diagnostics;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    public class SessionRecorderTests
    {
        private static readonly SessionSample Sample = new(1.25, 1000, 200, 30, 4, 2);

        [Fact]
        public void WritesFramesAndSamplesInAnyCulture()
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // decimal comma
                var text = new StringWriter();
                var recorder = new SessionRecorder(text, "map 1\nround 200");
                recorder.Record(16.6667);
                recorder.Record(double.NaN);
                recorder.Record(-1);
                recorder.Record(33.3);
                recorder.Flush(5.04, Sample);
                Assert.Equal("# lemon-session 1\n# label map 1 round 200\nf,16.667\nf,33.300\ns,5.0,1.250,1000,200,30,4,2\n", text.ToString());
            }
            finally { CultureInfo.CurrentCulture = culture; }
        }

        [Fact]
        public void MarksLostFrames()
        {
            var text = new StringWriter();
            var recorder = new SessionRecorder(text, "", maxFramesPerFlush: 2);
            for (var i = 0; i < 3; i++) recorder.Record(16);
            recorder.Flush(1, Sample);
            Assert.Equal(1, recorder.Dropped);
            Assert.Contains("# dropped\n", text.ToString());
        }

        [Fact]
        public void RecordDoesNotAllocate()
        {
            var recorder = new SessionRecorder(TextWriter.Null, "", 100_000);
            recorder.Record(16);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 50_000; i++) recorder.Record(16.6);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        [Fact]
        public void FlushDoesNotAllocate()
        {
            var recorder = new SessionRecorder(TextWriter.Null, "", 1000);
            recorder.Record(16); recorder.Flush(1, Sample);
            for (var i = 0; i < 1000; i++) recorder.Record(16.6);
            var before = GC.GetAllocatedBytesForCurrentThread();
            recorder.Flush(2, Sample);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    // BTD Mod Helper reaches these non-public loader members by reflection (BloonsMod.cs, MelonMain.cs). If one of them
    // changes, every mod built on it breaks at startup.
    public class ModHelperContractTests
    {
        [Theory]
        [InlineData(typeof(MelonAssembly), "HarmonyDontPatchAll")]
        [InlineData(typeof(MelonBase), "Registered")]
        public void SettersUsedByModHelperExist(Type type, string property)
            => Assert.NotNull(type.GetProperty(property)?.GetSetMethod(true));

        [Fact]
        public void AndroidPlatformValueExists()
            => Assert.True(Enum.IsDefined(MelonPlatformAttribute.CompatiblePlatforms.ANDROID));

        [Theory]
        [InlineData("Newtonsoft.Json")]
        [InlineData("UnityEngine.Il2CppAssetBundleManager")]
        [InlineData("UnityEngine.Il2CppImageConversionManager")]
        public void LibrariesModsReferenceAreShipped(string name)
            => Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, name + ".dll")));
    }
}
