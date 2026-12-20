use std::{ffi::c_void, sync::RwLock, ptr::null_mut};

use lazy_static::lazy_static;
use unity_rs::{common::method::UnityMethod, il2cpp::types::{Il2CppMethod, Il2CppObject}};

use crate::{base_assembly, constants::InvokeFnIl2Cpp, debug, errors::DynErr, hooks::NativeHook, internal_failure, runtime};

lazy_static! {
    pub static ref INVOKE_HOOK: RwLock<NativeHook<InvokeFnIl2Cpp>> =
        RwLock::new(NativeHook::new(null_mut(), null_mut()));
}

#[cfg(target_os = "android")]
static FIRST_CALL_SEEN: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

pub fn detour(
    method: *mut Il2CppMethod,
    obj: *mut Il2CppObject,
    params: *mut *mut c_void,
    exc: *mut *mut Il2CppObject,
) -> *mut Il2CppObject {
    detour_inner(method, obj, params, exc).unwrap_or_else(|e| {
        internal_failure!("il2cpp_runtime_invoke detour failed: {e}");
    })
}

fn detour_inner(
    method: *mut Il2CppMethod,
    obj: *mut Il2CppObject,
    params: *mut *mut c_void,
    exc: *mut *mut Il2CppObject,
) -> Result<*mut Il2CppObject, DynErr> {
    // Blocking read: `hook()` holds the write lock while Dobby installs the hook, and Unity threads can call
    // il2cpp_runtime_invoke in that window. try_read failed there, which ended in internal_failure (abort).
    let trampoline = INVOKE_HOOK.read().map_err(|_| "il2cpp_runtime_invoke hook lock is poisoned")?;
    #[cfg(target_os = "android")]
    if !FIRST_CALL_SEEN.swap(true, std::sync::atomic::Ordering::Relaxed) {
        crate::utils::crash_capture::checkpoint("first il2cpp_runtime_invoke call reached the hook");
    }
    let result = trampoline(method, obj, params, exc);

    let runtime = runtime!()?;

    let safe_method = UnityMethod::new(method.cast())?;
    let name = safe_method.get_name(runtime)?;

    if name.contains("Internal_ActiveSceneChanged") {
        debug!("Detaching hook from il2cpp_runtime_invoke")?;
        trampoline.unhook()?;

        debug!("Resetting mono thread")?;

        let lib = crate::mono_lib!()?;
        let thread_suspend_reload = lib.exports.mono_melonloader_thread_suspend_reload.as_ref().unwrap();
        thread_suspend_reload();
        
        debug!("Mono thread reset")?;

        #[cfg(target_os = "android")]
        {
            crate::utils::crash_capture::log_thread("PreStart/Start (il2cpp_runtime_invoke hook)");
            crate::utils::crash_capture::checkpoint("PreStart: Il2Cpp assembly generation (first launch can take minutes)");
        }
        base_assembly::pre_start()?;
        #[cfg(target_os = "android")]
        crate::utils::crash_capture::checkpoint("Start: loading mods and the support module");
        base_assembly::start()?;
        #[cfg(target_os = "android")]
        crate::utils::crash_capture::checkpoint("Start returned; MelonLoader is running");
    }

    Ok(result)
}
