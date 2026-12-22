#if OPTIONAL_INTEGRATION
extern alias absent;
#endif
using System;
using HarmonyLib;
using MelonLoader;

// Both builds have the same name: the one for the other game must not hide this one.
#if OTHER_GAME
[assembly: MelonInfo(typeof(FixtureDependent.DependentMod), "Fixture Dependent", "1.0.0", "LemonLoader contributors, other game")]
[assembly: MelonGame("Ninja Kiwi", "BloonsTD6")]
#else
[assembly: MelonInfo(typeof(FixtureDependent.DependentMod), "Fixture Dependent", "1.0.0", "LemonLoader contributors")]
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

#if OPTIONAL_INTEGRATION
// Its base class is missing on the device. The rest of this mod must work all the same.
internal sealed class OptionalIntegration : absent::FixtureHelper.FixtureMod { }
#endif
