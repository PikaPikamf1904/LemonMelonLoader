using System;
using System.Collections.Generic;
using System.Reflection;

namespace MelonLoader
{
    /// <summary>
    /// Decides whether a Melon's per-frame callback needs to be subscribed.
    /// A callback whose implementation is still the empty <see cref="MelonBase"/> one is skipped,
    /// which removes a delegate dispatch per Melon per frame without changing behavior.
    /// Results are cached per type, so reflection runs once per Melon type and callback.
    /// </summary>
    internal static class MelonCallbackFilter
    {
        private static readonly Dictionary<string, bool> cache = new();

        internal static bool ShouldSubscribe(Type melonType, string methodName)
        {
            if (MelonLaunchOptions.Core.LegacyFrameCallbacks)
                return true;

            return IsOverridden(melonType, methodName);
        }

        /// <summary>
        /// Returns true when <paramref name="melonType"/> overrides the parameterless virtual
        /// <see cref="MelonBase"/> method named <paramref name="methodName"/>.
        /// Any reflection failure returns true, so the callback is subscribed as before.
        /// </summary>
        internal static bool IsOverridden(Type melonType, string methodName)
        {
            if (melonType == null)
                return true;

            var key = melonType.AssemblyQualifiedName + "::" + methodName;
            lock (cache)
            {
                if (cache.TryGetValue(key, out var cached))
                    return cached;
            }

            bool result;
            try
            {
                result = false;
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                for (var t = melonType; t != null && t != typeof(MelonBase); t = t.BaseType)
                {
                    var method = t.GetMethod(methodName, flags, null, Type.EmptyTypes, null);
                    if (method == null || !method.IsVirtual)
                        continue;

                    // Only a true override of the MelonBase virtual counts; a 'new' method does not
                    // replace what MelonBase's delegate calls.
                    if (method.GetBaseDefinition().DeclaringType == typeof(MelonBase))
                    {
                        result = true;
                        break;
                    }
                }
            }
            catch
            {
                result = true;
            }

            lock (cache)
                cache[key] = result;

            return result;
        }
    }
}
