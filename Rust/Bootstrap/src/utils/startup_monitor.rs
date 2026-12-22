//! On-screen startup indicator and stall watchdog.
//!
//! * Indicator: a TextView added to the activity's decor view from the UI thread. It is driven by a timerfd on the main
//!   looper, so nothing here runs inside `onCreate`, and it needs no extra Java code. It does not take touches, and it
//!   is removed shortly after the game's player loop runs. If the seconds stop counting, the UI thread is blocked.
//!   While it is attached it keeps the screen on: a first launch takes minutes without any touch, and when the screen
//!   times out Android stops the activity, whose surfaceDestroyed then waits for Unity's thread. That thread is busy
//!   with the loader, so the UI thread hangs (ANR) until the loader is done.
//! * Watchdog: a native thread that writes `startup-status.log`. It only reads `/proc/self/task/*`; it never signals,
//!   suspends or interrupts another thread.
//!
//! Progress comes from the checkpoints and from every loader log line (including Cpp2IL and Il2CppInterop output).

use std::{
    collections::HashMap,
    ffi::{c_int, c_void},
    io::Write,
    path::{Path, PathBuf},
    sync::{
        atomic::{AtomicBool, AtomicUsize, Ordering},
        Mutex, OnceLock,
    },
    time::{Duration, Instant},
};

use jni::{
    objects::{GlobalRef, JClass, JObject, JValue},
    JNIEnv, JavaVM,
};

use super::startup_status::{self as st, Action, Status, Watchdog};
use crate::log;

static START: OnceLock<Instant> = OnceLock::new();
static ACTIVE: AtomicBool = AtomicBool::new(false);
static STATUS: Mutex<Option<Status>> = Mutex::new(None);
static JVM: AtomicUsize = AtomicUsize::new(0);

fn now() -> u64 {
    START.get_or_init(Instant::now).elapsed().as_millis() as u64
}

fn update(f: impl FnOnce(&mut Status, u64)) {
    if !ACTIVE.load(Ordering::Relaxed) {
        return;
    }
    let t = now();
    if let Ok(mut s) = STATUS.lock() {
        f(s.get_or_insert_with(Status::default), t);
    }
}

fn snapshot() -> Option<Status> {
    // Never wait on the UI thread for a lock a (possibly suspended) thread holds.
    STATUS.try_lock().ok().and_then(|s| s.clone())
}

pub fn stage(name: &str) {
    let tid = unsafe { libc::gettid() };
    update(|s, t| s.stage(name, tid, t));
}

pub fn line(text: &str) {
    update(|s, t| s.line(text, t));
}

/// Called from JNI_OnLoad (Java main thread), after the log directory exists.
pub fn start(env: &JNIEnv, dir: &Path, unity_player: *mut c_void) {
    let args: Vec<String> = std::env::args().collect();
    let (overlay, watchdog) = (st::overlay_enabled(&args), st::watchdog_enabled(&args));
    if !overlay && !watchdog {
        return;
    }
    now();
    ACTIVE.store(true, Ordering::Relaxed);
    stage("Loader start");

    if watchdog {
        let path = dir.join(st::STATUS_LOG);
        let _ = super::crash_format::rotate(&path, &dir.join(st::PREVIOUS_STATUS_LOG));
        let spawned = std::thread::Builder::new().name("ML-Watchdog".into()).spawn(move || watchdog_loop(path));
        log!("[Startup] watchdog: {}", if spawned.is_ok() { st::STATUS_LOG } else { "could not start its thread" });
    }
    if overlay {
        match env.get_java_vm() {
            Ok(vm) => JVM.store(vm.get_java_vm_pointer() as usize, Ordering::SeqCst),
            Err(_) => return,
        }
        let ok = unsafe { start_overlay_timer(unity_player) };
        log!("[Startup] on-screen indicator: {}", if ok { "scheduled" } else { "not available" });
    }
}

// ---------------------------------------------------------------------------------------------------------------
// On-screen indicator (all of it runs on the Java main thread)

