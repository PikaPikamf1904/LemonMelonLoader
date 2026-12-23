//! Pure, std-only helpers for the crash reporter (`crash_capture`), kept separate so they can be unit-tested on the
//! host (tools/test-host-diag.sh). Everything used from the signal handler (`SigBuf`, `signal_name`, `si_code_name`)
//! is allocation-free and does no locking, so it is async-signal-safe.

/// Launch option that turns off the fatal-signal reporter and the previous-run exit dump.
pub const NO_CRASH_REPORT_ARG: &str = "--melonloader.nocrashreport";

/// Files written next to Latest-Bootstrap.log (`<BASE_DIR>/MelonLoader/`).
pub const CRASH_LOG: &str = "native-crash.log";
pub const PREVIOUS_CRASH_LOG: &str = "native-crash.previous.log";
pub const EXIT_INFO_LOG: &str = "previous-exit-info.txt";
pub const EXIT_TRACE_FILE: &str = "previous-exit-trace.bin";
pub const LOGCAT_FILE: &str = "previous-logcat.txt";
pub const PREVIOUS_BOOTSTRAP_LOG: &str = "Previous-Bootstrap.log";

/// Folder next to `MelonLoader`, with one text file per crash. The other files are replaced at every launch.
pub const REPORTS_DIR: &str = "CrashReports";
const KEEP_REPORTS: usize = 10;
const REPORT_PART_LIMIT: u64 = 1 << 20;

pub fn crash_report_enabled(args: &[String]) -> bool {
    !args.iter().any(|a| a == NO_CRASH_REPORT_ARG)
}

/// Fixed-size text buffer for building a report inside a signal handler. Writes past the end are dropped.
pub struct SigBuf {
    buf: [u8; 4096],
    len: usize,
}

impl Default for SigBuf {
    fn default() -> Self {
        Self::new()
    }
}

impl SigBuf {
    pub const fn new() -> Self {
        Self { buf: [0; 4096], len: 0 }
    }

    pub fn as_bytes(&self) -> &[u8] {
        &self.buf[..self.len]
    }

    pub fn clear(&mut self) {
        self.len = 0;
    }

    pub fn bytes(&mut self, b: &[u8]) -> &mut Self {
        let n = b.len().min(self.buf.len() - self.len);
        self.buf[self.len..self.len + n].copy_from_slice(&b[..n]);
        self.len += n;
        self
    }

    pub fn str(&mut self, s: &str) -> &mut Self {
        self.bytes(s.as_bytes())
    }

    /// `0x` followed by 16 lower-case hex digits, so addresses line up.
    pub fn hex(&mut self, v: u64) -> &mut Self {
        let mut tmp = [0u8; 18];
        tmp[0] = b'0';
        tmp[1] = b'x';
        for i in 0..16 {
            let nibble = ((v >> ((15 - i) * 4)) & 0xF) as u8;
            tmp[2 + i] = if nibble < 10 { b'0' + nibble } else { b'a' + nibble - 10 };
        }
        self.bytes(&tmp)
    }

    pub fn dec(&mut self, v: i64) -> &mut Self {
        let mut tmp = [0u8; 20];
        let mut i = tmp.len();
        let neg = v < 0;
        let mut u = v.unsigned_abs();
        loop {
            i -= 1;
            tmp[i] = b'0' + (u % 10) as u8;
            u /= 10;
            if u == 0 {
                break;
            }
        }
        if neg {
            self.bytes(b"-");
        }
        self.bytes(&tmp[i..])
    }

    /// A NUL-terminated C string, at most `max` bytes of it.
    ///
    /// # Safety
    /// `p` must be null or point to a readable NUL-terminated string.
    pub unsafe fn c_str(&mut self, p: *const std::ffi::c_char, max: usize) -> &mut Self {
        if p.is_null() {
            return self.str("?");
        }
        let mut n = 0;
        while n < max && *p.add(n) != 0 {
            n += 1;
        }
        self.bytes(std::slice::from_raw_parts(p as *const u8, n))
    }
}

pub fn signal_name(sig: i32) -> &'static str {
    match sig {
        4 => "SIGILL",
        5 => "SIGTRAP",
        6 => "SIGABRT",
        7 => "SIGBUS",
        8 => "SIGFPE",
        11 => "SIGSEGV",
        31 => "SIGSYS",
        _ => "signal",
    }
}

