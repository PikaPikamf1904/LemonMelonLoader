using System;
using System.Collections.Generic;
using System.Reflection;
using JNISharp.NativeInterface;
using MelonLoader.Fixes;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    /// <summary>
    /// JniClassCacheSeed writes into JNISharp's private class cache by reflection. These tests keep that contract
    /// checked on the host: if a JNISharp bump renames ClassCache or ReferenceType, they fail here instead of the
    /// seed silently doing nothing on the device. No JNI call is made (no VM on the host).
    /// </summary>
    public class JniClassCacheSeedTests
    {
        private static Dictionary<string, JClass> Cache() => (Dictionary<string, JClass>)typeof(JNI)
            .GetProperty("ClassCache", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);

        [Fact]
        public void SeedsTheUnityPlayerClassAsAGlobalReferenceOnce()
        {
            var cache = Cache();
            Assert.False(cache.ContainsKey(JniClassCacheSeed.UnityPlayerClass));
            try
            {
                Assert.True(JniClassCacheSeed.Seed((IntPtr)0x1234));
                JClass cls = cache[JniClassCacheSeed.UnityPlayerClass];
                Assert.Equal((IntPtr)0x1234, cls.Handle);
                var refType = typeof(JObject).GetProperty("ReferenceType", BindingFlags.NonPublic | BindingFlags.Instance)!;
                Assert.Equal(JNI.ReferenceType.Global, refType.GetValue(cls));

                Assert.False(JniClassCacheSeed.Seed((IntPtr)0x5678)); // an existing entry wins
                Assert.Equal((IntPtr)0x1234, cache[JniClassCacheSeed.UnityPlayerClass].Handle);
            }
            finally
            {
                if (cache.Remove(JniClassCacheSeed.UnityPlayerClass, out JClass seeded))
                    GC.SuppressFinalize(seeded); // the finalizer would call DeleteGlobalRef without a VM
            }
        }
    }
}
