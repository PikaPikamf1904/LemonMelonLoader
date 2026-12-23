# Harmony and MonoMod on the device runtime (host test)

The fourth tablet run failed in `Il2CppInteropFixes.Install` with
`MemberAccessException: Cannot create an instance of System.Reflection.Emit.LocalBuilder because it is an abstract class`.
Desktop tests ran on CoreCLR 8, where none of the .NET 9+ changes apply, so they never saw it.

These harnesses run the same code on a host build of the device's runtime flavour, .NET 10.0.16 Mono built from the
patched source tree (`tools/build-host-mono.sh` → `.build/host-mono`), and on CoreCLR 8:

- `EmitHarness`: MonoMod `CecilILGenerator.DeclareLocal`, Harmony prefix/postfix/transpiler/finalizer/unpatch, MonoMod
  `Hook`, `ILHook`, `NativeHook`, the DynamicMethod generator, and a patch of a method that calls a C# `init` accessor.
- `FixHarness`: MelonLoader's real installers (`DotnetAssemblyLoadContextFix`, `ForcedCultureInfo`, `InstancePatchFix`,
  `ProcessFix`, `PatchShield`, `Il2CppInteropFixes`, `Il2CppInteropHookFinderFixes`), then
  `Il2CppInteropFixes.InstallClassInjectorFixes` with a stub `Il2Cppmscorlib` and an empty `libil2cpp.so`, as Core.Start
  does after assembly generation. It checks the number of patched methods.

Run: `Runtime/tests/mono-harmony/run.sh` (part of `tools/test.sh`). Without `.build/host-mono` the Mono run is reported
as SKIPPED.

What it found on Mono 10.0.16, all fixed by `External/patches/` and `MelonLoader/Fixes/Il2CppInteropFixes.cs`:

1. `LocalBuilder` is abstract (.NET 9+); MonoMod and HarmonyX must create `RuntimeLocalBuilder` (upstream fix backported).
2. Mono renamed `DynamicMethod.il_info`/`mhandle` to `_dynamicILInfo`/`_mhandle`, so MonoMod treated reflection emit as
   stubbed out and generated every patch through Cecil; with the new names it uses DynamicMethod as on .NET 8 Mono.
3. The Cecil path dropped `modreq(IsExternalInit)` from imported method signatures (`MissingMethodException` for
   `RegisterTypeOptions.set_LogSuccess`); method imports now keep custom modifiers.
4. Mono's JIT runs a `beforefieldinit` static constructor while compiling a method that uses the class. Patching
   `ClassInjector` at Initialize ran `InjectorHelpers..cctor`, which needs the generated `Il2Cppmscorlib`, and a failed
   static constructor stays failed for the process. Those five patches now install in Core.Start, after generation.

Limits: x64 host, so the JIT backend, MonoMod's Arm64 detour code and Dobby are not exercised; the device's arm64
CoreLib cannot run on x64, but its reflection-emit metadata (339 members compared) is identical to this build's.