/// Linux `si_code` meanings for the signals the reporter handles (asm-generic/siginfo.h).
pub fn si_code_name(sig: i32, code: i32) -> &'static str {
    match (sig, code) {
        (_, 0) => "SI_USER",
        (_, -1) => "SI_QUEUE",
        (_, -6) => "SI_TKILL",
        (11, 1) => "SEGV_MAPERR (address not mapped)",
        (11, 2) => "SEGV_ACCERR (permission denied)",
        (11, 8) => "SEGV_MTEAERR (MTE async tag check)",
        (11, 9) => "SEGV_MTESERR (MTE sync tag check)",
        (7, 1) => "BUS_ADRALN (bad alignment)",
        (7, 2) => "BUS_ADRERR (nonexistent address)",
        (4, 1) => "ILL_ILLOPC (illegal opcode)",
        (4, 5) => "ILL_PRVOPC (privileged opcode)",
        (8, 1) => "FPE_INTDIV (integer divide by zero)",
        (5, 1) => "TRAP_BRKPT (breakpoint)",
        _ => "",
    }
}

/// `android.app.ApplicationExitInfo.REASON_*` (API 30+).
pub fn exit_reason_name(reason: i32) -> &'static str {
    match reason {
        0 => "UNKNOWN",
        1 => "EXIT_SELF (the process called exit())",
        2 => "SIGNALED (killed by a signal, status = signal number)",
        3 => "LOW_MEMORY",
        4 => "CRASH (Java exception)",
        5 => "CRASH_NATIVE (native crash, status = signal number)",
        6 => "ANR",
        7 => "INITIALIZATION_FAILURE",
        8 => "PERMISSION_CHANGE",
        9 => "EXCESSIVE_RESOURCE_USAGE",
        10 => "USER_REQUESTED",
        11 => "USER_STOPPED",
        12 => "DEPENDENCY_DIED",
        13 => "OTHER",
        14 => "FREEZER",
        15 => "PACKAGE_STATE_CHANGE",
        16 => "PACKAGE_UPDATED",
        _ => "?",
    }
}

/// Whether an Android exit record (ApplicationExitInfo) describes a failure and not an app closed by the user, an
/// update, or the system reclaiming memory from an app in the background.
pub fn is_failure(reason: i32, status: i32, importance: i32) -> bool {
    const IMPORTANCE_FOREGROUND_SERVICE: i32 = 125;
    match reason {
        1 => status != 0,
        2 | 3 | 9 => importance <= IMPORTANCE_FOREGROUND_SERVICE,
        4..=7 => true,
        _ => false,
    }
}

/// Joins what is known about the crashed run into one file that can be shared from the device. Must run before the
/// loader starts to write a new Latest.log. Each part is limited to its end; the oldest reports are deleted.
pub fn write_report(base: &std::path::Path, stamp: &str) -> std::io::Result<std::path::PathBuf> {
    use std::io::{Read, Seek, SeekFrom, Write};
    let folder = base.join(REPORTS_DIR);
    std::fs::create_dir_all(&folder)?;
    let path = folder.join(format!("crash-{stamp}.txt"));
    let mut out = std::fs::File::create(&path)?;
    writeln!(out, "LemonLoader crash report, written {stamp} at the launch after the crash.")?;
    for name in [EXIT_INFO_LOG, PREVIOUS_CRASH_LOG, PREVIOUS_BOOTSTRAP_LOG, "Latest.log"] {
        writeln!(out, "\n===== {name} =====")?;
        let Ok(mut part) = std::fs::File::open(base.join("MelonLoader").join(name)) else {
            writeln!(out, "(not there)")?;
            continue;
        };
        let length = part.metadata()?.len();
        if length > REPORT_PART_LIMIT {
            part.seek(SeekFrom::Start(length - REPORT_PART_LIMIT))?;
            writeln!(out, "(only the end)")?;
        }
        std::io::copy(&mut part.take(REPORT_PART_LIMIT), &mut out)?;
    }
    let mut reports: Vec<_> = std::fs::read_dir(&folder)?
        .flatten()
        .map(|e| e.path())
        .filter(|p| p.file_name().and_then(|n| n.to_str()).is_some_and(|n| n.starts_with("crash-") && n.ends_with(".txt")))
        .collect();
    reports.sort();
    for old in reports.iter().rev().skip(KEEP_REPORTS) {
        let _ = std::fs::remove_file(old);
    }
    Ok(path)
}

/// Plausible frame pointer for an AArch64 frame-record walk: 16-byte aligned, above the previous one, and within
/// `max_span` bytes of the stack pointer. Keeps the walk from reading wild memory.
pub fn plausible_frame(fp: u64, prev_fp: u64, sp: u64, max_span: u64) -> bool {
    fp != 0 && fp.is_multiple_of(16) && fp > prev_fp && fp >= sp && fp - sp <= max_span
}

