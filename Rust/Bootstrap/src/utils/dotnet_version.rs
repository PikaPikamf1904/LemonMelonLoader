//! Picks the .NET runtime version directory to load (host/fxr/<v>, shared/Microsoft.NETCore.App/<v>).
//! The highest installed version wins, so the same bootstrap loads 8.0.x or 10.0.x deployments.
//! Set MELONLOADER_DOTNET_VERSION to pin one.

use std::cmp::Ordering;
use std::fs;
use std::path::{Path, PathBuf};

/// Parse a version name like `10.0.16` or `10.0.0-preview.7.25380.108`
/// into `(major, minor, patch, prerelease)`.
type ParsedVersion = (u32, u32, u32, Option<String>);

pub fn parse_version(s: &str) -> Option<ParsedVersion> {
    let (core, pre) = match s.split_once('-') {
        Some((core, pre)) => {
            if pre.is_empty() {
                return None;
            }
            (core, Some(pre.to_string()))
        }
        None => (s, None),
    };

    let mut parts = core.split('.');
    let major = parse_u32(parts.next()?)?;
    let minor = parse_u32(parts.next()?)?;
    let patch = parse_u32(parts.next()?)?;
    if parts.next().is_some() {
        return None;
    }
    Some((major, minor, patch, pre))
}

fn parse_u32(s: &str) -> Option<u32> {
    if s.is_empty() || !s.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    s.parse::<u32>().ok()
}

fn compare_versions(a: &ParsedVersion, b: &ParsedVersion) -> Ordering {
    a.0.cmp(&b.0)
        .then(a.1.cmp(&b.1))
        .then(a.2.cmp(&b.2))
        .then_with(|| match (&a.3, &b.3) {
            (None, None) => Ordering::Equal,
            (None, Some(_)) => Ordering::Greater, // release beats prerelease
            (Some(_), None) => Ordering::Less,
            (Some(x), Some(y)) => x.cmp(y),
        })
}

pub fn resolve_version_dir(base: &Path, pinned: Option<&str>) -> Result<PathBuf, String> {
    if let Some(v) = pinned {
        let candidate = base.join(v);
        if candidate.is_dir() {
            return Ok(candidate);
        }
        return Err(format!(
            "pinned version directory does not exist: {}",
            candidate.display()
        ));
    }

    let entries = fs::read_dir(base).map_err(|e| {
        format!(
            "cannot read version directory {}: {}",
            base.display(),
            e
        )
    })?;

    let mut best: Option<(PathBuf, ParsedVersion)> = None;
    for entry in entries.flatten() {
        let path = entry.path();
        if !path.is_dir() {
            continue;
        }
        let Some(name) = entry.file_name().to_str().map(str::to_string) else {
            continue;
        };
        // Validate that the name is only the version, with no path tricks.
        let Some(parsed) = parse_version(&name) else {
            continue;
        };
        if !is_clean_version_name(&name, &parsed) {
            continue;
        }
        let take = match &best {
            None => true,
            Some((_, cur)) => compare_versions(&parsed, cur) == Ordering::Greater,
        };
        if take {
            best = Some((path, parsed));
        }
    }

    match best {
        Some((path, _)) => Ok(path),
        None => Err(format!(
            "no valid version directories found in {}",
            base.display()
        )),
    }
}

fn is_clean_version_name(name: &str, parsed: &ParsedVersion) -> bool {
    let (major, minor, patch, pre) = parsed;
    let core = format!("{major}.{minor}.{patch}");
    match pre {
        None => name == core,
        Some(p) => name == format!("{core}-{p}"),
    }
}

