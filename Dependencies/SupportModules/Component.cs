using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

#if SM_Il2Cpp
using Il2CppInterop.Runtime;
#endif

namespace MelonLoader.Support
{
    internal class SM_Component : MonoBehaviour
    {
        private bool isQuitting;
        private static bool firstUpdateReported;
        private Transform cachedTransform;
#if SM_Il2Cpp
        private IntPtr cachedTransformPtr;
#endif
        private static bool hadError;
        private static bool useGeneratedAssembly = true;

        private static MethodInfo SetAsLastSiblingMethod;

#if SM_Il2Cpp
        private delegate bool SetAsLastSiblingDelegate(IntPtr transformptr);
        private static SetAsLastSiblingDelegate SetAsLastSiblingDelegateField;
        public SM_Component(IntPtr value) : base(value) { }
#endif

        static SM_Component()
        {
            try
            {
#if SM_Il2Cpp
                SetAsLastSiblingMethod = typeof(Transform).GetMethod("SetAsLastSibling", BindingFlags.Public | BindingFlags.Instance);
                if (SetAsLastSiblingMethod != null)
                    return;

                useGeneratedAssembly = false;
                SetAsLastSiblingDelegateField = IL2CPP.ResolveICall<SetAsLastSiblingDelegate>("UnityEngine.Transform::SetAsLastSibling");
                if (SetAsLastSiblingDelegateField == null)
                    throw new Exception("Unable to find Internal Call for UnityEngine.Transform::SetAsLastSibling");
#else
                SetAsLastSiblingMethod = typeof(Transform).GetMethod("SetAsLastSibling", BindingFlags.Public | BindingFlags.Instance);
                if (SetAsLastSiblingMethod == null)
                    throw new Exception("Unable to find UnityEngine.Transform::SetAsLastSibling");
#endif
            }
            catch (Exception ex) { LogError("Getting UnityEngine.Transform::SetAsLastSibling", ex); }
        }

        internal static void Create()
        {
            if (Main.component != null)
                return;

            Main.obj = new GameObject();
            DontDestroyOnLoad(Main.obj);
            Main.obj.hideFlags = HideFlags.DontSave;

#if SM_Il2Cpp
            Main.component = Main.obj.AddComponent(Il2CppType.Of<SM_Component>()).TryCast<SM_Component>();
#else
            Main.component = (SM_Component)Main.obj.AddComponent(typeof(SM_Component));
#endif

            Main.component.SiblingFix();
        }

        private static void LogError(string cat, Exception ex)
        {
            hadError = true;
            useGeneratedAssembly = false;
            MelonLogger.Warning($"Exception while {cat}: {ex}");
            MelonLogger.Warning("Melon Events might run before some MonoBehaviour Events");
        }

        // Games built with code stripping may not have this method. The missing method is reported when the method that
        // calls it is compiled, so the call must not be inside SiblingFix, or SiblingFix itself (and Update) would fail.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetAsLastSiblingGenerated(Transform transform)
            => transform.SetAsLastSibling();

        private void SiblingFix()
        {
            if (hadError)
                return;

            try
            {
                // gameObject.transform and transform are the same Transform, so one call is enough.
                // The Transform is cached: fetching it every frame created a new interop wrapper
                // (a managed allocation plus native transitions) on IL2CPP.
                cachedTransform ??= transform;

                if (useGeneratedAssembly)
                {
                    SetAsLastSiblingGenerated(cachedTransform);
                    return;
                }

#if SM_Il2Cpp
                cachedTransformPtr = cachedTransformPtr == IntPtr.Zero
                    ? IL2CPP.Il2CppObjectBaseToPtrNotNull(cachedTransform)
                    : cachedTransformPtr;
                SetAsLastSiblingDelegateField(cachedTransformPtr);
#endif
            }
            catch (Exception ex)
            {
#if SM_Il2Cpp
                if (useGeneratedAssembly)
                {
                    useGeneratedAssembly = false;
                    SiblingFix();
                    return;
                }
#endif

                LogError("Invoking UnityEngine.Transform::SetAsLastSibling", ex);
            }
        }

        void Start()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            SiblingFix();
            Main.Interface.OnApplicationLateStart();
        }

        void Awake()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            foreach (var queuedCoroutine in SupportModule_To.QueuedCoroutines)
#if SM_Il2Cpp
                StartCoroutine(new Il2CppSystem.Collections.IEnumerator(new MonoEnumeratorWrapper(queuedCoroutine).Pointer));
#else
                StartCoroutine(queuedCoroutine);
#endif
            SupportModule_To.QueuedCoroutines.Clear();
        }

        void Update()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            isQuitting = false;
            SiblingFix();

            if (!firstUpdateReported)
            {
                // The Android bootstrap's startup indicator and watchdog finish on this line
                // (startup_status.rs, FIRST_UPDATE_MARKER).
                firstUpdateReported = true;
                MelonLogger.Msg("[Startup] first Update reached");
                InternalUtils.StartupTimeline.Mark("first-frame");
                MelonLogger.Msg(InternalUtils.StartupTimeline.Report());
            }

            SceneHandler.OnUpdate();
            Main.Interface.Update();
        }

        void OnDestroy()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            if (!isQuitting)
            {
                Create();
                return;
            }

            OnApplicationDefiniteQuit();
        }

        void OnApplicationQuit()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            isQuitting = true;
            Main.Interface.Quit();
        }

        // Android may end an app in the background at any time, without OnApplicationQuit.
        void OnApplicationPause(bool paused)
        {
            if (!paused || ((Main.component != null) && (Main.component != this)))
                return;

            Core.Pause();
        }

        void OnApplicationDefiniteQuit()
        {
            Main.Interface.DefiniteQuit();
        }

        void FixedUpdate()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            Main.Interface.FixedUpdate();
        }

        void LateUpdate()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            Main.Interface.LateUpdate();
        }

        void OnGUI()
        {
            if ((Main.component != null) && (Main.component != this))
                return;

            Main.Interface.OnGUI();
        }
    }
}