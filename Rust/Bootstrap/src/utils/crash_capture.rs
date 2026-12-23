//! Crash capture for devices without adb: everything ends up as plain files in `<BASE_DIR>/MelonLoader/`.
//!
//! * `checkpoint()` - always-written startup milestones in Latest-Bootstrap.log; the last one is also recorded for
//!   the crash report.
//! * Fatal-signal reporter (`native-crash.log`) - SIGSEGV/SIGBUS/SIGILL/SIGFPE/SIGABRT/SIGTRAP/SIGSYS. Writes the
//!   signal, fault address, registers, the last checkpoint and a frame-pointer backtrace with module+offset, then
//!   hands the signal to the handler that was installed before it (normally Android's debuggerd, which still writes
//!   the tombstone). It uses only raw syscalls and fixed buffers: no allocation, no locks, no dladdr (a crash inside
//!   dlopen would deadlock on the linker lock), modules come from /proc/self/maps. Handlers installed later (Mono's)
//!   run first. Mono passes native (non-JIT) faults on to this handler only because base_assembly/dotnet.rs turns on
//!   `mono_set_signal_chaining` before the runtime starts; by default Mono on Android calls `exit(-1)` instead.
//! * Previous-run dump at the next launch: ApplicationExitInfo (Android 11+; reason, signal, description) plus the
//!   system's trace of it (`previous-exit-trace.bin`, the tombstone protobuf for a native crash on Android 12+), and
//!   `logcat -d` (the app may read its own log lines, which include the "Fatal signal" line and Mono's messages).
//!
//! * After a failure, all of this and the crashed run's logs are also joined into `<BASE_DIR>/CrashReports/crash-*.txt`,
//!   one file to share from the device.
//!
//! `--melonloader.nocrashreport` turns off the reporter and the dumps; checkpoints are always written.

use std::{
    ffi::{c_int, c_void},
    io::Write,
    path::{Path, PathBuf},
    ptr::{addr_of, addr_of_mut},
    sync::atomic::{AtomicBool, AtomicPtr, AtomicU32, AtomicUsize, Ordering},
};

use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};

use super::crash_format::{self as fmt, apply_maps_line, Frame, SigBuf, EMPTY_FRAME};
use crate::log;

// ---------------------------------------------------------------------------------------------------------------
// Checkpoints

static CHECKPOINT_PTR: AtomicPtr<u8> = AtomicPtr::new(std::ptr::null_mut());
static CHECKPOINT_LEN: AtomicUsize = AtomicUsize::new(0);

/// Records a startup milestone: written to Latest-Bootstrap.log at Info level (always on) and remembered for the
/// crash report, so a crash between two checkpoints is located even when nothing else was logged.
pub fn checkpoint(name: &'static str) {
    CHECKPOINT_LEN.store(name.len(), Ordering::SeqCst);
    CHECKPOINT_PTR.store(name.as_ptr() as *mut u8, Ordering::SeqCst);
    super::startup_monitor::stage(name);
    log!("[Checkpoint] {name}");
}

/// Logs which OS thread a stage runs on (tid and the 15-character kernel thread name). Under GameActivity, Unity's
/// main loop runs on a natively created thread, where JNI FindClass cannot see the app's classes.
pub fn log_thread(stage: &str) {
    let tid = unsafe { libc::gettid() };
    let mut name = [0u8; 16];
    unsafe { libc::prctl(16 /* PR_GET_NAME */, name.as_mut_ptr() as libc::c_ulong, 0, 0, 0) };
    let len = name.iter().position(|&b| b == 0).unwrap_or(name.len());
    let main = if tid == unsafe { libc::getpid() } { ", the process main thread" } else { "" };
    log!("[Thread] {stage}: tid {tid} \"{}\"{main}", String::from_utf8_lossy(&name[..len]));
}

