using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using MelonLoader.NativeUtils;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[assembly: MelonInfo(typeof(FixtureComponents.ComponentsMod), "Fixture Components", "1.0.0", "LemonLoader contributors")]
[assembly: MelonGame("MyCompany", "NeonDrop")]

namespace FixtureComponents;

/// <summary>
/// What BTD Mod Helper builds its menus and hooks from, tried in the test game: components registered by attribute, a
/// component derived from another one, coroutines, button callbacks, IL2CPP arrays, images, patches with several targets
/// and native hooks. Each line is logged before the probe as well, so a native crash names its probe.
/// </summary>
public sealed class ComponentsMod : MelonMod
{
    private GameObject _object;
    private readonly List<string> _steps = new();
    private int _frame, _clicks;

    public override void OnLateInitializeMelon()
    {
        Probe("component", () =>
        {
            _object = new GameObject("Fixture Components");
            UnityEngine.Object.DontDestroyOnLoad(_object);
            var derived = _object.AddComponent<DerivedComponent>();
            derived.Label = "kept";
            var found = _object.GetComponent<DerivedComponent>();
            return found != null && found.Label == "kept" && found.Pointer == derived.Pointer && derived.TryCast<BaseComponent>() != null;
        });
        Probe("button", () =>
        {
            var button = new Button.ButtonClickedEvent();
            button.AddListener(new Action(() => _clicks++));
            GC.Collect(); // the listener is only referenced from the game's side now
            button.Invoke();
            button.Invoke();
            return _clicks == 2;
        });
        Probe("arrays", () =>
        {
            var objects = new Il2CppReferenceArray<Il2CppSystem.Object>(new Il2CppSystem.Object[] { new(), null, _object });
            var strings = new Il2CppStringArray(new[] { "a", "ä漢" });
            var numbers = new Il2CppStructArray<int>(new[] { 1, 2, 3 });
            var list = new Il2CppSystem.Collections.Generic.List<string>();
            list.Add("x");
            list.Add("y");
            return objects.Length == 3 && objects[1] == null && objects[2].Pointer == _object.Pointer
                && strings[1] == "ä漢" && numbers.Sum() == 6 && list.Count == 2 && list[1] == "y";
        });
        Probe("image", () =>
        {
            var png = ImageConversion.EncodeToPNG(new Texture2D(4, 4, TextureFormat.RGBA32, false));
            return png.Length > 8 && png[1] == 'P' && png[2] == 'N' && png[3] == 'G';
        });
        Probe("several-targets", () => SeveralTargets.First() == 11 && SeveralTargets.Second() == 12);
        Probe("native-hook", NativeHook);
        Probe("native-callback", NativeCallback);
        MelonCoroutines.Start(Coroutine());
    }

    public override void OnUpdate()
    {
        if (++_frame != 60) return;
        Probe("component-update", () => _object.GetComponent<DerivedComponent>() is { } c && c.Awoken == 1 && c.Updates > 30);
        Probe("coroutine", () => string.Join(",", _steps) == "start,frame,inner,waited");
        LoggerInstance.Msg("component probes finished");
    }

    private IEnumerator Coroutine()
    {
        _steps.Add("start");
        yield return null;
        _steps.Add("frame");
        yield return Inner();
        yield return new WaitForEndOfFrame();
        _steps.Add("waited");
    }

    private IEnumerator Inner()
    {
        yield return null;
        _steps.Add("inner");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte IsScrollingDelegate(IntPtr instance, IntPtr method);

    private static NativeHook<IsScrollingDelegate> _hook;
    private static IsScrollingDelegate _replacement;

    // How BTD Mod Helper hooks Bloon.Damage: below Harmony, with a delegate that has the native signature.
    private static unsafe bool NativeHook()
    {
        var data = new PointerEventData(null);
        if (data.IsScrolling()) return false;
        var method = IL2CPP.il2cpp_class_get_method_from_name(Il2CppClassPointerStore<PointerEventData>.NativeClassPtr, "IsScrolling", 0);
        int original = -1;
        _replacement = (instance, info) => { original = _hook.Trampoline(instance, info); return 1; };
        _hook = new NativeHook<IsScrollingDelegate>(*(IntPtr*)method, Marshal.GetFunctionPointerForDelegate(_replacement));
        _hook.Attach();
        bool hooked = data.IsScrolling();
        _hook.Detach();
        return hooked && original == 0 && !data.IsScrolling();
    }

    private struct HookNullable<T> { public byte HasValue; public T Value; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DamageDelegate(IntPtr self, float amount, IntPtr projectile, byte a, byte b, byte c, IntPtr tower, int d, int e,
        byte f, byte g, byte h, byte i, HookNullable<int> player, IntPtr method);

    // The signature of that hook: more arguments than registers, and a generic struct by value.
    private static unsafe bool NativeCallback()
    {
        DamageDelegate callback = (self, amount, projectile, a, b, c, tower, d, e, f, g, h, i, player, method) =>
            (long)self == 1 && amount == 2.5f && (long)projectile == 3 && a == 1 && b == 0 && c == 1 && (long)tower == 4 && d == 5 && e == 6 &&
            f == 1 && g == 0 && h == 0 && i == 1 && player.HasValue == 1 && (long)method == 8 ? player.Value : -1;
        var native = (delegate* unmanaged[Cdecl]<IntPtr, float, IntPtr, byte, byte, byte, IntPtr, int, int, byte, byte, byte, byte, long, IntPtr, int>)
            Marshal.GetFunctionPointerForDelegate(callback);
        int result = native((IntPtr)1, 2.5f, (IntPtr)3, 1, 0, 1, (IntPtr)4, 5, 6, 1, 0, 0, 1, (77L << 32) | 1, (IntPtr)8);
        GC.KeepAlive(callback);
        return result == 77;
    }

    private void Probe(string name, Func<bool> check)
    {
        LoggerInstance.Msg($"component probe {name} starting");
        string result;
        try { result = check() ? "OK" : "FAIL wrong value"; }
        catch (Exception e) { result = "FAIL " + e; }
        LoggerInstance.Msg($"component probe {name} {result}");
    }
}

[RegisterTypeInIl2Cpp(false)]
public class BaseComponent : MonoBehaviour
{
    public int Awoken, Updates;
    public BaseComponent(IntPtr pointer) : base(pointer) { }
    private void Awake() => Awoken++;
}

[RegisterTypeInIl2Cpp(false)]
public class DerivedComponent : BaseComponent
{
    public string Label;
    public DerivedComponent(IntPtr pointer) : base(pointer) { }
    private void Update() => Updates++;
}

[HarmonyPatch]
internal static class SeveralTargets
{
    public static int First() => 1;
    public static int Second() => 2;
    private static IEnumerable<MethodBase> TargetMethods() => new[] { nameof(First), nameof(Second) }.Select(n => (MethodBase)AccessTools.Method(typeof(SeveralTargets), n));
    private static void Postfix(ref int __result) => __result += 10;
}
