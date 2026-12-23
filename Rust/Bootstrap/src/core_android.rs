use crate::{log, melonenv::paths, utils::{apk_asset_manager::{copy_melonloader_data, get_apk_modification_date}, perm_requester}};
use jni::{
    sys::{jint, JNI_VERSION_1_6},
    JNIEnv, JavaVM,
};
use lazy_static::lazy_static;
use std::{os::raw::c_void, panic::catch_unwind, sync::Mutex, ffi::{CString, c_char}};

const INVALID_JNI_VERSION: jint = 0;

/// Global reference to com/unity3d/player/UnityPlayer, created in JNI_OnLoad. JNI_OnLoad runs on the Java main
/// thread, whose FindClass uses the app's class loader. Unity's main loop (il2cpp_init, PreStart, Start) runs on a
/// natively created thread under GameActivity, where FindClass only sees system classes, so managed code takes the
/// class from here (melonloader_get_unity_player_class) instead of looking it up again.
static UNITY_PLAYER_CLASS: std::sync::atomic::AtomicUsize = std::sync::atomic::AtomicUsize::new(0);

fn cache_unity_player_class(env: &mut JNIEnv) {
    let global = env
        .find_class("com/unity3d/player/UnityPlayer")
        .and_then(|class| env.new_global_ref(class));
    match global {
        Ok(global) => {
            UNITY_PLAYER_CLASS.store(global.as_obj().as_raw() as usize, std::sync::atomic::Ordering::SeqCst);
            std::mem::forget(global); // lives for the whole process
        }
        Err(e) => {
            let _ = env.exception_clear();
            log!("[JNI] could not cache com/unity3d/player/UnityPlayer: {e}");
        }
    }
}

#[no_mangle]
pub extern "C" fn melonloader_get_unity_player_class() -> *mut c_void {
    UNITY_PLAYER_CLASS.load(std::sync::atomic::Ordering::SeqCst) as *mut c_void
}

lazy_static! {
    pub static ref JAVA_VM: Mutex<Option<JavaVM>> = Mutex::new(None);
}

#[no_mangle]
pub extern "system" fn JNI_OnLoad(vm: JavaVM, _: *mut c_void) -> jint {
    let mut vm_mutex = JAVA_VM.lock().unwrap();
    *vm_mutex = Some(vm);

    let mut env: JNIEnv = vm_mutex.as_ref().unwrap().get_env().expect("Cannot get reference to the JNIEnv");
    vm_mutex.as_ref().unwrap().attach_current_thread()
        .expect("Unable to attach current thread to the JVM");

    paths::cache_data_dir(&mut env);
    cache_unity_player_class(&mut env);

    perm_requester::ensure_perms(&mut env);

    let melonloader_path = paths::MELONLOADER_FOLDER.clone().0;
    if std::fs::metadata(&melonloader_path).is_err() {
        std::fs::create_dir_all(&melonloader_path).unwrap();
    }

    crate::logging::logger::init().expect("Failed to initialize logger!");

    #[cfg(debug_assertions)]
    std::thread::spawn(|| unsafe {
        crate::dotnet_trace::redirect_stderr();
    });
    #[cfg(debug_assertions)]
    std::thread::spawn(|| unsafe {
        crate::dotnet_trace::redirect_stdout();
    });

    log!("JNI initialized!");
    crate::utils::crash_capture::log_thread("JNI_OnLoad");

    let args: Vec<String> = crate::melonenv::args();
    if crate::utils::crash_format::crash_report_enabled(&args) {
        let dir = paths::BASE_DIR.clone().join("MelonLoader");
        let crashed = crate::utils::crash_capture::install_signal_reporter(&dir);
        let failed = crate::utils::crash_capture::dump_previous_exit_info(&mut env, &dir);
        let report = if crashed || failed { crate::utils::crash_capture::share_report(&paths::BASE_DIR) } else { None };
        crate::utils::crash_capture::dump_logcat_async(&dir, report);
    } else {
        log!("[CrashReport] disabled by {}", crate::utils::crash_format::NO_CRASH_REPORT_ARG);
    }

    crate::utils::startup_monitor::start(&env, &paths::BASE_DIR.clone().join("MelonLoader"), melonloader_get_unity_player_class());
    crate::utils::crash_capture::checkpoint("Copying MelonLoader and .NET files (first launch)");
    let lemon_patch_date = get_apk_modification_date(&mut env).unwrap();
    if copy_melonloader_data(&mut env, lemon_patch_date).unwrap() {
        log!("APK assets copied!");
    }
    crate::utils::crash_capture::checkpoint("JNI_OnLoad done");

    catch_unwind(|| JNI_VERSION_1_6).unwrap_or(INVALID_JNI_VERSION)
}

pub unsafe fn get_raw_java_vm() -> *mut *const c_void {
    let mutex = JAVA_VM.lock().unwrap();
    let vm = mutex.as_ref().expect("JavaVM not initialized");
    vm.get_java_vm_pointer() as *mut *const c_void
}

#[no_mangle]
pub extern "C" fn melonloader_print_string(input: *const c_char) {
    if input.is_null() {
        return;
    }
    unsafe {
        let tag = CString::new("MelonLoader").unwrap();
        android_liblog_sys::__android_log_write(4, tag.as_ptr(), input);
        // The managed NativeHost reports stage progress and stage exceptions (LoadStage1/2, Initialize, PreStart,
        // Start) through here before MelonLogger exists; keep them in Latest-Bootstrap.log too, so they can be read
        // on the tablet without adb.
        let text = std::ffi::CStr::from_ptr(input).to_string_lossy();
        crate::utils::startup_monitor::line(&text);
        crate::logging::logger::log_file_only(&format!("[NativeHost] {text}"));
    }
}