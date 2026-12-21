use lazy_static::lazy_static;
use libc::size_t;
use netcorehost::{pdcstr, hostfxr::Hostfxr};
use unity_rs::{il2cpp::types::Il2CppThread, runtime::Runtime};
use std::{
    ffi::{c_char, c_void},
    ptr::{addr_of, addr_of_mut, null_mut},
    sync::{atomic::{AtomicUsize, Ordering}, RwLock},
};

use crate::{
    core_android, utils::crash_capture::checkpoint, errors::{dotneterr::DotnetErr, DynErr}, icalls, logging::logger, melonenv, utils::{self, strings::wide_str}
};

/// These are functions that MelonLoader.NativeHost.dll will fill in, once we call LoadStage1.
/// Interacting with the .net runtime is a pain, so it's a lot easier to just have it give us pointers like this directly.
#[repr(C)]
#[derive(Debug)]
pub struct HostImports {
    pub load_assembly_get_ptr: fn(isize, isize, isize, *mut *mut c_void),

    pub initialize: fn(),
    pub pre_start: fn(),
    pub start: fn(),
}

/// These are functions that we will pass to MelonLoader.NativeHost.dll.
/// CoreCLR does not have internal calls like mono does, so we have to pass these ourselves.
/// They are stored in Managed, and are accessed by MelonLoader for hooking.
#[repr(C)]
#[derive(Debug)]
pub struct HostExports {
    pub hook_attach: unsafe fn(*mut *mut c_void, *mut c_void),
    pub hook_detach: unsafe fn(*mut *mut c_void, *mut c_void),
    pub log_console: unsafe fn(*const c_char),
    pub get_java_vm: unsafe fn() -> *mut *const c_void,
    pub get_package_name: unsafe fn() -> *const c_char,
}

// Initializing the host imports as a static variable. Later on this is replaced with a filled in version of the struct.
lazy_static! {
    pub static ref IMPORTS: RwLock<HostImports> = RwLock::new(HostImports {
        load_assembly_get_ptr: |_, _, _, _| {},
        initialize: || {},
        pre_start: || {},
        start: || {},
    });
}

/// Writes what hostfxr is about to see to Latest-Bootstrap.log and turns on hostfxr's own trace
/// (`MelonLoader/hostfxr-trace.log`, next to the Bootstrap log), so a failed start can be diagnosed from a file
/// manager. Tracing is on by default; pass `--melonloader.nohosttrace` to disable it.
fn log_host_diagnostics(dotnet_path: &std::path::Path, runtime_dir: &std::path::Path, config_path: &std::path::Path) {
    use utils::host_diag;

    let trace_file = melonenv::paths::BASE_DIR.clone().join("MelonLoader").join("hostfxr-trace.log");
    let args: Vec<String> = std::env::args().collect();
    if host_diag::should_enable_trace(&args, std::env::var("COREHOST_TRACE").ok().as_deref()) {
        let _ = std::fs::remove_file(&trace_file); // hostfxr appends; keep only this run
        for (key, value) in host_diag::trace_env(&trace_file) {
            std::env::set_var(key, value);
        }
        crate::log!("[Dotnet] hostfxr trace: {}", trace_file.display());
    } else {
        crate::log!("[Dotnet] hostfxr trace not enabled by the bootstrap");
    }

    for line in host_diag::describe_layout(dotnet_path) {
        crate::log!("[Dotnet] {line}");
    }
    crate::log!("[Dotnet] managed runtime dir: {}", runtime_dir.display());
    for line in host_diag::describe_runtimeconfig(config_path) {
        crate::log!("[Dotnet] {line}");
    }
    if let Ok(v) = std::env::var("MELONLOADER_DOTNET_VERSION") {
        crate::log!("[Dotnet] MELONLOADER_DOTNET_VERSION={v}");
    }
}

/// Logs a hosting failure with its status code (and a hint where we know one) before it is turned into a generic error.
fn log_hosting_error(step: &str, err: &netcorehost::error::HostingError) {
    let code = err.value();
    let _ = crate::error!("[Dotnet] {step} failed: {err} (hosting status 0x{code:08X})");
    if let Some(hint) = utils::host_diag::hosting_error_hint(code) {
        let _ = crate::error!("[Dotnet] hint: {hint}");
    }
}

