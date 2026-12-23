using System;
using System.IO;
using System.Text;
using MelonLoader.InternalUtils;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    // Game-specific mods ([MelonGame("Ninja Kiwi", "BloonsTD6")]) are only checked when the loader knows the names.
    public class GameInfoTests
    {
        private static byte[] Settings(params byte[][] strings)
        {
            var stream = new MemoryStream();
            stream.Write(new byte[36]);
            foreach (var text in strings)
            {
                stream.Write(BitConverter.GetBytes(text.Length));
                stream.Write(text);
                while (stream.Length % 4 != 0) stream.WriteByte(0);
            }
            stream.Write(new byte[64]);
            return stream.ToArray();
        }

        [Theory]
        [InlineData("MyCompany", "NeonDrop")]
        [InlineData("Ninja Kiwi", "BloonsTD6")]
        [InlineData("Åäö", "日本語")]
        [InlineData("1234", "12345678")]
        public void ReadsNames(string company, string product)
        {
            Assert.True(UnityInformationHandler.TryReadPlayerSettingsNames(
                Settings(Encoding.UTF8.GetBytes(company), Encoding.UTF8.GetBytes(product)), out var c, out var p));
            Assert.Equal((company, product), (c, p));
        }

        [Fact]
        public void RefusesDataWithAnotherLayout()
        {
            var name = Encoding.UTF8.GetBytes("Company");
            Assert.False(UnityInformationHandler.TryReadPlayerSettingsNames(Array.Empty<byte>(), out _, out _));
            Assert.False(UnityInformationHandler.TryReadPlayerSettingsNames(new byte[200], out _, out _));
            Assert.False(UnityInformationHandler.TryReadPlayerSettingsNames(Settings(name, new byte[] { 0xFF, 0xFE }), out _, out _));
            Assert.False(UnityInformationHandler.TryReadPlayerSettingsNames(Settings(name, new byte[] { 1, 2, 3 }), out _, out _));
            var huge = Settings(name, name);
            huge[39] = 0x7F; // a length far past the end
            Assert.False(UnityInformationHandler.TryReadPlayerSettingsNames(huge, out _, out _));
        }
    }
}
