using System;
using System.Linq;
using System.Reflection;
using MelonLoader;

[assembly: MelonInfo(typeof(FixtureHelper.HelperMod), "Fixture Mod Helper", "1.0.0", "LemonLoader contributors")]
[assembly: MelonPriority(-1000)]

namespace FixtureHelper;

/// <summary>Base class for dependent mods. Uses the loader members that BTD Mod Helper's BloonsMod uses.</summary>
public abstract class FixtureMod : MelonMod
{
    public sealed override void OnEarlyInitializeMelon()
    {
        // Take over patching from the loader, so that one patch that fails does not stop the others.
        if (!MelonAssembly.HarmonyDontPatchAll)
            typeof(MelonAssembly).GetProperty(nameof(MelonAssembly.HarmonyDontPatchAll))!.GetSetMethod(true)!.Invoke(MelonAssembly, new object[] { true });
    }

    public void ApplyPatches()
    {
        foreach (var type in HarmonyLib.AccessTools.GetTypesFromAssembly(MelonAssembly.Assembly).Where(t => t.GetCustomAttributes().Any(a => a.GetType().Name == "HarmonyPatch")))
        {
            try { HarmonyInstance.CreateClassProcessor(type).Patch(); LoggerInstance.Msg($"fixture patched {type.Name}"); }
            catch (Exception e) { LoggerInstance.Msg($"fixture skipped {type.Name}: {(e.InnerException ?? e).GetType().Name}"); }
        }
    }
}

public sealed class HelperMod : FixtureMod
{
    public override void OnInitializeMelon()
    {
        foreach (var mod in RegisteredMelons.OfType<FixtureMod>())
        {
            LoggerInstance.Msg($"fixture helper sees \"{mod.Info.Name}\" from assembly \"{mod.MelonAssembly.Assembly.GetName().Name}\"");
            mod.ApplyPatches();
        }
    }
}
