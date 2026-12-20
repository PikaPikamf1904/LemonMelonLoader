using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;

// Exercises the Harmony/MonoMod paths MelonLoader uses at startup. Exit code = number of failures.
static class Program
{
    static int failures;
    static void Check(string name, Func<bool> body)
    {
        try { bool ok = body(); Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) failures++; }
        catch (Exception e) { failures++; Console.WriteLine($"FAIL {name}: {e.GetType().Name}: {e.Message}"); for (var i = e.InnerException; i != null; i = i.InnerException) Console.WriteLine($"     inner {i.GetType().Name}: {i.Message}"); Console.WriteLine(e.StackTrace?.Split('\n').Take(4).Aggregate("", (a, l) => a + "     " + l.Trim() + "\n")); }
    }

    static int Main()
    {
        Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; Mono: {Type.GetType("Mono.RuntimeStructs") != null}; arch {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine($"LocalBuilder abstract: {typeof(LocalBuilder).IsAbstract}; RuntimeLocalBuilder: {Type.GetType("System.Reflection.Emit.RuntimeLocalBuilder")?.AssemblyQualifiedName ?? "none"}");
        Console.WriteLine($"PlatformDetection: {PlatformDetection.Runtime} {PlatformDetection.RuntimeVersion} {PlatformDetection.Architecture} {PlatformDetection.OS}; DMD dynamic IL available: {DynamicMethodDefinition.IsDynamicILAvailable}");

        Check("CecilILGenerator.DeclareLocal (MonoMod)", () =>
        {
            using var dmd = new DynamicMethodDefinition("t", typeof(int), Type.EmptyTypes);
            var il = dmd.GetILGenerator();
            var loc = il.DeclareLocal(typeof(int));
            var pinned = il.DeclareLocal(typeof(object), true);
            il.Emit(OpCodes.Ldc_I4, 41); il.Emit(OpCodes.Stloc, loc); il.Emit(OpCodes.Ldloc, loc); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Ret);
            var m = dmd.Generate();
            return loc.LocalIndex == 0 && pinned.LocalIndex == 1 && pinned.IsPinned && loc.LocalType == typeof(int) && (int)m.Invoke(null, null) == 42;
        });

        var h = new Harmony("lemonloader.emitharness");
        Check("Harmony prefix+postfix on method with locals", () =>
        {
            h.Patch(typeof(Target).GetMethod(nameof(Target.WithLocals)), new HarmonyMethod(typeof(Patches).GetMethod(nameof(Patches.Prefix))), new HarmonyMethod(typeof(Patches).GetMethod(nameof(Patches.Postfix))));
            return Target.WithLocals(5) == (5 * 2 + 1) * 10 + 7 && Patches.PrefixRan;
        });
        Check("Harmony skipping prefix (bool return)", () =>
        {
            h.Patch(typeof(Target).GetMethod(nameof(Target.Skipped)), new HarmonyMethod(typeof(Patches).GetMethod(nameof(Patches.SkipPrefix))));
            return Target.Skipped() == 99;
        });
        Check("Harmony transpiler with DeclareLocal", () =>
        {
            h.Patch(typeof(Target).GetMethod(nameof(Target.Transpiled)), transpiler: new HarmonyMethod(typeof(Patches).GetMethod(nameof(Patches.Transpiler))));
            return Target.Transpiled(3) == 300;
        });
        Check("Harmony finalizer", () =>
        {
            h.Patch(typeof(Target).GetMethod(nameof(Target.Throws)), finalizer: new HarmonyMethod(typeof(Patches).GetMethod(nameof(Patches.Finalizer))));
            return Target.Throws() == -1;
        });
        Check("Harmony unpatch restores original", () =>
        {
            h.Unpatch(typeof(Target).GetMethod(nameof(Target.Skipped)), HarmonyPatchType.All, h.Id);
            return Target.Skipped() == 1;
        });
        Check("MonoMod Hook (managed detour)", () =>
        {
            using var hook = new Hook(typeof(Target).GetMethod(nameof(Target.Hooked)), (Func<Func<int, int>, int, int>)((orig, x) => orig(x) + 1000));
            int a = Target.Hooked(1);
            hook.Dispose();
            return a == 1001 && Target.Hooked(1) == 1;
        });
        Check("MonoMod ILHook", () =>
        {
            using var ilh = new ILHook(typeof(Target).GetMethod(nameof(Target.IlHooked)), ctx => { var c = new ILCursor(ctx); c.GotoNext(i => i.MatchLdcI4(5)); c.Next.OpCode = Mono.Cecil.Cil.OpCodes.Ldc_I4; c.Next.Operand = 6; });
            return Target.IlHooked() == 6;
        });
        Check("MonoMod NativeHook on a native export", () =>
        {
            var lib = System.Runtime.InteropServices.NativeLibrary.Load("libSystem.Native.so", typeof(object).Assembly, null);
            IntPtr fn = System.Runtime.InteropServices.NativeLibrary.GetExport(lib, "SystemNative_GetPid");
            int real = Environment.ProcessId;
            using var nh = new NativeHook(fn, (GetPidHook)((orig) => orig() + 1));
            int hooked = NativeGetPid.Call(fn);
            nh.Dispose();
            return hooked == real + 1 && NativeGetPid.Call(fn) == real;
        });
        Check("DMD Emit DynamicMethod generator (explicit)", () =>
        {
            using var dmd = new DynamicMethodDefinition(typeof(Target).GetMethod(nameof(Target.WithLocalsOriginal)));
            var m = DMDEmitDynamicMethodGenerator.Generate(dmd, null);
            return (int)m.Invoke(null, new object[] { 2 }) == 5;
        });
        Check("Harmony patch of a method that calls an init accessor (modreq IsExternalInit)", () =>
        {
            h.Patch(typeof(Target).GetMethod(nameof(Target.UsesInit)), new HarmonyMethod(typeof(Patches).GetMethod(nameof(Patches.Prefix2))));
            return Target.UsesInit() == 5 && Patches.Prefix2Ran;
        });
        Check("MonoMod ILHook on a method with a volatile field and a modreq parameter", () =>
        {
            using var ilh = new ILHook(typeof(Target).GetMethod(nameof(Target.UsesVolatile)), ctx => { });
            return Target.UsesVolatile(3) == 3;
        });
        Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures;
    }
}

