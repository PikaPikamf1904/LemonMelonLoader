#if NET6_0_OR_GREATER
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MelonLoader.InternalUtils
{
    /// <summary>
    /// Records that the generated assemblies were checked and are complete, so that the next launch can skip loading the
    /// assembly generator and asking its web service. It holds only for the same game library, generator, loader, Unity
    /// version and set of generated files, and only for a while, because the web service can change its answer.
    /// </summary>
    internal static class GenerationStamp
    {
        internal const string FileName = "UpToDate.txt";
        private const string Header = "LemonLoader generation stamp 1";

        /// <summary>Null when nothing has to be done, otherwise why the generator has to check.</summary>
        internal static string Read(string generatorFolder, string assembliesFolder, string unityVersion, DateTime now)
        {
            string path = Path.Combine(generatorFolder, FileName);
            if (!File.Exists(path)) return "no stamp";

            string[] lines = File.ReadAllLines(path);
            if (lines.Length != 6 || lines[0] != Header) return "unknown stamp";
            if (!DateTime.TryParseExact(lines[1], "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var written)
                || !double.TryParse(lines[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double hours))
                return "unreadable stamp";
            if (now < written || now - written > TimeSpan.FromHours(hours)) return "stamp expired";
            if (lines[3] != Identity(generatorFolder, assembliesFolder, unityVersion)) return "loader or generated files changed";
            // The folder's name changes with each installation. The hash also catches a library replaced in place.
            if (!File.Exists(lines[4]) || HashFile(lines[4]) != lines[5]) return "game library changed";
            return null;
        }

        internal static void Write(string generatorFolder, string assembliesFolder, string unityVersion, string gameLibrary, DateTime now, TimeSpan validity)
        {
            string path = Path.Combine(generatorFolder, FileName), temporary = path + ".tmp";
            File.WriteAllLines(temporary, new[]
            {
                Header, now.ToString("o", CultureInfo.InvariantCulture), validity.TotalHours.ToString(CultureInfo.InvariantCulture),
                Identity(generatorFolder, assembliesFolder, unityVersion), gameLibrary, HashFile(gameLibrary)
            });
            File.Move(temporary, path, true); // never a half-written stamp
        }

        /// <summary>Whether there is no finished result for this game library: another hash, or the files are gone.</summary>
        internal static bool IsMissing(string savedHash, string currentHash, string assembliesFolder)
            => string.IsNullOrEmpty(savedHash) || savedHash != currentHash || Files(assembliesFolder).Length == 0;

        internal static void Delete(string generatorFolder) => File.Delete(Path.Combine(generatorFolder, FileName));

        private static string Identity(string generatorFolder, string assembliesFolder, string unityVersion)
        {
            var text = new StringBuilder();
            text.Append(typeof(GenerationStamp).Module.ModuleVersionId).Append('|').Append(unityVersion).Append('|');
            foreach (string file in Files(generatorFolder)) text.Append(Path.GetFileName(file)).Append(':').Append(HashFile(file)).Append('|');
            string[] assemblies = Files(assembliesFolder);
            if (assemblies.Length == 0) return Guid.NewGuid().ToString(); // never matches
            foreach (string file in assemblies) text.Append(Path.GetFileName(file)).Append(':').Append(new FileInfo(file).Length).Append('|');
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }

        private static string[] Files(string folder)
            => Directory.Exists(folder) ? Directory.GetFiles(folder, "*.dll").OrderBy(f => f, StringComparer.Ordinal).ToArray() : Array.Empty<string>();

        private static string HashFile(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 17); // game libraries have 100 MB and more
            for (int read; (read = stream.Read(buffer, 0, buffer.Length)) > 0;) sha.AppendData(buffer, 0, read);
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            return Convert.ToHexString(sha.GetHashAndReset());
        }
    }
}
#endif