/// Version directory under `<dotnet>/<sub>` to load, honouring `MELONLOADER_DOTNET_VERSION` if set.
pub fn select(dotnet_root: &Path, sub: &str) -> Result<PathBuf, String> {
    let pinned = std::env::var("MELONLOADER_DOTNET_VERSION").ok();
    resolve_version_dir(&dotnet_root.join(sub), pinned.as_deref())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::env;
    use std::sync::atomic::{AtomicU64, Ordering as AtomicOrdering};
    use std::time::{SystemTime, UNIX_EPOCH};

    static COUNTER: AtomicU64 = AtomicU64::new(0);

    struct TempDir(PathBuf);

    impl TempDir {
        fn new(label: &str) -> Self {
            let nanos = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .map(|d| d.as_nanos())
                .unwrap_or(0);
            let n = COUNTER.fetch_add(1, AtomicOrdering::SeqCst);
            let path = env::temp_dir().join(format!(
                "dotnet_version_test_{label}_{}_{}_{}",
                std::process::id(),
                nanos,
                n
            ));
            fs::create_dir_all(&path).expect("create temp dir");
            TempDir(path)
        }

        fn path(&self) -> &Path {
            &self.0
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn make_dirs(base: &Path, names: &[&str]) {
        for name in names {
            fs::create_dir_all(base.join(name)).expect("create version dir");
        }
    }

    #[test]
    fn parse_valid_and_invalid() {
        assert_eq!(parse_version("8.0.6"), Some((8, 0, 6, None)));
        assert_eq!(
            parse_version("10.0.0-preview.7.25380.108"),
            Some((10, 0, 0, Some("preview.7.25380.108".to_string())))
        );
        assert_eq!(parse_version("1.2"), None);
        assert_eq!(parse_version("1.2.3.4"), None);
        assert_eq!(parse_version("a.b.c"), None);
        assert_eq!(parse_version("1.2.3-"), None);
        assert_eq!(parse_version(""), None);
    }

    #[test]
    fn numeric_ordering() {
        let dir = TempDir::new("numeric");
        make_dirs(dir.path(), &["8.0.6", "10.0.9", "10.0.16"]);
        let got = resolve_version_dir(dir.path(), None).expect("should resolve");
        assert_eq!(got, dir.path().join("10.0.16"));
    }

    #[test]
    fn release_beats_prerelease() {
        let dir = TempDir::new("release");
        make_dirs(
            dir.path(),
            &["10.0.0-preview.7.25380.108", "10.0.0", "10.0.0-rc.1"],
        );
        let got = resolve_version_dir(dir.path(), None).expect("should resolve");
        assert_eq!(got, dir.path().join("10.0.0"));
    }

    #[test]
    fn prerelease_ordering_by_string() {
        let dir = TempDir::new("preorder");
        make_dirs(
            dir.path(),
            &["10.0.0-preview.7.25380.108", "10.0.0-preview.9.1"],
        );
        let got = resolve_version_dir(dir.path(), None).expect("should resolve");
        assert_eq!(got, dir.path().join("10.0.0-preview.9.1"));
    }

    #[test]
    fn files_ignored() {
        let dir = TempDir::new("files");
        make_dirs(dir.path(), &["8.0.6"]);
        fs::write(dir.path().join("99.0.0"), b"not a dir").expect("write file");
        let got = resolve_version_dir(dir.path(), None).expect("should resolve");
        assert_eq!(got, dir.path().join("8.0.6"));
    }

    #[test]
    fn unparsable_names_ignored() {
        let dir = TempDir::new("unparsable");
        make_dirs(dir.path(), &["8.0.6", "latest", "1.2", "1.2.3.4"]);
        let got = resolve_version_dir(dir.path(), None).expect("should resolve");
        assert_eq!(got, dir.path().join("8.0.6"));
    }

    #[test]
    fn pinned_hit() {
        let dir = TempDir::new("pinned_hit");
        make_dirs(dir.path(), &["8.0.6", "10.0.16"]);
        let got = resolve_version_dir(dir.path(), Some("8.0.6")).expect("should resolve");
        assert_eq!(got, dir.path().join("8.0.6"));
    }

    #[test]
    fn pinned_miss() {
        let dir = TempDir::new("pinned_miss");
        make_dirs(dir.path(), &["8.0.6"]);
        let err = resolve_version_dir(dir.path(), Some("9.9.9")).expect_err("should fail");
        assert!(
            err.contains(&dir.path().join("9.9.9").display().to_string()),
            "error should name the path: {err}"
        );
    }

    #[test]
    fn empty_dir_errors_with_base() {
        let dir = TempDir::new("empty");
        let err = resolve_version_dir(dir.path(), None).expect_err("should fail");
        assert!(
            err.contains(&dir.path().display().to_string()),
            "error should include base path: {err}"
        );
    }

    #[test]
    fn missing_base_errors_with_base() {
        let dir = TempDir::new("missing");
        let missing = dir.path().join("does_not_exist");
        let err = resolve_version_dir(&missing, None).expect_err("should fail");
        assert!(
            err.contains(&missing.display().to_string()),
            "error should include base path: {err}"
        );
    }
}