public delegate int GetPidFn();
public delegate int GetPidHook(GetPidFn orig);
static unsafe class NativeGetPid { public static int Call(IntPtr fn) => ((delegate* unmanaged<int>)fn)(); }

public static class Target
{
    [MethodImpl(MethodImplOptions.NoInlining)] public static int WithLocals(int x) { int a = x * 2; int b = a + 1; return b * 10; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static int WithLocalsOriginal(int x) { int a = x * 2; return a + 1; }
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Skipped() => 1;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Transpiled(int x) => x;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Throws() => throw new InvalidOperationException("x");
    [MethodImpl(MethodImplOptions.NoInlining)] public static int Hooked(int x) => x;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int IlHooked() => 5;
    public sealed class Options { public int X { get; init; } }
    [MethodImpl(MethodImplOptions.NoInlining)] public static int UsesInit() { var o = new Options { X = 5 }; return o.X; }
    static volatile int vol;
    [MethodImpl(MethodImplOptions.NoInlining)] public static int UsesVolatile(in int x) { vol = x; return vol; }
}

public static class Patches
{
    public static bool PrefixRan, Prefix2Ran;
    public static void Prefix2() => Prefix2Ran = true;
    public static void Prefix(int x, out int __state) { PrefixRan = true; __state = 7; }
    public static void Postfix(ref int __result, int __state) => __result += __state;
    public static bool SkipPrefix(ref int __result) { __result = 99; return false; }
    public static Exception Finalizer(Exception __exception, ref int __result) { if (__exception != null) __result = -1; return null; }
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instr, ILGenerator il)
    {
        var tmp = il.DeclareLocal(typeof(int));
        foreach (var ci in instr)
        {
            if (ci.opcode == OpCodes.Ret)
            {
                yield return new CodeInstruction(OpCodes.Ldc_I4, 100);
                yield return new CodeInstruction(OpCodes.Mul);
                yield return new CodeInstruction(OpCodes.Stloc, tmp);
                yield return new CodeInstruction(OpCodes.Ldloc, tmp);
            }
            yield return ci;
        }
    }
}