struct Overlay {
    unity_player: *mut c_void,
    view: Option<GlobalRef>,
    failures: u32,
    ticks_after_done: u32,
    focused: bool,
}

const OVERLAY_TICK_MS: i64 = 1000;
/// Keep the final state readable for this long after the first Update.
const OVERLAY_LINGER_TICKS: u32 = 3;
/// The same after a failure, so the reason can be read.
const OVERLAY_FAILED_LINGER_TICKS: u32 = 20;

unsafe fn start_overlay_timer(unity_player: *mut c_void) -> bool {
    let looper = ndk_sys::ALooper_forThread();
    if looper.is_null() || unity_player.is_null() {
        return false;
    }
    let fd = libc::timerfd_create(libc::CLOCK_MONOTONIC, libc::TFD_NONBLOCK | libc::TFD_CLOEXEC);
    if fd < 0 {
        return false;
    }
    let every = libc::timespec { tv_sec: OVERLAY_TICK_MS / 1000, tv_nsec: OVERLAY_TICK_MS % 1000 * 1_000_000 };
    let spec = libc::itimerspec { it_interval: every, it_value: every };
    if libc::timerfd_settime(fd, 0, &spec, std::ptr::null_mut()) != 0 {
        libc::close(fd);
        return false;
    }

    let state = Box::into_raw(Box::new(Overlay { unity_player, view: None, failures: 0, ticks_after_done: 0, focused: true }));
    let added = ndk_sys::ALooper_addFd(
        looper,
        fd,
        ndk_sys::ALOOPER_POLL_CALLBACK,
        ndk_sys::ALOOPER_EVENT_INPUT as c_int,
        Some(overlay_tick),
        state.cast(),
    ) == 1;
    if !added {
        drop(Box::from_raw(state));
        libc::close(fd);
    }
    added
}

/// Looper callback: returns 1 to stay registered, 0 to be removed.
unsafe extern "C" fn overlay_tick(fd: c_int, _events: c_int, data: *mut c_void) -> c_int {
    let mut expirations = [0u8; 8];
    libc::read(fd, expirations.as_mut_ptr().cast(), expirations.len());

    let overlay = &mut *(data as *mut Overlay);
    let keep = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| overlay.tick())).unwrap_or(false);
    if keep {
        return 1;
    }
    drop(Box::from_raw(data as *mut Overlay));
    libc::close(fd);
    0
}

impl Overlay {
    fn tick(&mut self) -> bool {
        let Ok(vm) = (unsafe { JavaVM::from_raw(JVM.load(Ordering::SeqCst) as *mut _) }) else { return false };
        let Ok(mut env) = vm.get_env() else { return false };
        let Some(status) = snapshot() else { return true };

        if status.done() {
            self.ticks_after_done += 1;
        }
        let linger = if status.disabled { OVERLAY_FAILED_LINGER_TICKS } else { OVERLAY_LINGER_TICKS };
        let finished = self.ticks_after_done > linger;
        let text = status.overlay_text(now());

        // The looper gives native callbacks no JNI frame, so local references must be released here.
        let result = env.with_local_frame(16, |env| {
            if finished { self.remove(env) } else { self.show(env, &text) }
        });
        if let Err(e) = result {
            let _ = env.exception_clear();
            self.failures += 1;
            if self.failures == 1 {
                log!("[Startup] on-screen indicator update failed: {e}");
            }
        }
        !finished && self.failures < 5
    }

