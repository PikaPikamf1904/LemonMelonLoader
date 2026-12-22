//! Startup progress state shared by the on-screen indicator and the stall watchdog (`startup_monitor.rs`).
//!
//! Pure `std`: no Android APIs, so the logic is unit-testable on a desktop host. All times are milliseconds since the
//! monitor started; the caller supplies them.

/// Turns off the on-screen indicator.
pub const NO_OVERLAY_ARG: &str = "--melonloader.nostartupoverlay";
/// Turns off the watchdog and startup-status.log.
pub const NO_WATCHDOG_ARG: &str = "--melonloader.nostartupwatchdog";
/// Written next to Latest-Bootstrap.log.
pub const STATUS_LOG: &str = "startup-status.log";
pub const PREVIOUS_STATUS_LOG: &str = "startup-status.previous.log";
/// The support module logs this from its first `Update`: the player loop runs with MelonLoader's component in it.
pub const FIRST_UPDATE_MARKER: &str = "[Startup] first Update reached";
/// Unity does not run its loop, and so never loads the first scene, while its window has no focus.
pub const NO_FOCUS_HINT: &str = "Paused: the game window has no focus. Close any dialog or panel on top of it.";
/// Start of the assembly generation stage's name (invoke_hook/il2cpp.rs).
pub const GENERATION_STAGE: &str = "PreStart:";
/// NativeHost logs this when a stage failed (NativeEntryPoint.cs, Disable).
pub const DISABLED_MARKER: &str = "MelonLoader is disabled for this launch";
/// Colour MelonLogger uses for error lines; the console text has no other error mark.
const ERROR_COLOUR: &str = "\u{1b}[38;2;205;92;92m";

/// No progress for this long is reported as a stall; later reports of the same stall back off (x2, up to x16).
pub const STALL_MS: u64 = 30_000;
pub const HEARTBEAT_MS: u64 = 15_000;
const MAX_MESSAGE_CHARS: usize = 160;

pub fn overlay_enabled(args: &[String]) -> bool {
    !args.iter().any(|a| a == NO_OVERLAY_ARG)
}

pub fn watchdog_enabled(args: &[String]) -> bool {
    !args.iter().any(|a| a == NO_WATCHDOG_ARG)
}

#[derive(Clone, Debug, Default)]
pub struct Status {
    pub stage: String,
    pub stage_since: u64,
    /// OS thread that reported the current stage; the one a stalled stage is waiting for.
    pub stage_tid: i32,
    pub message: String,
    pub last_progress: u64,
    pub error: String,
    pub errors: u32,
    pub done_at: Option<u64>,
    /// MelonLoader failed and switched itself off; the game runs without it.
    pub disabled: bool,
}

impl Status {
    pub fn stage(&mut self, name: &str, tid: i32, now: u64) {
        self.stage = clean(name);
        self.stage_since = now;
        self.stage_tid = tid;
        self.message.clear();
        self.last_progress = now;
    }

    /// A log line. Every line counts as progress; error lines are also kept as the last error.
    pub fn line(&mut self, raw: &str, now: u64) {
        let text = clean(raw);
        if text.is_empty() {
            return;
        }
        self.last_progress = now;
        if text.contains(FIRST_UPDATE_MARKER) {
            self.done_at.get_or_insert(now);
        }
        if text.contains(DISABLED_MARKER) {
            self.disabled = true;
            self.done_at.get_or_insert(now);
        } else if is_error(&text) || raw.starts_with(ERROR_COLOUR) {
            self.errors += 1;
            self.error = text.clone();
        }
        self.message = text;
    }

    pub fn done(&self) -> bool {
        self.done_at.is_some()
    }

    /// Text of the on-screen indicator.
    pub fn overlay_text(&self, now: u64) -> String {
        let mut t = format!("LemonLoader  {}\n", clock(now));
        if self.disabled {
            t.push_str("MelonLoader failed to start; the game continues without mods. See Latest-Bootstrap.log.");
        } else if self.done() {
            t.push_str("Running");
        } else {
            t.push_str(&format!("{} ({})", self.stage, clock(now.saturating_sub(self.stage_since))));
            if !self.message.is_empty() {
                t.push_str(&format!("\n{}", self.message));
            }
            if self.stage.starts_with(GENERATION_STAGE) {
                t.push_str("\nKeep this app open and in front until this is done.");
            }
            let idle = now.saturating_sub(self.last_progress);
            if idle >= STALL_MS {
                t.push_str(&format!("\nNo progress for {}", clock(idle)));
            }
        }
        if self.errors > 0 {
            t.push_str(&format!("\nErrors: {}. Last: {}", self.errors, self.error));
        }
        t
    }
}