pub fn init() -> Result<(), DynErr> {
    let runtime_dir = melonenv::paths::runtime_dir()?;
    let dotnet_path = melonenv::paths::get_dotnet_path()?;
    let config_path = runtime_dir.join("MelonLoader.runtimeconfig.json");

    log_host_diagnostics(&dotnet_path, &runtime_dir, &config_path);

    let hostfxr_path = utils::dotnet_version::select(&dotnet_path, "host/fxr")?.join("libhostfxr.so");
    crate::log!("[Dotnet] selected hostfxr: {}", hostfxr_path.display());
    checkpoint("loading libhostfxr.so");
    let hostfxr = Hostfxr::load_from_path(hostfxr_path).map_err(|_| DotnetErr::FailedHostFXRLoad)?;

    if !config_path.exists() {
        return Err(DotnetErr::RuntimeConfig.into());
    }

    checkpoint("hostfxr_initialize_for_runtime_config (framework resolution)");
    let context = match hostfxr.initialize_for_runtime_config_with_dotnet_root(
        utils::strings::pdcstr(config_path)?,
        utils::strings::pdcstr(dotnet_path.to_path_buf())?,
    ) {
        Ok(context) => context,
        Err(e) => {
            log_hosting_error("hostfxr_initialize_for_runtime_config", &e);
            return Err(e.into());
        }
    };
    crate::log!("[Dotnet] hostfxr_initialize_for_runtime_config succeeded");

    // Must run before Mono installs its signal handlers (during coreclr_initialize, below).
    let chaining = enable_mono_signal_chaining();

    // hostfxr_get_runtime_delegate: hostpolicy dlopens libcoreclr.so and calls coreclr_initialize (Mono startup).
    checkpoint("hostfxr_get_runtime_delegate: loading libcoreclr.so and initializing the Mono runtime");
    let loader = context
        .get_delegate_loader_for_assembly(utils::strings::pdcstr(runtime_dir.join("MelonLoader.NativeHost.dll"))?)
        .map_err(|e| {
            log_hosting_error("hostfxr_get_runtime_delegate", &e);
            e
        })?;
    checkpoint("runtime delegate ready (libcoreclr.so loaded, Mono initialized)");
    if chaining {
        check_mono_library_identity();
    }

    checkpoint("loading MelonLoader.NativeHost.dll and resolving LoadStage1");
    let init = loader
        .get_function_with_unmanaged_callers_only::<fn(*mut HostImports)>(
            pdcstr!("MelonLoader.NativeHost.NativeEntryPoint, MelonLoader.NativeHost"),
            pdcstr!("LoadStage1"),
        )
        .map_err(|e| {
            let _ = crate::error!("[Dotnet] resolving LoadStage1 failed: {e}");
            e
        })?;

    let mut imports = HostImports {
        load_assembly_get_ptr: |_, _, _, _| {},
        initialize: || {},
        pre_start: || {},
        start: || {},
    };

    let mut exports = HostExports {
        hook_attach: icalls::bootstrap_interop::attach,
        hook_detach: icalls::bootstrap_interop::detach,
        log_console: logger::log_console_interop,
        get_java_vm: core_android::get_raw_java_vm,
        get_package_name: crate::melonenv::paths::get_package_name_raw,
    };

    checkpoint("applying Mono runtime patches");
    apply_mono_patches()?;

    checkpoint("invoking LoadStage1 (managed)");
    //MelonLoader.NativeHost will fill in the HostImports struct with pointers to functions
    init(addr_of_mut!(imports));

    checkpoint("reloading NativeHost into its load context and resolving LoadStage2");

    //a function pointer to be filled
    let mut init_stage_two = null_mut::<c_void>();

    //have to make all strings utf16 for C# to understand, of course they can only be passed as IntPtrs
    (imports.load_assembly_get_ptr)(
        wide_str(runtime_dir.join("MelonLoader.NativeHost.dll"))?.as_ptr() as isize,
        wide_str("MelonLoader.NativeHost.NativeEntryPoint, MelonLoader.NativeHost")?.as_ptr()
            as isize,
        wide_str("LoadStage2")?.as_ptr() as isize,
        addr_of_mut!(init_stage_two),
    );

    checkpoint("invoking LoadStage2 (managed)");

    //turn the function pointer into a function we can invoke
    let init_stage_two: fn(*mut HostImports, *mut HostExports) =
        unsafe { std::mem::transmute(init_stage_two) };
    init_stage_two(addr_of_mut!(imports), addr_of_mut!(exports));

    if addr_of!(imports.initialize).is_null() {
        Err("Failed to get HostImports::Initialize!")?
    }

    checkpoint("invoking HostImports.Initialize (managed)");
    (imports.initialize)();

    *IMPORTS.try_write()? = imports;

    Ok(())
}

