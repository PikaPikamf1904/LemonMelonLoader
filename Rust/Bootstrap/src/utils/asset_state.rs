//! Decides which loader files are copied out of the APK. No dependencies, tested on the host (tools/test-host-diag.sh).
//!
//! A file's time alone cannot tell which build it came from: after installing an older or parallel build over a newer one,
//! every file is newer than that build's date, and the loader would run with a mix of both. So the installation whose files
//! were copied completely is recorded (Android gives every installed APK a new path), and any other copies everything again.
use std::{fs, io, path::Path};

pub const STATE_FILE: &str = "lemon-assets.txt";

/// Whether the files of this installation were copied completely. Unreadable means no.
pub fn is_recorded(state_file: &Path, installation: &str) -> bool {
    fs::read_to_string(state_file).is_ok_and(|text| text == installation)
}

/// Forgets the record first: a copy that is cut short must start again at the next launch.
pub fn forget(state_file: &Path) -> io::Result<()> {
    match fs::remove_file(state_file) {
        Err(e) if e.kind() != io::ErrorKind::NotFound => Err(e),
        _ => Ok(()),
    }
}

pub fn record(state_file: &Path, installation: &str) -> io::Result<()> {
    fs::write(state_file, installation)
}

/// `file_time`: seconds since 1970 of the existing file, None if it is missing.
pub fn needs_copy(file_time: Option<i64>, patch_date: i64, recorded: bool) -> bool {
    !recorded || file_time.is_none_or(|time| time <= patch_date)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn same_build_copies_only_missing_and_outdated_files() {
        assert!(!needs_copy(Some(200), 100, true));
        assert!(needs_copy(None, 100, true));
        assert!(needs_copy(Some(100), 100, true));
        assert!(needs_copy(Some(50), 100, true));
    }

    #[test]
    fn another_build_replaces_files_that_look_newer() {
        assert!(needs_copy(Some(200), 100, false));
    }

    #[test]
    fn record_belongs_to_one_installation_and_is_gone_after_forget() {
        let file = std::env::temp_dir().join(format!("lemon-assets-test-{}", std::process::id()));
        assert!(!is_recorded(&file, "a"));
        forget(&file).unwrap();
        record(&file, "a").unwrap();
        assert!(is_recorded(&file, "a"));
        assert!(!is_recorded(&file, "b"));
        forget(&file).unwrap();
        assert!(!is_recorded(&file, "a"));
    }
}