/// Moves `latest` to `previous` (replacing it) when `latest` exists and is not empty. Used to keep the last run's
/// Bootstrap log and crash log when a new run starts.
pub fn rotate(latest: &std::path::Path, previous: &std::path::Path) -> std::io::Result<bool> {
    match std::fs::metadata(latest) {
        Ok(m) if m.len() > 0 => {
            std::fs::rename(latest, previous)?;
            Ok(true)
        }
        Ok(_) => {
            std::fs::remove_file(latest)?;
            Ok(false)
        }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(false),
        Err(e) => Err(e),
    }
}

/// One address to resolve against /proc/self/maps.
#[derive(Clone, Copy)]
pub struct Frame {
    pub addr: u64,
    pub found: bool,
    pub start: u64,
    pub file_offset: u64,
    pub path: [u8; 128],
    pub path_len: usize,
}

pub const EMPTY_FRAME: Frame = Frame { addr: 0, found: false, start: 0, file_offset: 0, path: [0; 128], path_len: 0 };

/// `start-end perms offset dev inode   path`
pub fn apply_maps_line(line: &[u8], frames: &mut [Frame]) {
    let mut fields = line.split(|&c| c == b' ').filter(|f| !f.is_empty());
    let (Some(range), Some(_perms), Some(offset), Some(_dev), Some(_inode)) =
        (fields.next(), fields.next(), fields.next(), fields.next(), fields.next())
    else {
        return;
    };
    let mut ends = range.split(|&c| c == b'-');
    let (Some(start), Some(end)) = (ends.next().and_then(parse_hex), ends.next().and_then(parse_hex)) else {
        return;
    };
    let file_offset = parse_hex(offset).unwrap_or(0);
    let path = fields.next().unwrap_or(b"[anon]");
    for f in frames.iter_mut() {
        if !f.found && f.addr >= start && f.addr < end {
            let n = path.len().min(f.path.len());
            f.path[..n].copy_from_slice(&path[path.len() - n..]); // keep the file name end if it is long
            f.path_len = n;
            f.start = start;
            f.file_offset = file_offset;
            f.found = true;
        }
    }
}