pub fn pre_start() -> Result<(), DynErr> {
    let imports = IMPORTS.try_read()?;

    (imports.pre_start)();

    Ok(())
}

pub fn start() -> Result<(), DynErr> {
    let imports = IMPORTS.try_read()?;

    (imports.start)();

    Ok(())
}

/// Turns on Mono's signal chaining before the runtime starts.
///
/// Without it, Mono on Android does not remember the handlers that were installed before its own, so a SIGSEGV/SIGBUS
/// in native code (IL2CPP, Unity, a plugin) never reaches them: `mono_sigsegv_signal_handler` falls through to
/// `mono_handle_native_crash`, which prints to stdout (discarded on Android) and then calls `exit(-1)`
/// (`mono_post_native_crash_handler`, mini-posix.c). `exit` runs static destructors on the crashing thread, and the
/// next failure (for example a JNI DeleteGlobalRef CheckJNI abort in a game library's destructor) hides the first one.
/// With chaining on, Mono still handles faults in JIT code itself (implicit null checks, stack overflow) and hands
/// native faults to the previous handler: this Bootstrap's fatal-signal reporter, then debuggerd's tombstone.
/// Xamarin.Android enables the same setting. Nothing is suppressed: the process still dies on a native crash.
///
/// Opt out with `--melonloader.nomonosignalchaining` (restores Mono's default). Returns whether chaining was set.
fn enable_mono_signal_chaining() -> bool {
    let args: Vec<String> = std::env::args().collect();
    if !utils::host_diag::should_enable_mono_signal_chaining(&args) {
        crate::log!("[Dotnet] Mono signal chaining left at Mono's default (--melonloader.nomonosignalchaining)");
        return false;
    }
    let lib = match crate::mono_lib!() {
        Ok(lib) => lib,
        Err(e) => {
            let _ = crate::warn!("[Dotnet] could not load libcoreclr.so early to enable signal chaining: {e}");
            return false;
        }
    };
    match lib.get_export_ptr("mono_set_signal_chaining") {
        Ok(f) if !f.is_null() => {
            let set_signal_chaining = unsafe { std::mem::transmute::<*mut c_void, extern "C" fn(i32)>(f) };
            set_signal_chaining(1);
            crate::log!(
                "[Dotnet] Mono signal chaining enabled: native crashes go to the previous handlers (crash reporter, \
                 debuggerd) instead of Mono's exit(-1)"
            );
            true
        }
        _ => {
            let _ = crate::warn!("[Dotnet] libcoreclr.so does not export mono_set_signal_chaining; native crashes will \
                                  end in Mono's exit(-1)");
            false
        }
    }
}

/// The early `mono_set_signal_chaining` call only matters if hostpolicy then initialized the same libcoreclr.so copy.
/// If it had loaded a different file, our copy would have no root domain.
fn check_mono_library_identity() {
    let Ok(lib) = crate::mono_lib!() else { return };
    let domain = match lib.get_export_ptr("mono_get_root_domain") {
        Ok(f) if !f.is_null() => unsafe { std::mem::transmute::<*mut c_void, extern "C" fn() -> *mut c_void>(f)() },
        _ => return,
    };
    if domain.is_null() {
        let _ = crate::warn!(
            "[Dotnet] the libcoreclr.so loaded for signal chaining has no root domain: hostpolicy initialized a \
             different copy, so signal chaining is NOT active"
        );
    } else {
        crate::log!("[Dotnet] signal chaining applies to the initialized runtime (same libcoreclr.so)");
    }
}

