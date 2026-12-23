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
/// PreStart/Start run once, even if another thread reports a scene change before the hook is detached.
static START_CLAIMED: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
static NAME_WARNED: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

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

    // A method whose name cannot be read is not the one we wait for: pass the call through instead of aborting the
    // game from inside its own il2cpp_runtime_invoke.
    let name = match UnityMethod::new(method.cast()).and_then(|m| m.get_name(runtime)) {
        Ok(name) => name,
        Err(e) => {
            if !NAME_WARNED.swap(true, std::sync::atomic::Ordering::Relaxed) {
                let _ = crate::warn!("[Hook] il2cpp_runtime_invoke: could not read a method name ({e}); passing through");
            }
            return Ok(result);
        }
    };

    if name.contains("Internal_ActiveSceneChanged") && !START_CLAIMED.swap(true, std::sync::atomic::Ordering::SeqCst) {
        debug!("Detaching hook from il2cpp_runtime_invoke")?;
        trampoline.unhook()?;

        debug!("Resetting mono thread")?;

        let lib = crate::mono_lib!()?;
        let thread_suspend_reload = lib.exports.mono_melonloader_thread_suspend_reload.as_ref()
            .ok_or("libcoreclr.so has no mono_melonloader_thread_suspend_reload (runtime built without the Lemon patch)")?;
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
        crate::utils::crash_capture::checkpoint("Start returned; waiting for the first Update");
    }

    Ok(result)
}
