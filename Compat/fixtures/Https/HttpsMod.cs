using System;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using HarmonyLib;
using MelonLoader;

[assembly: MelonInfo(typeof(FixtureHttps.HttpsMod), "Fixture HTTPS", "1.0.0", "LemonLoader contributors")]
[assembly: MelonGame("MyCompany", "NeonDrop")]
[assembly: HarmonyDontPatchAll]

namespace FixtureHttps;

/// <summary>Checks on Android that the loader refuses bad HTTPS certificates and finds the system's roots.</summary>
public sealed class HttpsMod : MelonMod
{
    public override void OnLateInitializeMelon()
    {
        var trust = typeof(MelonMod).Assembly.GetType("MelonLoader.InternalUtils.AndroidTrust");
        if (trust == null) { LoggerInstance.Msg("https probe loader FAIL this loader has no certificate check"); return; }

        var check = (HttpsProbe.Check)Delegate.CreateDelegate(typeof(HttpsProbe.Check), AccessTools.Method(trust, "Validate",
            new[] { typeof(X509Certificate), typeof(X509Chain), typeof(SslPolicyErrors), typeof(X509Certificate2Collection) }));
        foreach (string name in HttpsProbe.Cases)
        {
            string problem;
            try { problem = HttpsProbe.Run(name, check); }
            catch (Exception e) { problem = e.ToString(); }
            LoggerInstance.Msg($"https probe {name} {(problem == null ? "OK" : "FAIL " + problem)}");
        }

        int roots = ((Lazy<X509Certificate2Collection>)AccessTools.Field(trust, "SystemRoots").GetValue(null)).Value.Count;
        LoggerInstance.Msg($"https probe system-roots {(roots > 50 ? "OK" : "FAIL")} {roots} certificates");
    }
}
