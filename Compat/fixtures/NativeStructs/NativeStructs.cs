using System;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Fields;
using Il2CppSystem.Threading;
using MelonLoader;
using UnityEngine.EventSystems;

[assembly: MelonInfo(typeof(FixtureStructs.StructsMod), "Fixture Native Structs", "1.0.0", "LemonLoader contributors")]
[assembly: MelonGame("MyCompany", "NeonDrop")]
[assembly: HarmonyDontPatchAll]

namespace FixtureStructs;

/// <summary>
/// Hooks that receive or return IL2CPP structs holding references. ARM64 passes these in registers (up to 16 bytes) or
/// by address (larger), and returns large ones through X8, unlike 64-bit Windows. Each line is logged before the call
/// as well, so a native crash names its probe.
/// </summary>
public sealed class StructsMod : MelonMod
{
    private static int _hits;
    private static float _seenDistance;
    private static bool _seenToken;

    public override void OnLateInitializeMelon()
    {
        Probe("small-return", () =>
        {
            Patch(AccessTools.PropertyGetter(typeof(CancellationTokenSource), "Token"), nameof(Count));
            var source = new CancellationTokenSource();
            var token = source.Token;
            source.Cancel();
            return _hits == 1 && token.CanBeCanceled && token.IsCancellationRequested;
        });
        Probe("small-parameters", () =>
        {
            Patch(AccessTools.Method(typeof(CancellationTokenSource), "CreateLinkedTokenSource",
                new[] { typeof(CancellationToken), typeof(CancellationToken) }), nameof(SeeTokens));
            CancellationTokenSource a = new(), b = new();
            b.Cancel();
            var linked = CancellationTokenSource.CreateLinkedTokenSource(a.Token, b.Token);
            return _seenToken && linked.IsCancellationRequested;
        });
        Probe("large-parameter", () =>
        {
            Patch(AccessTools.PropertySetter(typeof(PointerEventData), "pointerCurrentRaycast"), nameof(SeeRaycast));
            var data = new PointerEventData(null) { pointerCurrentRaycast = Raycast(12.5f, 7) };
            return _seenDistance == 12.5f && data.pointerCurrentRaycast.distance == 12.5f && data.pointerCurrentRaycast.depth == 7;
        });
        Probe("large-return", () =>
        {
            Patch(AccessTools.PropertyGetter(typeof(PointerEventData), "pointerPressRaycast"), nameof(Count));
            var data = new PointerEventData(null) { pointerPressRaycast = Raycast(3.25f, 9), clickCount = 5 };
            var result = data.pointerPressRaycast;
            return _hits == 1 && result.distance == 3.25f && result.depth == 9 && data.clickCount == 5;
        });
        Probe("large-return-replaced", () =>
        {
            var getter = AccessTools.PropertyGetter(typeof(PointerEventData), "pointerPressRaycast");
            HarmonyInstance.Patch(getter, postfix: new HarmonyMethod(typeof(StructsMod), nameof(ReplaceRaycast)));
            return new PointerEventData(null).pointerPressRaycast.distance == 99f;
        });
        Probe("injected-class", InjectedClass);
        Probe("injected-fields", InjectedFields);
        Probe("hook-cost", HookCost);
    }

    private static int _hookCalls;
    private static readonly Action<int>[] Listeners = Array.ConvertAll(new int[13], _ => (Action<int>)(static _ => _hookCalls++));

    /// <summary>
    /// What one hooked call costs when 13 mods are asked and none does anything, as in BTD Mod Helper with 12 mods.
    /// The unhooked call is timed the same way, so the difference is the hook.
    /// </summary>
    private bool HookCost()
    {
        var data = new PointerEventData(null);
        double plain = Nanoseconds(data);
        Patch(AccessTools.Method(typeof(PointerEventData), "IsPointerMoving"), nameof(AskEveryMod));
        double hooked = Nanoseconds(data);
        LoggerInstance.Msg($"struct probe hook-cost: {plain:F0} ns per call, {hooked:F0} ns hooked");
        return _hookCalls >= 13 * 4000;
    }