    fn show(&mut self, env: &mut JNIEnv, text: &str) -> jni::errors::Result<()> {
        if let Some(view) = &self.view {
            // Unity may replace the window content; attach again if the view was dropped.
            let parent = env.call_method(view, "getParent", "()Landroid/view/ViewParent;", &[])?.l()?;
            if parent.is_null() {
                self.view = None;
            }
        }
        if self.view.is_none() {
            let class = unsafe { JClass::from_raw(self.unity_player.cast()) };
            let activity = env.get_static_field(&class, "currentActivity", "Landroid/app/Activity;")?.l()?;
            std::mem::forget(class); // owned by core_android's process-wide global reference
            if activity.is_null() {
                return Ok(());
            }
            let view = create_view(env, &activity)?;
            self.view = Some(env.new_global_ref(view)?);
            log!("[Startup] on-screen indicator attached");
        }
        let view = self.view.as_ref().unwrap();
        let focused = env.call_method(view, "hasWindowFocus", "()Z", &[])?.z()?;
        if focused != self.focused {
            self.focused = focused;
            log!("[Startup] the game window {} input focus", if focused { "gained" } else { "has no" });
        }
        let text = if focused { text.to_owned() } else { format!("{text}\n{}", st::NO_FOCUS_HINT) };
        let text = env.new_string(text)?;
        env.call_method(view, "setText", "(Ljava/lang/CharSequence;)V", &[JValue::Object(&text)])?;
        // Only when something was added above it: every call makes Android lay the window out again, and GameActivity
        // forwards each of those to Unity as an insets change.
        let parent = env.call_method(view, "getParent", "()Landroid/view/ViewParent;", &[])?.l()?;
        let count = env.call_method(&parent, "getChildCount", "()I", &[])?.i()?;
        let index = env.call_method(&parent, "indexOfChild", "(Landroid/view/View;)I", &[JValue::Object(view.as_obj())])?.i()?;
        if index != count - 1 {
            env.call_method(view, "bringToFront", "()V", &[])?;
        }
        Ok(())
    }

    fn remove(&mut self, env: &mut JNIEnv) -> jni::errors::Result<()> {
        let Some(view) = self.view.take() else { return Ok(()) };
        let parent = env.call_method(&view, "getParent", "()Landroid/view/ViewParent;", &[])?.l()?;
        if !parent.is_null() {
            env.call_method(&parent, "removeView", "(Landroid/view/View;)V", &[JValue::Object(view.as_obj())])?;
        }
        log!("[Startup] on-screen indicator removed");
        Ok(())
    }
}

fn create_view<'a>(env: &mut JNIEnv<'a>, activity: &JObject) -> jni::errors::Result<JObject<'a>> {
    const WHITE: i32 = -1;
    const BACKGROUND: i32 = 0xC000_0000_u32 as i32;
    const MATCH_PARENT: i32 = -1;
    const WRAP_CONTENT: i32 = -2;
    const GRAVITY_CENTER_VERTICAL: i32 = 16;

    let view = env.new_object("android/widget/TextView", "(Landroid/content/Context;)V", &[JValue::Object(activity)])?;
    env.call_method(&view, "setTextColor", "(I)V", &[JValue::Int(WHITE)])?;
    env.call_method(&view, "setBackgroundColor", "(I)V", &[JValue::Int(BACKGROUND)])?;
    env.call_method(&view, "setTextSize", "(F)V", &[JValue::Float(14.0)])?;
    env.call_method(&view, "setPadding", "(IIII)V", &[24.into(), 24.into(), 24.into(), 24.into()])?;

    env.call_method(&view, "setKeepScreenOn", "(Z)V", &[JValue::Bool(1)])?;

    let window = env.call_method(activity, "getWindow", "()Landroid/view/Window;", &[])?.l()?;
    let decor = env.call_method(&window, "getDecorView", "()Landroid/view/View;", &[])?.l()?;
    let params = env.new_object(
        "android/widget/FrameLayout$LayoutParams",
        "(III)V",
        &[MATCH_PARENT.into(), WRAP_CONTENT.into(), GRAVITY_CENTER_VERTICAL.into()],
    )?;
    env.call_method(
        &decor,
        "addView",
        "(Landroid/view/View;Landroid/view/ViewGroup$LayoutParams;)V",
        &[JValue::Object(&view), JValue::Object(&params)],
    )?;
    Ok(view)
}

// ---------------------------------------------------------------------------------------------------------------
// Watchdog

const SAMPLE: Duration = Duration::from_secs(1);

