using System;
using System.IO;
using MelonLoader.InternalUtils;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    public sealed class GenerationStampTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("stamp").FullName;
        private readonly DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        private string Generator => Path.Combine(_root, "generator");
        private string Assemblies => Path.Combine(_root, "assemblies");
        private string Game => Path.Combine(_root, "libil2cpp.so");

        public GenerationStampTests()
        {
            Directory.CreateDirectory(Generator); Directory.CreateDirectory(Assemblies);
            File.WriteAllText(Path.Combine(Generator, "Generator.dll"), "generator 1");
            File.WriteAllText(Path.Combine(Assemblies, "Assembly-CSharp.dll"), "assembly");
            File.WriteAllBytes(Game, new byte[300_000]);
            GenerationStamp.Write(Generator, Assemblies, "6000.4.2f1", Game, _now, TimeSpan.FromDays(7));
        }

        public void Dispose() => Directory.Delete(_root, true);

        private string Read(string unity = "6000.4.2f1", double days = 1) => GenerationStamp.Read(Generator, Assemblies, unity, _now.AddDays(days));

        [Fact] public void UnchangedGameIsUpToDate() => Assert.Null(Read());
        [Fact] public void ExpiresSoThatTheWebServiceIsAskedAgain() => Assert.Equal("stamp expired", Read(days: 7.01));
        [Fact] public void ClockSetBackExpires() => Assert.Equal("stamp expired", Read(days: -1));
        [Fact] public void OtherUnityVersion() => Assert.NotNull(Read("6000.4.3f1"));

        [Fact]
        public void ResultIsMissingWithoutMatchingHashOrWithoutFiles()
        {
            Assert.False(GenerationStamp.IsMissing("a", "a", Assemblies));
            Assert.True(GenerationStamp.IsMissing(null, "a", Assemblies)); // also what an interrupted generation leaves
            Assert.True(GenerationStamp.IsMissing("b", "a", Assemblies));
            File.Delete(Path.Combine(Assemblies, "Assembly-CSharp.dll"));
            Assert.True(GenerationStamp.IsMissing("a", "a", Assemblies));
            Assert.True(GenerationStamp.IsMissing("a", "a", Path.Combine(_root, "nowhere")));
        }

        [Fact]
        public void GameLibraryReplacedInPlaceWithTheSameSize()
        {
            var bytes = File.ReadAllBytes(Game); bytes[299_999] = 1; File.WriteAllBytes(Game, bytes);
            Assert.Equal("game library changed", Read());
        }

        [Fact] public void GameReinstalledElsewhere() { File.Delete(Game); Assert.Equal("game library changed", Read()); }
        [Fact] public void GeneratorUpdated() { File.WriteAllText(Path.Combine(Generator, "Generator.dll"), "generator 2"); Assert.NotNull(Read()); }
        [Fact] public void GeneratedFileTruncated() { File.WriteAllText(Path.Combine(Assemblies, "Assembly-CSharp.dll"), "asse"); Assert.NotNull(Read()); }
        [Fact] public void GeneratedFileMissing() { File.Delete(Path.Combine(Assemblies, "Assembly-CSharp.dll")); Assert.NotNull(Read()); }

        [Fact]
        public void EmptyAssembliesNeverCountAsUpToDate()
        {
            File.Delete(Path.Combine(Assemblies, "Assembly-CSharp.dll"));
            GenerationStamp.Write(Generator, Assemblies, "6000.4.2f1", Game, _now, TimeSpan.FromDays(7));
            Assert.NotNull(Read());
        }

        [Theory]
        [InlineData("")]
        [InlineData("garbage")]
        [InlineData("LemonLoader generation stamp 1\nx\ny\nz\na\nb")]
        public void DamagedStampIsRefused(string text)
        {
            File.WriteAllText(Path.Combine(Generator, GenerationStamp.FileName), text);
            Assert.NotNull(Read());
        }

        [Fact] public void DeletedStampIsRefused() { GenerationStamp.Delete(Generator); Assert.Equal("no stamp", Read()); GenerationStamp.Delete(Generator); }
    }
}
