use crate::errors::{hookerr::HookError, DynErr};
use std::collections::HashMap;
use std::sync::Mutex;

/// Requested hook address -> address actually patched, for targets that were redirected (see `patch_address`).
static REDIRECTS: Mutex<Option<HashMap<usize, usize>>> = Mutex::new(None);

/// On AArch64, follows `b` thunks and refuses bodies shorter than Dobby's patch (`arm64_target`). Elsewhere the
/// address is used as given.
fn patch_address(target: usize) -> Result<usize, HookError> {
    #[cfg(target_arch = "aarch64")]
    {
        let read = |a: usize| unsafe { std::ptr::read_volatile(a as *const u32) };
        let resolved = super::arm64_target::resolve(target, read).map_err(|e| HookError::Failed(e.to_string()))?;
        if resolved != target {
            let _ = crate::log!(
                "[Hook] {:#x} is a one-instruction branch thunk; hooking its target {:#x} so the functions after the \
                 thunk are not overwritten",
                target,
                resolved
            );
            if let Ok(mut map) = REDIRECTS.lock() {
                map.get_or_insert_with(HashMap::new).insert(target, resolved);
            }
        }
        Ok(resolved)
    }
    #[cfg(not(target_arch = "aarch64"))]
    {
        Ok(target)
    }
}

pub fn hook(target: usize, detour: usize) -> Result<usize, HookError> {
    if target == 0 {
        return Err(HookError::Nullpointer("target".to_string()));
    }

    if detour == 0 {
        return Err(HookError::Nullpointer("detour".to_string()));
    }

    let target = patch_address(target)?;

    unsafe {
        let trampoline = dobby_rs::hook(target as dobby_rs::Address, detour as dobby_rs::Address)
            .map_err(|e| HookError::Failed(e.to_string()));

        let trampoline = match trampoline {
            Ok(t) => t,
            Err(e) => return Err(e),
        };

        if trampoline.is_null() {
            return Err(HookError::Null);
        }

        //return Ok with type annotations
        Ok(trampoline as usize)
    }
}

pub fn unhook(target: usize) -> Result<(), DynErr> {
    if target == 0 {
        return Err(HookError::Nullpointer("target".to_string()).into());
    }

    let target = REDIRECTS
        .lock()
        .ok()
        .and_then(|mut map| map.as_mut().and_then(|m| m.remove(&target)))
        .unwrap_or(target);

    unsafe {
        dobby_rs::unhook(target as dobby_rs::Address)?;
    }

    Ok(())
}
