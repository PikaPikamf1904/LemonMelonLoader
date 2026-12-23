// SplitApp IN.apk OUT_DIR: turns a test APK into base.apk + split_config.arm64_v8a.apk, laid out as Google Play delivers apps.
using System.IO.Compression;
using QuestPatcher.Axml;
using var source = ZipFile.OpenRead(args[0]);
using var app = ZipFile.Open(Path.Combine(args[1], "base.apk"), ZipArchiveMode.Create);
using var libraries = ZipFile.Open(Path.Combine(args[1], "split_config.arm64_v8a.apk"), ZipArchiveMode.Create);
foreach (var entry in source.Entries)
{
    if (entry.Name.Length == 0) continue;
    var target = entry.FullName.StartsWith("lib/") ? libraries : app;
    using (var from = entry.Open()) using (var to = target.CreateEntry(entry.FullName, entry.CompressedLength == entry.Length ? CompressionLevel.NoCompression : CompressionLevel.Fastest).Open()) from.CopyTo(to);
    if (entry.FullName != "AndroidManifest.xml") continue;
    var memory = new MemoryStream(); using (var from = entry.Open()) from.CopyTo(memory); memory.Position = 0;
    var manifest = AxmlLoader.LoadDocument(memory);
    manifest.Attributes.Add(new AxmlAttribute("split", null, null, "config.arm64_v8a"));
    var application = manifest.Children.Single(c => c.Name == "application");
    application.Children.Clear(); manifest.Children.RemoveAll(c => c != application);
    var saved = new MemoryStream(); AxmlSaver.SaveDocument(saved, manifest); saved.Position = 0;
    using var split = libraries.CreateEntry("AndroidManifest.xml").Open(); saved.CopyTo(split);
}
