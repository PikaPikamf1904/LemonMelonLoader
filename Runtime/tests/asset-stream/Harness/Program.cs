// Reads Java streams with the loader's APKAssetStream on a desktop Java VM. Android's AssetManager is not involved.
// Usage: Harness <libjvm.so> <large file>
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using JNISharp.NativeInterface;
using MelonLoader.Utils;

int failed = 0;
void Check(string name, bool ok) { Console.WriteLine((ok ? "ok: " : "FAIL: ") + name); if (!ok) failed++; }
Vm.Start(args[0]);

JObject New(string type, string signature, params JValue[] values)
{
    JClass c = JNI.FindClass(type);
    return JNI.NewObject<JObject>(c, JNI.GetMethodID(c, "<init>", signature), values);
}
JObject Bytes(int count, int first)
{
    JArray<sbyte> array = JNI.NewArray<sbyte>(count);
    for (int i = 0; i < count; i++) array[i] = (sbyte)(first + i);
    return New("java/io/ByteArrayInputStream", "([B)V", new JValue(array));
}
// Two parts: available() counts only the first one, and a read never crosses the border.
JObject Parts() => New("java/io/SequenceInputStream", "(Ljava/io/InputStream;Ljava/io/InputStream;)V", new JValue(Bytes(100, 0)), new JValue(Bytes(156, 100)));
byte[] expected = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
// No null reference may happen here: it is a signal, which the Java VM takes for its own crash.
byte[] ReadAll(Stream s) => typeof(APKAssetManager).GetMethod("ReadAll", BindingFlags.NonPublic | BindingFlags.Static) is { } m ? (byte[])m.Invoke(null, [s])! : [];

using (var s = new APKAssetManager.APKAssetStream(Parts())) Check("a stream that delivers its data in pieces is read completely", ReadAll(s).SequenceEqual(expected));
using (var s = new APKAssetManager.APKAssetStream(Bytes(256, 0)))
{
    byte[] buffer = Enumerable.Repeat((byte)0xEE, 40).ToArray();
    Check("reads go to the given offset and nowhere else", s.Read(buffer, 10, 20) == 20 && buffer.Skip(10).Take(20).SequenceEqual(expected.Take(20)) && buffer.Take(10).Concat(buffer.Skip(30)).All(b => b == 0xEE));
    Check("the position follows", s.Position == 20);
    s.Position = 0;
    Check("and can be set back to the start", s.Position == 0 && s.ReadByte() == 0);
}
using (var s = new APKAssetManager.APKAssetStream(Bytes(5, 0)))
{
    byte[] buffer = Enumerable.Repeat((byte)0xEE, 8).ToArray();
    Check("a short read leaves the rest of the buffer alone", s.Read(buffer, 0, 8) == 5 && buffer.Skip(5).All(b => b == 0xEE));
    Check("the end is 0 bytes, not -1", s.Read(buffer, 0, 8) == 0 && s.Position == 5);
}
JObject java = New("java/io/BufferedInputStream", "(Ljava/io/InputStream;)V", new JValue(Bytes(10, 0)));
var closed = new APKAssetManager.APKAssetStream(JNI.NewGlobalRef<JObject>(java));
JNI.CallVoidMethod(java, JNI.GetMethodID(JNI.GetObjectClass(java), "close", "()V"));
try { closed.Read(new byte[4], 0, 4); Check("a failed read is an error, not the end of the file", false); }
catch (IOException) { Check("a failed read is an error, not the end of the file", !JNI.ExceptionCheck()); }

JObject file = New("java/io/FileInputStream", "(Ljava/lang/String;)V", new JValue(JNI.NewString(args[1])));
JObject channel = JNI.CallObjectMethod<JObject>(file, JNI.GetMethodID(JNI.GetObjectClass(file), "getChannel", "()Ljava/nio/channels/FileChannel;"));
var watch = Stopwatch.StartNew(); long before = GC.GetTotalAllocatedBytes();
Stream large = new APKAssetManager.APKAssetStream(file);
byte[] content = ReadAll(large);
Console.WriteLine($"{content.Length >> 20} MB in {watch.ElapsedMilliseconds} ms, {(GC.GetTotalAllocatedBytes() - before) >> 20} MB allocated (desktop Java VM, not Android)");
Check("a large file is identical", content.AsSpan().SequenceEqual(File.ReadAllBytes(args[1])));
large.Close(); large.Dispose();
Check("Close closes the Java stream, twice is harmless", !JNI.CallMethod<bool>(channel, JNI.GetMethodID(JNI.GetObjectClass(channel), "isOpen", "()Z")));

Console.WriteLine($"asset-stream: failed={failed}");
Console.Out.Flush();
Environment.Exit(failed == 0 ? 0 : 1);

static unsafe class Vm
{
    [StructLayout(LayoutKind.Sequential)] struct InitArgs { public int Version, Options; public Option* List; public byte IgnoreUnknown; }
    [StructLayout(LayoutKind.Sequential)] struct Option { public IntPtr Text, Extra; }
    public static void Start(string library)
    {
        // Xrs: leave the signals to .NET. Xcheck:jni: complain about wrong JNI use.
        string[] texts = ["-Xrs", "-Xcheck:jni", "-Xmx256m"];
        Option* list = stackalloc Option[texts.Length];
        for (int i = 0; i < texts.Length; i++) list[i] = new Option { Text = Marshal.StringToHGlobalAnsi(texts[i]) };
        var init = new InitArgs { Version = 0x00010006, Options = texts.Length, List = list };
        IntPtr vm, env;
        int result = ((delegate* unmanaged<IntPtr*, IntPtr*, InitArgs*, int>)NativeLibrary.GetExport(NativeLibrary.Load(library), "JNI_CreateJavaVM"))(&vm, &env, &init);
        if (result != 0) throw new Exception("JNI_CreateJavaVM: " + result);
        JNI.Initialize(vm);
    }
}
