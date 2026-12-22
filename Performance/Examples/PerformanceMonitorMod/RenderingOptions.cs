using System;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace LemonPerformance.Example
{
    /// <summary>
    /// Optional picture-quality settings that reduce GPU work. They change how the game looks, never how it plays, and are
    /// all off by default. Unity types are looked up by name because games strip members they don't use; an option the game
    /// can't offer is reported and skipped.
    /// </summary>
    internal static class RenderingOptions
    {
        /// <summary>Resolution of the 3D picture relative to the screen (Universal Render Pipeline games).</summary>
        public static string RenderScale(double scale)
        {
            var asset = Get("UnityEngine.CoreModule", "UnityEngine.Rendering.GraphicsSettings").GetProperty("currentRenderPipeline")?.GetValue(null)
                ?? throw new NotSupportedException("the game does not use a scriptable render pipeline");
            var type = Get("Unity.RenderPipelines.Universal.Runtime", "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset");
            var urp = asset.GetType().GetMethod("TryCast")!.MakeGenericMethod(type).Invoke(asset, null)
                ?? throw new NotSupportedException("the game does not use the Universal Render Pipeline");
            return Set(type, urp, "renderScale", (float)scale);
        }

        public static string AntiAliasing(int samples)
            => Set(Get("UnityEngine.CoreModule", "UnityEngine.QualitySettings"), null, "antiAliasing", samples);

        /// <summary>A lower limit than the display's keeps a hot device from throttling.</summary>
        public static string TargetFrameRate(int fps)
            => Set(Get("UnityEngine.CoreModule", "UnityEngine.Application"), null, "targetFrameRate", fps);

        private static Type Get(string assembly, string name) => Assembly.Load(assembly).GetType(name, true);

        private static string Set(Type type, object target, string property, object value)
        {
            var p = type.GetProperty(property);
            if (p?.SetMethod == null)
                throw new NotSupportedException($"{type.Name}.{property} was stripped from this game");
            var before = p.GetMethod == null ? "?" : p.GetValue(target);
            p.SetValue(target, value);
            return string.Format(CultureInfo.InvariantCulture, "{0} {1} -> {2}", property, before, p.GetMethod == null ? value : p.GetValue(target));
        }
    }
}