pub fn parse_hex(s: &[u8]) -> Option<u64> {
    if s.is_empty() || s.len() > 16 {
        return None;
    }
    let mut v = 0u64;
    for &c in s {
        let d = match c {
            b'0'..=b'9' => c - b'0',
            b'a'..=b'f' => c - b'a' + 10,
            b'A'..=b'F' => c - b'A' + 10,
            _ => return None,
        };
        v = (v << 4) | d as u64;
    }
    Some(v)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn s(b: &SigBuf) -> String {
        String::from_utf8(b.as_bytes().to_vec()).unwrap()
    }

    #[test]
    fn sigbuf_formats_numbers() {
        let mut b = SigBuf::new();
        b.str("pc ").hex(0xb4000073_53583f10).str(" n=").dec(-42).str(" z=").dec(0).str(" m=").dec(i64::MIN);
        assert_eq!(s(&b), "pc 0xb400007353583f10 n=-42 z=0 m=-9223372036854775808");
    }

    #[test]
    fn sigbuf_truncates_instead_of_overflowing() {
        let mut b = SigBuf::new();
        for _ in 0..1000 {
            b.str("0123456789");
        }
        assert_eq!(b.as_bytes().len(), 4096);
        b.clear();
        assert!(b.as_bytes().is_empty());
    }

    #[test]
    fn sigbuf_reads_c_strings() {
        let mut b = SigBuf::new();
        let c = std::ffi::CString::new("libcoreclr.so").unwrap();
        unsafe { b.c_str(c.as_ptr(), 64).str("|").c_str(c.as_ptr(), 3).str("|").c_str(std::ptr::null(), 8) };
        assert_eq!(s(&b), "libcoreclr.so|lib|?");
    }

    #[test]
    fn names() {
        assert_eq!(signal_name(11), "SIGSEGV");
        assert_eq!(si_code_name(11, 1), "SEGV_MAPERR (address not mapped)");
        assert_eq!(si_code_name(6, -6), "SI_TKILL");
        assert_eq!(si_code_name(11, 77), "");
        assert!(exit_reason_name(5).starts_with("CRASH_NATIVE"));
        assert_eq!(exit_reason_name(99), "?");
    }

    #[test]
    fn crash_report_opt_out() {
        assert!(crash_report_enabled(&["app".into()]));
        assert!(!crash_report_enabled(&["app".into(), NO_CRASH_REPORT_ARG.into()]));
    }

    #[test]
    fn frame_walk_bounds() {
        let sp = 0x7f_0000_1000;
        assert!(plausible_frame(sp + 0x40, 0, sp, 1 << 20));
        assert!(!plausible_frame(sp + 0x48, 0, sp, 1 << 20), "misaligned");
        assert!(!plausible_frame(sp + 0x40, sp + 0x80, sp, 1 << 20), "not increasing");
        assert!(!plausible_frame(sp - 0x10, 0, sp, 1 << 20), "below sp");
        assert!(!plausible_frame(sp + (2 << 20), 0, sp, 1 << 20), "too far");
        assert!(!plausible_frame(0, 0, sp, 1 << 20), "null");
    }

    #[test]
    fn rotate_keeps_previous_run() {
        let dir = std::env::temp_dir().join(format!("crash_format_rotate_{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let (latest, prev) = (dir.join("latest.log"), dir.join("previous.log"));

        assert!(!rotate(&latest, &prev).unwrap(), "missing latest is not an error");

        std::fs::write(&latest, "run 1").unwrap();
        assert!(rotate(&latest, &prev).unwrap());
        assert!(!latest.exists());
        assert_eq!(std::fs::read_to_string(&prev).unwrap(), "run 1");

        std::fs::write(&latest, "").unwrap();
        assert!(!rotate(&latest, &prev).unwrap(), "empty latest does not replace previous");
        assert!(!latest.exists());
        assert_eq!(std::fs::read_to_string(&prev).unwrap(), "run 1");

        std::fs::remove_dir_all(&dir).unwrap();
    }

    #[test]
    fn failures_are_told_from_normal_exits() {
        for (reason, status, importance) in [(5, 11, 400), (4, 0, 100), (6, 0, 100), (1, 255, 100), (3, 0, 100), (2, 9, 100)] {
            assert!(is_failure(reason, status, importance), "{reason}");
        }
        for (reason, status, importance) in [(1, 0, 100), (3, 0, 400), (2, 9, 400), (10, 0, 100), (11, 0, 100), (16, 0, 100)] {
            assert!(!is_failure(reason, status, importance), "{reason}");
        }
    }

    #[test]
    fn report_joins_the_crashed_run_and_keeps_ten() {
        let base = std::env::temp_dir().join(format!("crash_format_report_{}", std::process::id()));
        let logs = base.join("MelonLoader");
        std::fs::create_dir_all(&logs).unwrap();
        std::fs::write(logs.join(EXIT_INFO_LOG), "exit reason").unwrap();
        std::fs::write(logs.join("Latest.log"), [vec![b'x'; REPORT_PART_LIMIT as usize + 5], b"last line".to_vec()].concat()).unwrap();
        for i in 10..22 {
            write_report(&base, &format!("20260101-0000{i}")).unwrap();
        }
        let mut names: Vec<_> = std::fs::read_dir(base.join(REPORTS_DIR)).unwrap().map(|e| e.unwrap().file_name().into_string().unwrap()).collect();
        names.sort();
        assert_eq!(names.len(), 10);
        assert_eq!(names[0], "crash-20260101-000012.txt");
        let text = std::fs::read_to_string(base.join(REPORTS_DIR).join(&names[9])).unwrap();
        assert!(text.contains("exit reason") && text.contains("(not there)") && text.contains("(only the end)") && text.ends_with("last line"));
        assert!(text.len() < REPORT_PART_LIMIT as usize + 2000);
        std::fs::remove_dir_all(&base).unwrap();
    }

    #[test]
    fn maps_lines_resolve_frames() {
        let mut frames = [Frame { addr: 0x7000_1234, ..EMPTY_FRAME }, Frame { addr: 0x10, ..EMPTY_FRAME }];
        apply_maps_line(b"70000000-70010000 r-xp 00004000 fd:01 1234     /data/app/lib/libcoreclr.so", &mut frames);
        assert!(frames[0].found);
        assert_eq!(&frames[0].path[..frames[0].path_len], b"/data/app/lib/libcoreclr.so");
        assert_eq!(frames[0].addr - frames[0].start + frames[0].file_offset, 0x5234);
        assert!(!frames[1].found);
        assert_eq!(parse_hex(b"7fffff"), Some(0x7fffff));
        assert_eq!(parse_hex(b"xyz"), None);
    }
}