fn last_checkpoint(buf: &mut SigBuf) {
    let p = CHECKPOINT_PTR.load(Ordering::SeqCst);
    let n = CHECKPOINT_LEN.load(Ordering::SeqCst).min(160);
    if p.is_null() {
        buf.str("(none)");
    } else {
        buf.bytes(unsafe { std::slice::from_raw_parts(p, n) });
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Fatal-signal reporter

const SIGNALS: [c_int; 7] = [libc::SIGSEGV, libc::SIGBUS, libc::SIGILL, libc::SIGFPE, libc::SIGABRT, libc::SIGTRAP, libc::SIGSYS];
const MAX_REPORTS: u32 = 4;
const MAX_FRAMES: usize = 32;
const MAX_STACK_SPAN: u64 = 8 << 20;

static INSTALLED: AtomicBool = AtomicBool::new(false);
static BUSY: AtomicBool = AtomicBool::new(false);
static REPORTS: AtomicU32 = AtomicU32::new(0);
static mut CRASH_PATH: [u8; 512] = [0; 512];
static mut MAPS_PATH: [u8; 16] = *b"/proc/self/maps\0";
static mut PREVIOUS: [Option<libc::sigaction>; 32] = [None; 32];
static mut REPORT: SigBuf = SigBuf::new();
static mut MAPS_CHUNK: [u8; 4096] = [0; 4096];
static mut MAPS_LINE: [u8; 512] = [0; 512];

static mut FRAMES: [Frame; MAX_FRAMES + 2] = [EMPTY_FRAME; MAX_FRAMES + 2];

/// Installs the reporter once per process. Keeps the previous run's report as native-crash.previous.log and returns
/// whether that run left one; an older one is removed, so that it is not taken for the previous run's.
pub fn install_signal_reporter(dir: &Path) -> bool {
    if INSTALLED.swap(true, Ordering::SeqCst) {
        return false;
    }
    let path = dir.join(fmt::CRASH_LOG);
    let previous = dir.join(fmt::PREVIOUS_CRASH_LOG);
    let crashed = fmt::rotate(&path, &previous).unwrap_or(false);
    if !crashed {
        let _ = std::fs::remove_file(&previous);
    }
    let bytes = path.as_os_str().as_encoded_bytes();
    unsafe {
        let dst = &mut *addr_of_mut!(CRASH_PATH);
        if bytes.len() >= dst.len() {
            log!("[CrashReport] path too long, reporter not installed");
            return crashed;
        }
        dst[..bytes.len()].copy_from_slice(bytes);
        dst[bytes.len()] = 0;

        let mut installed = 0;
        for &sig in SIGNALS.iter() {
            let mut action: libc::sigaction = std::mem::zeroed();
            action.sa_sigaction = handler as *const () as usize;
            action.sa_flags = libc::SA_SIGINFO | libc::SA_ONSTACK | libc::SA_RESTART;
            libc::sigemptyset(&mut action.sa_mask);
            let mut old: libc::sigaction = std::mem::zeroed();
            if libc::sigaction(sig, &action, &mut old) == 0 {
                (*addr_of_mut!(PREVIOUS))[sig as usize] = Some(old);
                installed += 1;
            }
        }
        log!("[CrashReport] fatal-signal reporter installed for {installed} signals -> {}", path.display());
    }
    crashed
}

extern "C" fn handler(sig: c_int, info: *mut libc::siginfo_t, ctx: *mut c_void) {
    unsafe {
        let saved_errno = *libc::__errno();
        if REPORTS.fetch_add(1, Ordering::SeqCst) < MAX_REPORTS && !BUSY.swap(true, Ordering::SeqCst) {
            write_report(sig, info, ctx);
            BUSY.store(false, Ordering::SeqCst);
        }
        chain(sig, info, ctx);
        *libc::__errno() = saved_errno;
    }
}

unsafe fn chain(sig: c_int, info: *mut libc::siginfo_t, ctx: *mut c_void) {
    let prev = match (*addr_of!(PREVIOUS)).get(sig as usize).copied().flatten() {
        Some(p) => p,
        None => libc::sigaction { sa_sigaction: libc::SIG_DFL, ..std::mem::zeroed() },
    };
    if prev.sa_sigaction == libc::SIG_IGN {
        return;
    }
    if prev.sa_sigaction == libc::SIG_DFL {
        // Let the default action (and debuggerd's tombstone, if it was the default) happen: the signal is blocked
        // while we run, so it is delivered with the default disposition as soon as we return.
        let mut dfl: libc::sigaction = std::mem::zeroed();
        dfl.sa_sigaction = libc::SIG_DFL;
        libc::sigaction(sig, &dfl, std::ptr::null_mut());
        libc::raise(sig);
        return;
    }
    if prev.sa_flags & libc::SA_SIGINFO != 0 {
        let f: extern "C" fn(c_int, *mut libc::siginfo_t, *mut c_void) = std::mem::transmute(prev.sa_sigaction);
        f(sig, info, ctx);
    } else {
        let f: extern "C" fn(c_int) = std::mem::transmute(prev.sa_sigaction);
        f(sig);
    }
}

unsafe fn write_report(sig: c_int, info: *mut libc::siginfo_t, ctx: *mut c_void) {
    let fd = libc::open(addr_of!(CRASH_PATH) as *const libc::c_char, libc::O_WRONLY | libc::O_CREAT | libc::O_APPEND | libc::O_CLOEXEC, 0o644);
    if fd < 0 {
        return;
    }
    let b = &mut *addr_of_mut!(REPORT);
    let code = if info.is_null() { 0 } else { (*info).si_code };
    let fault = if info.is_null() { 0 } else { (*info).si_addr() as u64 };

    b.clear();
    b.str("==== LemonLoader native crash report ====\n");
    b.str("signal ").dec(sig as i64).str(" (").str(fmt::signal_name(sig)).str("), code ").dec(code as i64);
    let code_name = fmt::si_code_name(sig, code);
    if !code_name.is_empty() {
        b.str(" ").str(code_name);
    }
    b.str(", fault address ").hex(fault).str("\n");
    b.str("pid ").dec(libc::getpid() as i64).str(", tid ").dec(libc::gettid() as i64).str("\n");
    b.str("last checkpoint: ");
    last_checkpoint(b);
    b.str("\n(If the app kept running after this, a later handler dealt with the signal and this is not a crash.)\n");
    flush(fd, b);

    let frames = &mut *addr_of_mut!(FRAMES);
    let mut count = 0;
    #[cfg(target_arch = "aarch64")]
    if !ctx.is_null() {
        let mc = &(*(ctx as *const libc::ucontext_t)).uc_mcontext;
        b.str("pc ").hex(mc.pc).str("  lr ").hex(mc.regs[30]).str("  sp ").hex(mc.sp).str("  fp ").hex(mc.regs[29]).str("\n");
        for i in 0..29 {
            b.str(if i < 10 { "x0" } else { "x" }).dec(i as i64).str(" ").hex(mc.regs[i]);
            b.str(if i % 4 == 3 { "\n" } else { "  " });
        }
        b.str("\n");
        flush(fd, b);

        frames[0] = Frame { addr: mc.pc, ..EMPTY_FRAME };
        frames[1] = Frame { addr: mc.regs[30], ..EMPTY_FRAME };
        count = 2;
        // AArch64 frame records: [fp] = caller's fp, [fp + 8] = return address. Bounded and sanity-checked; a bad
        // pointer here can still fault, but everything above is already on disk.
        let (sp, mut fp, mut prev_fp) = (mc.sp, mc.regs[29], 0u64);
        while count < frames.len() && fmt::plausible_frame(fp, prev_fp, sp, MAX_STACK_SPAN) {
            let ret = *((fp + 8) as *const u64);
            if ret == 0 {
                break;
            }
            frames[count] = Frame { addr: ret & 0x00FF_FFFF_FFFF_FFFF, ..EMPTY_FRAME };
            count += 1;
            prev_fp = fp;
            fp = *(fp as *const u64);
        }
    }

    if count > 0 {
        resolve_frames(&mut frames[..count]);
        b.str("backtrace (pc, lr, then frame-pointer chain; module offsets are file offsets as in a tombstone):\n");
        for (i, f) in frames[..count].iter().enumerate() {
            b.str(if i < 10 { "  #0" } else { "  #" }).dec(i as i64).str(" ").hex(f.addr).str("  ");
            if f.found {
                b.bytes(&f.path[..f.path_len]).str(" +").hex(f.addr - f.start + f.file_offset);
            } else {
                b.str("<unknown>");
            }
            b.str("\n");
            if i % 8 == 7 {
                flush(fd, b);
            }
        }
    }
    b.str("==== end of report ====\n\n");
    flush(fd, b);
    libc::fsync(fd);
    libc::close(fd);
}

unsafe fn flush(fd: c_int, b: &mut SigBuf) {
    let bytes = b.as_bytes();
    let mut done = 0;
    while done < bytes.len() {
        let n = libc::write(fd, bytes[done..].as_ptr() as *const c_void, bytes.len() - done);
        if n <= 0 {
            break;
        }
        done += n as usize;
    }
    b.clear();
}

/// One pass over /proc/self/maps with read(2), resolving every frame's mapping.
unsafe fn resolve_frames(frames: &mut [Frame]) {
    let fd = libc::open(addr_of!(MAPS_PATH) as *const libc::c_char, libc::O_RDONLY | libc::O_CLOEXEC);
    if fd < 0 {
        return;
    }
    let chunk = &mut *addr_of_mut!(MAPS_CHUNK);
    let line = &mut *addr_of_mut!(MAPS_LINE);
    let mut line_len = 0usize;
    loop {
        let n = libc::read(fd, chunk.as_mut_ptr() as *mut c_void, chunk.len());
        if n <= 0 {
            break;
        }
        for &c in &chunk[..n as usize] {
            if c == b'\n' {
                apply_maps_line(&line[..line_len], frames);
                line_len = 0;
            } else if line_len < line.len() {
                line[line_len] = c;
                line_len += 1;
            }
        }
    }
    libc::close(fd);
}


// ---------------------------------------------------------------------------------------------------------------
// Previous run: ApplicationExitInfo and logcat

/// Writes why the previous process of this app ended (Android 11+) to previous-exit-info.txt, and the system's trace
/// for a native crash or ANR to previous-exit-trace.bin. Never fails the launch; problems are written to the file.
/// Returns whether the previous process ended by a failure.
pub fn dump_previous_exit_info(env: &mut JNIEnv, dir: &Path) -> bool {
    let out_path = dir.join(fmt::EXIT_INFO_LOG);
    let trace_path = dir.join(fmt::EXIT_TRACE_FILE);
    let _ = std::fs::remove_file(&trace_path);
    let mut lines: Vec<String> = Vec::new();
    lines.push(format!("Written at {} by LemonLoader's bootstrap at the start of this launch.", chrono::Local::now().format("%Y-%m-%d %H:%M:%S")));
    lines.push("Describes earlier processes of this app, newest first (android.app.ApplicationExitInfo).".into());

    let result = exit_info_lines(env, &trace_path, &mut lines);
    if env.exception_check().unwrap_or(false) {
        let _ = env.exception_clear();
    }
    let failed = result.unwrap_or_else(|e| {
        lines.push(format!("Could not read ApplicationExitInfo: {e}"));
        false
    });
    let summary = lines.get(2).cloned().unwrap_or_default();
    let _ = std::fs::write(&out_path, lines.join("\n") + "\n");
    log!("[CrashReport] previous exit: {} -> {}", if summary.is_empty() { "(none)" } else { &summary }, out_path.display());
    failed
}

/// Writes CrashReports/crash-*.txt for the previous run. Returns its path, for the system log to be added.
pub fn share_report(base: &Path) -> Option<PathBuf> {
    match fmt::write_report(base, &chrono::Local::now().format("%Y%m%d-%H%M%S").to_string()) {
        Ok(path) => {
            log!("[CrashReport] the previous run failed; report to share: {}", path.display());
            Some(path)
        }
        Err(e) => {
            log!("[CrashReport] could not write the report: {e}");
            None
        }
    }
}

fn exit_info_lines(env: &mut JNIEnv, trace_path: &PathBuf, lines: &mut Vec<String>) -> Result<bool, Box<dyn std::error::Error>> {
    let version = env.find_class("android/os/Build$VERSION")?;
    let sdk = env.get_static_field(&version, "SDK_INT", "I")?.i()?;
    if sdk < 30 {
        lines.push(format!("Not available: Android API {sdk} (ApplicationExitInfo needs API 30, Android 11)."));
        return Ok(false);
    }

    let unity = env.find_class("com/unity3d/player/UnityPlayer")?;
    let activity = env.get_static_field(&unity, "currentActivity", "Landroid/app/Activity;")?.l()?;
    if activity.is_null() {
        return Err("UnityPlayer.currentActivity is null".into());
    }
    let service = env.new_string("activity")?;
    let am = env
        .call_method(&activity, "getSystemService", "(Ljava/lang/String;)Ljava/lang/Object;", &[JValue::Object(&service)])?
        .l()?;
    let list = env
        .call_method(&am, "getHistoricalProcessExitReasons", "(Ljava/lang/String;II)Ljava/util/List;",
            &[JValue::Object(&JObject::null()), JValue::Int(0), JValue::Int(3)])?
        .l()?;
    let size = env.call_method(&list, "size", "()I", &[])?.i()?;
    if size == 0 {
        lines.push("No earlier process recorded (first launch since install, or the record was cleared).".into());
        return Ok(false);
    }

    let mut failed = false;
    for i in 0..size {
        let info = env.call_method(&list, "get", "(I)Ljava/lang/Object;", &[JValue::Int(i)])?.l()?;
        let reason = env.call_method(&info, "getReason", "()I", &[])?.i()?;
        let status = env.call_method(&info, "getStatus", "()I", &[])?.i()?;
        let pid = env.call_method(&info, "getPid", "()I", &[])?.i()?;
        if i == 0 {
            let importance = env.call_method(&info, "getImportance", "()I", &[])?.i()?;
            failed = fmt::is_failure(reason, status, importance);
        }
        let millis = env.call_method(&info, "getTimestamp", "()J", &[])?.j()?;
        let when = chrono::DateTime::from_timestamp_millis(millis)
            .map(|t| t.with_timezone(&chrono::Local).format("%Y-%m-%d %H:%M:%S%.3f").to_string())
            .unwrap_or_else(|| millis.to_string());
        let desc = env.call_method(&info, "getDescription", "()Ljava/lang/String;", &[])?.l()?;
        let desc = if desc.is_null() { String::new() } else { env.get_string(&desc.into())?.into() };
        let signal = if reason == 2 || reason == 5 { format!(" ({})", fmt::signal_name(status)) } else { String::new() };
        lines.push(format!("#{i} {when} pid {pid}: reason {reason} {}, status {status}{signal}{}",
            fmt::exit_reason_name(reason), if desc.is_empty() { String::new() } else { format!(", description: {desc}") }));
        let full = env.call_method(&info, "toString", "()Ljava/lang/String;", &[])?.l()?;
        if !full.is_null() {
            let full: String = env.get_string(&full.into())?.into();
            lines.push(format!("    {full}"));
        }

        if i == 0 && (reason == 5 || reason == 6) {
            match read_trace(env, &info) {
                Ok(Some(bytes)) => {
                    std::fs::write(trace_path, &bytes)?;
                    lines.push(format!("    system trace saved: {} ({} bytes; native crash = tombstone protobuf, ANR = text)",
                        trace_path.display(), bytes.len()));
                }
                Ok(None) => lines.push("    no system trace for this exit (needs Android 12+ for native crashes)".into()),
                Err(e) => lines.push(format!("    reading the system trace failed: {e}")),
            }
        }
    }
    Ok(failed)
}

fn read_trace(env: &mut JNIEnv, info: &JObject) -> Result<Option<Vec<u8>>, Box<dyn std::error::Error>> {
    let stream = env.call_method(info, "getTraceInputStream", "()Ljava/io/InputStream;", &[])?.l()?;
    if stream.is_null() {
        return Ok(None);
    }
    let chunk = env.new_byte_array(64 * 1024)?;
    let mut out = Vec::new();
    loop {
        let n = env.call_method(&stream, "read", "([B)I", &[JValue::Object(&chunk)])?.i()?;
        if n < 0 || out.len() > 16 << 20 {
            break;
        }
        let mut buf = vec![0i8; n as usize];
        env.get_byte_array_region(&chunk, 0, &mut buf)?;
        out.extend(buf.iter().map(|&b| b as u8));
    }
    let _ = env.call_method(&stream, "close", "()V", &[]);
    Ok(Some(out))
}

/// Saves `logcat -d` to previous-logcat.txt on a background thread. Apps may read their own log lines, so this holds
/// the previous process's lines that are still in the buffer (libc's "Fatal signal" line, Mono and Unity messages).
/// They are also added to `report`, if there is one.
pub fn dump_logcat_async(dir: &Path, report: Option<PathBuf>) {
    let path = dir.join(fmt::LOGCAT_FILE);
    std::thread::spawn(move || {
        let result = std::process::Command::new("logcat").args(["-d", "-v", "threadtime", "-t", "5000"]).output();
        let text = match result {
            Ok(o) => {
                let mut t = o.stdout;
                if !o.stderr.is_empty() {
                    t.extend_from_slice(b"\n--- logcat stderr ---\n");
                    t.extend_from_slice(&o.stderr);
                }
                t
            }
            Err(e) => format!("could not run logcat: {e}\n").into_bytes(),
        };
        if let Ok(mut f) = std::fs::File::create(&path) {
            let _ = f.write_all(&text);
        }
        if let Some(mut f) = report.and_then(|r| std::fs::OpenOptions::new().append(true).open(r).ok()) {
            let _ = f.write_all(b"\n===== system log of the game =====\n");
            let _ = f.write_all(&text);
        }
    });
}
