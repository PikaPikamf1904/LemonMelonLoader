using System;
using System.Diagnostics;
using JNISharp.NativeInterface;
using MelonLoader.Performance.Interop;

namespace LemonPerformance.Example
{
    /// <summary>
    /// Reads android.os.PowerManager thermal state through JNI.
    /// getCurrentThermalStatus needs API 29, getThermalHeadroom API 30. Headroom is cached for at least one second
    /// because Android rate-limits it. Any JNI failure disables the source (status Unknown) instead of throwing.
    /// Not verified on a device in this repository; see COMPATIBILITY.md.
    /// </summary>
    public sealed class AndroidThermalSource : IThermalSource, IDisposable
    {
        private JObject powerManager;
        private JMethodID getStatus, getHeadroom;
        private readonly int sdk;
        private float cachedHeadroom = float.NaN;
        private long headroomTimestamp;
        private bool failed;
        private bool hasHeadroom;

        public AndroidThermalSource()
        {
            try
            {
                var version = JNI.FindClass("android/os/Build$VERSION");
                sdk = JNI.GetStaticField<int>(version, JNI.GetStaticFieldID(version, "SDK_INT", "I"));
                if (sdk < 29)
                {
                    failed = true;
                    return;
                }

                var unityPlayer = JNI.FindClass("com/unity3d/player/UnityPlayer");
                var activity = JNI.GetStaticObjectField<JObject>(unityPlayer, JNI.GetStaticFieldID(unityPlayer, "currentActivity", "Landroid/app/Activity;"));
                using var serviceName = JNI.NewString("power");
                var getSystemService = JNI.GetMethodID(JNI.GetObjectClass(activity), "getSystemService", "(Ljava/lang/String;)Ljava/lang/Object;");
                powerManager = JNI.CallObjectMethod<JObject>(activity, getSystemService, new JValue(serviceName));

                var pmClass = JNI.GetObjectClass(powerManager);
                getStatus = JNI.GetMethodID(pmClass, "getCurrentThermalStatus", "()I");
                if (sdk >= 30)
                {
                    getHeadroom = JNI.GetMethodID(pmClass, "getThermalHeadroom", "(I)F");
                    hasHeadroom = true;
                }
                failed = ClearPendingException();
            }
            catch (Exception)
            {
                failed = true;
            }
        }

        public int SdkInt => sdk;
        public bool Available => !failed;

        public ThermalStatus GetStatus()
        {
            if (failed)
                return ThermalStatus.Unknown;
            try
            {
                var value = JNI.CallMethod<int>(powerManager, getStatus);
                if (ClearPendingException())
                    return ThermalStatus.Unknown;
                return value is >= 0 and <= 6 ? (ThermalStatus)value : ThermalStatus.Unknown;
            }
            catch (Exception)
            {
                failed = true;
                return ThermalStatus.Unknown;
            }
        }

        public float GetHeadroom(int forecastSeconds)
        {
            if (failed || !hasHeadroom)
                return float.NaN;
            var now = Stopwatch.GetTimestamp();
            if (headroomTimestamp != 0 && now - headroomTimestamp < Stopwatch.Frequency)
                return cachedHeadroom;
            try
            {
                cachedHeadroom = JNI.CallMethod<float>(powerManager, getHeadroom, new JValue(forecastSeconds));
                if (ClearPendingException())
                    cachedHeadroom = float.NaN;
            }
            catch (Exception)
            {
                cachedHeadroom = float.NaN;
            }
            headroomTimestamp = now;
            return cachedHeadroom;
        }

        private static bool ClearPendingException()
        {
            if (!JNI.ExceptionCheck())
                return false;
            JNI.ExceptionClear();
            return true;
        }

        public void Dispose()
        {
            powerManager?.Dispose();
            powerManager = null;
            failed = true;
        }
    }
}
