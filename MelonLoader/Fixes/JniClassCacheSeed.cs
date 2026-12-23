#if NET6_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using JNISharp.NativeInterface;

namespace MelonLoader.Fixes
{
    /// <summary>
    /// JNISharp resolves classes with JNIEnv::FindClass on the calling thread. Under Unity 6's GameActivity the
    /// managed loader runs on Unity's natively created main thread, where FindClass uses the system class loader and
    /// cannot see com/unity3d/player/UnityPlayer; the pending ClassNotFoundException then makes the next JNI call
    /// abort the process when CheckJNI is on (debuggable builds). Bootstrap creates a global reference to that class
    /// in JNI_OnLoad (Java main thread, app class loader); this puts it into JNISharp's class cache so every
    /// JNI.FindClass("com/unity3d/player/UnityPlayer") (APKAssetManager, the assembly generator) returns it without
    /// a thread-dependent lookup. If the class was already cached, or Bootstrap has none, nothing changes.
    /// </summary>
    internal static class JniClassCacheSeed
    {
        internal const string UnityPlayerClass = "com/unity3d/player/UnityPlayer";

        [DllImport("libBootstrap.so", EntryPoint = "melonloader_get_unity_player_class")]
        private static extern IntPtr GetUnityPlayerClass();

        internal static void Seed()
        {
            try
            {
                IntPtr global = GetUnityPlayerClass();
                if (global == IntPtr.Zero)
                {
                    MelonLogger.Warning($"Bootstrap has no cached {UnityPlayerClass}; JNI lookups use FindClass on this thread");
                    return;
                }

                if (Seed(global))
                    MelonLogger.Msg($"JNI: using Bootstrap's global reference to {UnityPlayerClass}");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"Could not seed the JNI class cache: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>Adds <paramref name="globalRef"/> to JNISharp's cache unless the name is already present.</summary>
        internal static bool Seed(IntPtr globalRef)
        {
            var cache = (Dictionary<string, JClass>)typeof(JNI)
                .GetProperty("ClassCache", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null);
            if (cache.ContainsKey(UnityPlayerClass))
                return false;

            var cls = new JClass { Handle = globalRef };
            typeof(JObject).GetProperty("ReferenceType", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(cls, JNI.ReferenceType.Global);
            cache.Add(UnityPlayerClass, cls);
            return true;
        }
    }
}
#endif