    private static double Nanoseconds(PointerEventData data)
    {
        double best = double.MaxValue;
        for (int round = 0; round < 5; round++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 4000; i++) data.IsPointerMoving();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds * 1e6 / 4000);
        }
        return best;
    }

    private static void AskEveryMod(PointerEventData __instance)
    {
        Action<Action<int>> ask = listener => listener(__instance == null ? 0 : 1);
        foreach (var listener in Listeners) ask(listener);
    }

    /// <summary>Objects that only injected fields refer to have to survive a collection.</summary>
    private bool InjectedFields()
    {
        ClassInjector.RegisterTypeInIl2Cpp<Holder>();
        var holders = new Holder[200];
        var weak = new Il2CppSystem.WeakReference[holders.Length];
        for (int i = 0; i < holders.Length; i++) Fill(holders, weak, i);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); // drops the interop wrappers, which also keep the objects alive
            IL2CPP.il2cpp_gc_collect(2);
        }
        int alive = 0;
        foreach (var reference in weak) if (reference.IsAlive) alive++;
        LoggerInstance.Msg($"struct probe injected-fields: {alive}/{holders.Length} objects alive");
        GC.KeepAlive(holders);
        return alive == holders.Length;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Fill(Holder[] holders, Il2CppSystem.WeakReference[] weak, int i)
    {
        var held = new Il2CppSystem.Object();
        holders[i] = new Holder(ClassInjector.DerivedConstructorPointer<Holder>());
        holders[i].Flag.Value = true; // a byte in front of the reference
        holders[i].Held.Value = held;
        weak[i] = new Il2CppSystem.WeakReference(held);
    }

    private static unsafe bool InjectedClass()
    {
        ClassInjector.RegisterTypeInIl2Cpp<Injected>();
        var target = new Injected(ClassInjector.DerivedConstructorPointer<Injected>());
        var source = new CancellationTokenSource();
        source.Cancel();
        RaycastResult raycast = Raycast(1.5f, 4);
        var method = IL2CPP.il2cpp_class_get_method_from_name(Il2CppClassPointerStore<Injected>.NativeClassPtr, nameof(Injected.Echo), 2);
        void** args = stackalloc void*[2];
        args[0] = (void*)IL2CPP.il2cpp_object_unbox(raycast.Pointer);
        args[1] = (void*)IL2CPP.il2cpp_object_unbox(source.Token.Pointer);
        IntPtr exception = IntPtr.Zero;
        IntPtr boxed = IL2CPP.il2cpp_runtime_invoke(method, target.Pointer, args, ref exception);
        var result = new RaycastResult(boxed);
        return exception == IntPtr.Zero && Injected.SawCanceled && result.distance == 3f && result.depth == 4;
    }

    internal static RaycastResult Raycast(float distance, int depth) => new() { distance = distance, depth = depth };

    private void Patch(System.Reflection.MethodInfo target, string postfix)
    {
        _hits = 0;
        HarmonyInstance.Patch(target, postfix: new HarmonyMethod(typeof(StructsMod), postfix));
    }

    private void Probe(string name, Func<bool> check)
    {
        LoggerInstance.Msg($"struct probe {name} starting");
        string result;
        try { result = check() ? "OK" : "FAIL wrong value"; }
        catch (Exception e) { result = "FAIL " + e; }
        LoggerInstance.Msg($"struct probe {name} {result}");
    }

    private static void Count() => _hits++;
    private static void SeeTokens(CancellationToken __0, CancellationToken __1) => _seenToken = !__0.IsCancellationRequested && __1.IsCancellationRequested;
    private static void SeeRaycast(RaycastResult __0) => _seenDistance = __0.distance;
    private static void ReplaceRaycast(ref RaycastResult __result) => __result = Raycast(99f, 1);
}

public sealed class Holder : Il2CppSystem.Object
{
    public Il2CppValueField<bool> Flag;
    public Il2CppReferenceField<Il2CppSystem.Object> Held;
    public Holder(IntPtr pointer) : base(pointer) => ClassInjector.DerivedConstructorBody(this);
}

public sealed class Injected : Il2CppSystem.Object
{
    public static bool SawCanceled;
    public Injected(IntPtr pointer) : base(pointer) => ClassInjector.DerivedConstructorBody(this);

    public RaycastResult Echo(RaycastResult raycast, CancellationToken token)
    {
        SawCanceled = token.IsCancellationRequested;
        return StructsMod.Raycast(raycast.distance * 2, raycast.depth);
    }
}