/// Decides when to write heartbeats and stall reports.
#[derive(Default)]
pub struct Watchdog {
    last_heartbeat: Option<u64>,
    stalled_progress: Option<u64>,
    next_report: u64,
    step: u64,
}

#[derive(Debug, PartialEq, Eq)]
pub enum Action {
    None,
    Heartbeat,
    Stall { idle_ms: u64 },
}

impl Watchdog {
    pub fn tick(&mut self, status: &Status, now: u64) -> Action {
        let idle = now.saturating_sub(status.last_progress);
        if idle >= STALL_MS && !status.done() {
            if self.stalled_progress != Some(status.last_progress) {
                self.stalled_progress = Some(status.last_progress);
                self.step = STALL_MS;
                self.next_report = now;
            }
            if now >= self.next_report {
                self.next_report = now + self.step;
                self.step = (self.step * 2).min(STALL_MS * 16);
                self.last_heartbeat = Some(now);
                return Action::Stall { idle_ms: idle };
            }
        }
        if self.last_heartbeat.is_none_or(|t| now.saturating_sub(t) >= HEARTBEAT_MS) {
            self.last_heartbeat = Some(now);
            return Action::Heartbeat;
        }
        Action::None
    }
}

/// `state` and CPU ticks (user + system) from a `/proc/<pid>/task/<tid>/stat` line. The thread name may contain
/// spaces and parentheses, so fields are counted from the last ')'.
pub fn parse_stat(line: &str) -> Option<(char, u64)> {
    let rest = &line[line.rfind(')')? + 1..];
    let f: Vec<&str> = rest.split_whitespace().collect();
    let state = f.first()?.chars().next()?;
    Some((state, f.get(11)?.parse::<u64>().ok()? + f.get(12)?.parse::<u64>().ok()?))
}

/// What a thread's state and CPU use over the sampling window say about it.
pub fn activity(state: char, ticks: u64) -> &'static str {
    match (state, ticks) {
        (_, 1..) => "busy",
        ('R', _) => "runnable",
        ('D', _) => "waiting on I/O",
        ('T' | 't', _) => "stopped",
        ('Z', _) => "exited",
        _ => "waiting",
    }
}

/// Value in kB of a `Key:   123 kB` line (/proc/meminfo, /proc/self/status).
pub fn kb_value(text: &str, key: &str) -> Option<u64> {
    text.lines()
        .find_map(|l| l.strip_prefix(key)?.strip_prefix(':'))
        .and_then(|v| v.split_whitespace().next()?.parse().ok())
}

pub fn clock(ms: u64) -> String {
    format!("{}:{:02}", ms / 60_000, ms / 1000 % 60)
}

fn is_error(text: &str) -> bool {
    text.contains("[ERROR]") || text.contains("Caught exception invoking") || text.contains("Unhandled exception") || text.contains("INTERNAL FAILURE")
}

