using MelonLoader.Installer.Core;

// Usage: PatchDriver <workdir> <package> <unityVersion>
// Expects <workdir>/in/{target.apk,lemon-data.zip,unity-deps.zip}; writes <workdir>/out/base.apk.
// The Unity version is passed explicitly because the installer's own detection cannot read Unity 6 data streams.
class ConsoleLogger : IPatchLogger { public void Log(string m) => Console.WriteLine(m); }
class Program
{
    static int Main(string[] a)
    {
        if (a.Length != 3) { Console.Error.WriteLine("usage: PatchDriver <workdir> <package> <unityVersion>"); return 2; }
        string b = a[0];
        Directory.CreateDirectory(Path.Combine(b, "out"));
        var args = new PatchArguments(Path.Combine(b, "in/target.apk"), "", [], Path.Combine(b, "out"),
            Path.Combine(b, "tmp"), Path.Combine(b, "in/lemon-data.zip"), Path.Combine(b, "in/unity-deps.zip"),
            AssetRipper.Primitives.UnityVersion.Parse(a[2]), a[1], false);
        return new Patcher(args, new ConsoleLogger()).Run() ? 0 : 1;
    }
}
