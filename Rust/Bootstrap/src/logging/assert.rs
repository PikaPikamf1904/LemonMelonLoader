/// Throws an internal failure with the given message
///
/// This logs your message to file and then stops the process.
///
/// On Android it aborts (SIGABRT) instead of panicking: these failures happen inside detours called from
/// Unity's C++ frames (e.g. the il2cpp_init hook), and unwinding a Rust panic through them is undefined
/// behaviour. In practice the panic was swallowed and the game sat on a black screen forever. The abort is
/// recorded by the crash reporter (native-crash.log), the system tombstone and the next launch's
/// previous-exit-info.txt, with the message already written to Latest-Bootstrap.log. Elsewhere it panics.
/// It uses the same syntax as _format!_
///
/// # Examples
///
/// ```
/// # use utils::assert;
/// assert::internal_failure!("This is an internal failure");
/// ```
#[macro_export]
macro_rules! internal_failure {
    ($($arg:tt)*) => {{
        let msg = &format_args!($($arg)*).to_string();
        let mut prefix: String = "INTERNAL FAILURE: ".to_string();
        prefix.push_str(msg);
        let _ = $crate::logging::logger::log_console_file($crate::logging::logger::LogLevel::Error, prefix.as_str());
        #[cfg(target_os = "android")]
        {
            $crate::utils::crash_capture::checkpoint("internal failure (see the INTERNAL FAILURE line above); aborting");
            std::process::abort();
        }
        #[cfg(not(target_os = "android"))]
        panic!();
    }};
}
