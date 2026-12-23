using System.IO;

namespace MelonLoader.Il2CppAssemblyGenerator.Packages
{
    internal class UnityDependencies : Models.PackageBase
    {
        internal UnityDependencies()
        {
            Name = nameof(UnityDependencies);
            Version = InternalUtils.UnityInformationHandler.EngineVersion.ToStringWithoutType();
            URL = $"https://github.com/LavaGang/Unity-Runtime-Libraries/raw/master/{Version}.zip";
            Destination = Path.Combine(Core.BasePath, Name);
            FilePath = Path.Combine(Core.BasePath, $"{Name}_{Version}.zip");
        }

        internal override bool ShouldSetup()
            => string.IsNullOrEmpty(Config.Values.UnityVersion)
            || !Config.Values.UnityVersion.Equals(Version);

        internal override void Save()
            => Save(ref Config.Values.UnityVersion);

        // LavaGang/Unity-Runtime-Libraries only publishes some Unity versions (as of 2026-05 nothing after 6000.0.58,
        // so every 6000.1+ game, NeonDrop's 6000.4.2 included, gets HTTP 404). The libraries only feed Il2CppInterop's
        // unstripping passes, which it skips when no directory is given, so a missing zip must not abort generation.
        internal override bool Optional => true;

        /// <summary>False when this version's libraries could not be obtained; generation then skips unstripping.</summary>
        internal bool Available { get; private set; } = true;

        internal override void OnUnavailable(string reason)
        {
            Available = false;
            Core.Logger.Warning($"Unity base libraries for {Version} are unavailable ({reason}). Generating interop assemblies " +
                                "without unstripping: Unity methods stripped from this game stay unavailable to mods.");
            Core.Logger.Warning("To try again later (for example once the libraries are published), launch with --melonloader.agfregenerate.");

            // Never let another version's leftover libraries stand in for this one.
            try
            {
                if (Directory.Exists(Destination))
                    Directory.Delete(Destination, true);
            }
            catch (System.Exception ex)
            {
                Core.Logger.Warning($"Could not remove stale {Destination}: {ex.Message}");
            }

            // Record the version so the next launch does not regenerate (and retry the download) every time.
            Save();
        }

        /// <summary>The directory to pass as UnityBaseLibsDir, or null when there are no libraries to use.</summary>
        internal string LibrariesDirectoryOrNull()
            => Available && Directory.Exists(Destination)
               && Directory.GetFiles(Destination, "*.dll", SearchOption.TopDirectoryOnly).Length > 0
                ? Destination
                : null;
    }
}
