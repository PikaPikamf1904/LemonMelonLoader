using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MelonLoader.Utils
{
    internal static class Assertion
    {
        internal static bool ShouldContinue = true;

        internal static void ThrowInternalFailure(string msg)
        {
            if (!ShouldContinue)
                return;

            ShouldContinue = false;

            var timestamp = LoggerUtils.GetTimeStamp();
            MelonLogger.WriteLogToFile($"[{timestamp}] [INTERNAL FAILURE] {msg}");
            // Not Environment.Exit: on Android that runs native exit() on Unity's thread, where GameActivity's static
            // destructor aborts under CheckJNI and the process hangs on a black screen. NativeHost catches this, turns
            // MelonLoader off for the launch and lets the game continue.
            throw new InvalidOperationException($"MelonLoader internal failure: {msg}");
        }
    }
}