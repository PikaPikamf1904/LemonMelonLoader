using System;
using HarmonyLib;
using MelonLoader;

[assembly: MelonInfo(typeof(FixtureDependent.DependentMod), "Fixture Dependent", "1.0.0", "LemonLoader contributors")]
#if OTHER_GAME
[assembly: MelonGame("Ninja Kiwi", "BloonsTD6")]
#else
[assembly: MelonGame("MyCompany", "NeonDrop")]
#endif

namespace FixtureDependent;

public sealed class DependentMod : FixtureHelper.FixtureMod
{
    public static int Value() => 1;
    public override void OnLateInitializeMelon() => LoggerInstance.Msg($"fixture dependent value {Value()}");
}

[HarmonyPatch(typeof(DependentMod), "NoSuchMethod")]
internal static class BrokenPatch
{
    private static void Postfix() { }
}

[HarmonyPatch(typeof(DependentMod), nameof(DependentMod.Value))]
internal static class WorkingPatch
{
    private static void Postfix(ref int __result) => __result = 42;
}