fn apply_mono_patches() -> Result<(), DynErr> {
    crate::log!("[Dotnet] Applying Mono runtime patches");

    let lib = crate::mono_lib!()?;
    
    let set_level_string = unsafe { std::mem::transmute::<*mut c_void, fn(*const c_char)>(lib.get_export_ptr("mono_trace_set_level_string")?) };
    let warning = std::ffi::CString::new("warning").unwrap();
    set_level_string(warning.as_ptr());
    let set_mask_string = unsafe { std::mem::transmute::<*mut c_void, fn(*const c_char)>(lib.get_export_ptr("mono_trace_set_mask_string")?) };
    let all = std::ffi::CString::new("all").unwrap();
    set_mask_string(all.as_ptr());

    crate::log!("[Dotnet] Enabled Mono logging");

    type MonoUnhandledExceptionFunc = Option<unsafe extern "C" fn(exc: *mut unity_rs::mono::types::MonoObject, user_data: *mut c_void)>;
    let install_unhandled_exception_hook = unsafe { std::mem::transmute::<*mut c_void, fn(MonoUnhandledExceptionFunc, *mut c_void)>(lib.get_export_ptr("mono_install_unhandled_exception_hook")?) };
    install_unhandled_exception_hook(Some(mono_unhandled_exception), null_mut());

    crate::log!("[Dotnet] Installed unhandled exception hook");

    // The checker runs inside Mono's suspend-signal handler, so it must not allocate, log or panic. Resolve the IL2CPP
    // export here, outside signal context.
    // Optional: Unity 6 (6000.x) no longer exports it. The patched runtime's live suspend handler
    // (ml_v2_signal_generic_handler) does not consult the checker at all; only the unused ml_signal_generic_handler does
    // (Runtime/patches/REVIEW-0001.md M4). Upstream LemonLoader resolved it lazily inside the checker, so a missing
    // export never surfaced. Without it the checker returns true, which is the runtime's own no-checker default.
    match crate::runtime!()?.get_export_ptr("il2cpp_thread_get_all_attached_threads") {
        Ok(f) if !f.is_null() => IL2CPP_GET_ATTACHED_THREADS.store(f as usize, Ordering::SeqCst),
        _ => crate::log!(
            "[Dotnet] il2cpp_thread_get_all_attached_threads is not exported by this Unity version; the thread checker \
             is installed without it (it is not used by the runtime's live signal handler, so behaviour is unchanged)"
        ),
    }

    let set_thread_checker = lib.exports.mono_melonloader_set_thread_checker.as_ref()
        .ok_or("libcoreclr.so has no mono_melonloader_set_thread_checker (runtime built without the Lemon patch)")?;
    set_thread_checker(mono_check_thread);

    crate::log!("[Dotnet] Installed thread checker");

    Ok(())
}

unsafe extern "C" fn mono_unhandled_exception(exc: *mut unity_rs::mono::types::MonoObject, user_data: *mut c_void) {
    let _ = user_data;
    if (exc as usize) == 0 {
        return;
    }

    let lib = crate::mono_lib!().unwrap();
    let print_unhandled_exception = std::mem::transmute::<*mut c_void, fn(*mut unity_rs::mono::types::MonoObject)>(lib.get_export_ptr("mono_print_unhandled_exception").unwrap());
    print_unhandled_exception(exc);
}

/// `il2cpp_thread_get_all_attached_threads`, resolved by `apply_mono_patches` before the checker is installed.
static IL2CPP_GET_ATTACHED_THREADS: AtomicUsize = AtomicUsize::new(0);

/// Thread checker for the Lemon Mono patch: returns false for threads IL2CPP has attached (their suspend signals go to
/// IL2CPP's GC handler), true otherwise. Called from Mono's suspend-signal handler, so it only reads memory: no
/// logging (the old `debug!` collected `std::env::args()`, which allocates), no lock-taking Rust APIs, no unwraps.
/// Returning true is what the patched runtime does when no checker is set.
fn mono_check_thread(tid: u64) -> bool {
    let f = IL2CPP_GET_ATTACHED_THREADS.load(Ordering::Relaxed);
    if f == 0 {
        return true;
    }
    let get_all_attached_threads =
        unsafe { std::mem::transmute::<usize, extern "C" fn(size: *mut size_t) -> *const *const Il2CppThread>(f) };

    let mut size: usize = 0;
    let threads = get_all_attached_threads(addr_of_mut!(size));
    if threads.is_null() {
        return true;
    }
    for i in 0..size {
        let thread = unsafe { *threads.add(i) };
        if thread.is_null() {
            continue;
        }
        let internal = unsafe { (*thread).internal_thread };
        if internal.is_null() {
            continue;
        }
        if unsafe { (*internal).tid } == tid {
            return false;
        }
    }

    true
}