fn watchdog_loop(path: PathBuf) {
    let append = |text: &str| {
        if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(&path) {
            let _ = f.write_all(text.as_bytes());
        }
    };
    append(&format!(
        "Startup status, written every {} s by the LemonLoader watchdog; threads are listed when nothing progresses for {} s.\n",
        st::HEARTBEAT_MS / 1000,
        st::STALL_MS / 1000
    ));

    let mut watchdog = Watchdog::default();
    loop {
        std::thread::sleep(SAMPLE);
        let Some(status) = snapshot() else { continue };
        let t = now();
        let wall = chrono::Local::now().format("%H:%M:%S");
        match watchdog.tick(&status, t) {
            Action::None => {}
            Action::Heartbeat => append(&format!("{wall} +{} {}\n", st::clock(t), summary(&status, t))),
            Action::Stall { idle_ms } => {
                log!("[Watchdog] no progress for {} in stage: {}", st::clock(idle_ms), status.stage);
                append(&format!(
                    "{wall} +{} STALL: no progress for {}. {}\n{}",
                    st::clock(t), st::clock(idle_ms), summary(&status, t), thread_report(status.stage_tid)
                ));
            }
        }
        if status.done() {
            let outcome = if status.disabled { "MelonLoader FAILED and is off for this launch" } else { "first Update reached; startup finished" };
            append(&format!("{wall} +{} {outcome}, watchdog stopped. Last error: {}\n", st::clock(t), status.error));
            return;
        }
    }
}

fn summary(s: &Status, t: u64) -> String {
    let own = std::fs::read_to_string("/proc/self/status").unwrap_or_default();
    let system = std::fs::read_to_string("/proc/meminfo").unwrap_or_default();
    let mb = |text: &str, key: &str| st::kb_value(text, key).map_or("?".into(), |v| (v / 1024).to_string());
    format!(
        "stage \"{}\" for {} (tid {}), app memory {} MB, device free {} MB, errors {}, last: {}",
        s.stage, st::clock(t.saturating_sub(s.stage_since)), s.stage_tid,
        mb(&own, "VmRSS"), mb(&system, "MemAvailable"), s.errors, s.message
    )
}

fn read_ticks() -> HashMap<i32, (char, u64)> {
    let Ok(tasks) = std::fs::read_dir("/proc/self/task") else { return HashMap::new() };
    tasks
        .flatten()
        .filter_map(|e| {
            let tid = e.file_name().to_str()?.parse().ok()?;
            Some((tid, st::parse_stat(&std::fs::read_to_string(e.path().join("stat")).ok()?)?))
        })
        .collect()
}

/// Every thread's state, CPU use during one second, kernel wait channel and system call (the last two only where the
/// device lets an app read them).
fn thread_report(stage_tid: i32) -> String {
    let before = read_ticks();
    std::thread::sleep(SAMPLE);
    let mut rows: Vec<(i32, char, u64)> = read_ticks()
        .into_iter()
        .map(|(tid, (state, ticks))| (tid, state, ticks.saturating_sub(before.get(&tid).map_or(ticks, |b| b.1))))
        .collect();
    // The stage's own thread first, then the main thread, then by CPU use.
    let main = std::process::id() as i32;
    rows.sort_by_key(|&(tid, _, ticks)| (tid != stage_tid, tid != main, std::cmp::Reverse(ticks), tid));

    let mut out = String::new();
    for (tid, state, ticks) in rows {
        let read = |name: &str| {
            std::fs::read_to_string(format!("/proc/self/task/{tid}/{name}")).map(|s| s.trim().to_string()).unwrap_or_default()
        };
        let role = if tid == stage_tid { " <- this stage" } else if tid == main { " <- UI thread" } else { "" };
        let syscall = read("syscall");
        out.push_str(&format!(
            "    {tid} \"{}\" {state} {} ({ticks} ticks/s) wchan={} syscall={}{role}\n",
            read("comm"), st::activity(state, ticks), read("wchan"), syscall.split(' ').next().unwrap_or("")
        ));
    }
    out
}