/// First non-empty line without ANSI colour sequences, shortened for the screen.
fn clean(raw: &str) -> String {
    let mut out = String::new();
    let mut chars = raw.chars();
    while let Some(c) = chars.next() {
        if c == '\u{1b}' {
            for e in chars.by_ref() {
                if e.is_ascii_alphabetic() {
                    break;
                }
            }
        } else if c == '\n' || c == '\r' {
            if !out.trim().is_empty() {
                break;
            }
        } else if !c.is_control() {
            out.push(c);
        }
    }
    let out = out.trim();
    if out.chars().count() > MAX_MESSAGE_CHARS {
        out.chars().take(MAX_MESSAGE_CHARS - 3).collect::<String>() + "..."
    } else {
        out.to_string()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn started() -> Status {
        let mut s = Status::default();
        s.stage("PreStart", 42, 1_000);
        s
    }

    #[test]
    fn overlay_shows_stage_time_message_and_error() {
        let mut s = started();
        s.line("\u{1b}[32m[00:01]\u{1b}[0m Processing 5/10\r\nsecond line", 60_000);
        let t = s.overlay_text(66_000);
        assert_eq!(t, "LemonLoader  1:06\nPreStart (1:05)\n[00:01] Processing 5/10");
        s.line("[x] [ERROR] boom", 67_000);
        let t = s.overlay_text(68_000);
        assert!(t.ends_with("Errors: 1. Last: [x] [ERROR] boom"), "{t}");
        // A later normal line does not hide the error.
        s.line("fine", 69_000);
        assert!(s.overlay_text(70_000).contains("[ERROR] boom"));
    }

    #[test]
    fn overlay_reports_missing_progress() {
        let s = started();
        assert!(!s.overlay_text(1_000 + STALL_MS - 1).contains("No progress"));
        assert!(s.overlay_text(1_000 + STALL_MS).contains("No progress for 0:30"));
    }

    #[test]
    fn first_update_marks_done_once() {
        let mut s = started();
        s.line(&format!("[t] {FIRST_UPDATE_MARKER}"), 5_000);
        s.line(&format!("[t] {FIRST_UPDATE_MARKER}"), 9_000);
        assert_eq!(s.done_at, Some(5_000));
        assert!(s.overlay_text(9_000).contains("Running"));
    }

    #[test]
    fn generation_asks_to_keep_the_app_open() {
        let mut s = started();
        assert!(!s.overlay_text(1_500).contains("Keep this app open"));
        s.stage("PreStart: Il2Cpp assembly generation (first launch can take minutes)", 7, 2_000);
        assert!(s.overlay_text(3_000).contains("Keep this app open"));
    }

    #[test]
    fn a_failed_stage_ends_startup_and_shows_the_reason() {
        let mut s = started();
        s.line("[NewEntryPoint] Caught exception invoking PreStart! System.Exception: x\n   at Y", 5_000);
        s.line(&format!("[NewEntryPoint] {DISABLED_MARKER}; the game continues without mods."), 5_001);
        assert!(s.done() && s.disabled);
        let t = s.overlay_text(6_000);
        assert!(t.contains("continues without mods") && t.contains("Errors: 1. Last: [NewEntryPoint] Caught"), "{t}");
    }

    #[test]
    fn melonlogger_errors_are_recognised_by_colour() {
        let mut s = started();
        s.line("\u{1b}[38;2;205;92;92m[\u{1b}[0mbad", 2_000);
        s.line("\u{1b}[38;2;211;211;211m[\u{1b}[0mgood", 3_000);
        assert_eq!((s.errors, s.error.as_str()), (1, "[bad"));
    }

    #[test]
    fn watchdog_reports_a_stall_with_backoff_and_rearms_after_progress() {
        let mut s = started();
        let mut w = Watchdog::default();
        let mut reports = Vec::new();
        for now in (1_000..300_000).step_by(1_000) {
            if let Action::Stall { .. } = w.tick(&s, now) {
                reports.push(now);
            }
        }
        assert_eq!(reports, vec![31_000, 61_000, 121_000, 241_000]);
        s.line("moving again", 300_000);
        assert_eq!(w.tick(&s, 329_000), Action::Heartbeat);
        assert_eq!(w.tick(&s, 330_000), Action::Stall { idle_ms: STALL_MS });
    }

    #[test]
    fn watchdog_is_quiet_once_running() {
        let mut s = started();
        s.line(FIRST_UPDATE_MARKER, 2_000);
        let mut w = Watchdog::default();
        assert_eq!(w.tick(&s, 500_000), Action::Heartbeat);
        assert_eq!(w.tick(&s, 501_000), Action::None);
    }

    #[test]
    fn stat_with_odd_thread_names() {
        let line = "12 (a) b (c)) S 1 2 3 4 5 6 7 8 9 10 30 12 0 0 20 0 5";
        assert_eq!(parse_stat(line), Some(('S', 42)));
        assert_eq!(parse_stat("garbage"), None);
        assert_eq!(parse_stat("1 (x) S 1"), None);
    }

    #[test]
    fn thread_activity() {
        assert_eq!(activity('S', 0), "waiting");
        assert_eq!(activity('S', 3), "busy");
        assert_eq!(activity('R', 0), "runnable");
        assert_eq!(activity('D', 0), "waiting on I/O");
    }

    #[test]
    fn memory_values() {
        assert_eq!(kb_value("MemTotal:  10 kB\nMemAvailable:   1234 kB\n", "MemAvailable"), Some(1234));
        assert_eq!(kb_value("VmRSS: 5 kB", "VmSwap"), None);
    }

    #[test]
    fn messages_are_shortened_on_character_boundaries() {
        let mut s = started();
        s.line(&"é".repeat(500), 2_000);
        assert_eq!(s.message.chars().count(), MAX_MESSAGE_CHARS);
        s.line("\n\n", 90_000);
        assert_eq!(s.last_progress, 2_000, "empty lines are not progress");
    }

    #[test]
    fn opt_outs() {
        assert!(overlay_enabled(&[]) && watchdog_enabled(&[]));
        assert!(!overlay_enabled(&[NO_OVERLAY_ARG.into()]));
        assert!(!watchdog_enabled(&[NO_WATCHDOG_ARG.into()]));
    }
}
