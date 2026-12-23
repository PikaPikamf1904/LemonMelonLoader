//! Startup diagnostics for the .NET host.
//!
//! Describes what hostfxr will see (installed host/framework versions, whether each framework directory is usable,
//! the requested framework and roll-forward policy) and decides which hostfxr tracing variables to set, so a failed
//! start can be diagnosed from `Latest-Bootstrap.log` and `hostfxr-trace.log` without adb.
//!
//! Pure `std`: no Android APIs, so the logic is unit-testable on a desktop host.

use std::fs;
use std::path::Path;

/// Files hostfxr/hostpolicy need inside `shared/Microsoft.NETCore.App/<version>/`.
/// hostfxr skips a version directory without `Microsoft.NETCore.App.deps.json` ("Ignoring FX version [x] without
/// .deps.json") and then fails with 0x80008096, "It was not possible to find any compatible framework version".
pub const FRAMEWORK_FILES: [&str; 5] = [
    "Microsoft.NETCore.App.deps.json",
    "Microsoft.NETCore.App.runtimeconfig.json",
    "libhostpolicy.so",
    "libcoreclr.so",
    "System.Private.CoreLib.dll",
];

/// hostfxr status code for "no compatible framework found".
pub const FRAMEWORK_MISSING_FAILURE: u32 = 0x8000_8096;

/// Launch option that disables hostfxr tracing.
pub const NO_TRACE_ARG: &str = "--melonloader.nohosttrace";
/// Opt-out for Mono signal chaining (base_assembly/dotnet.rs `enable_mono_signal_chaining`).
pub const NO_MONO_SIGNAL_CHAINING_ARG: &str = "--melonloader.nomonosignalchaining";

/// Names from [`FRAMEWORK_FILES`] that are absent from `fx_dir`.
pub fn missing_framework_files(fx_dir: &Path) -> Vec<&'static str> {
    FRAMEWORK_FILES
        .iter()
        .copied()
        .filter(|f| !fx_dir.join(f).is_file())
        .collect()
}

fn version_dirs(dir: &Path) -> Vec<String> {
    let mut names: Vec<String> = match fs::read_dir(dir) {
        Ok(rd) => rd
            .filter_map(|e| e.ok())
            .filter(|e| e.path().is_dir())
            .filter_map(|e| e.file_name().into_string().ok())
            .collect(),
        Err(_) => Vec::new(),
    };
    names.sort();
    names
}

/// One line per installed hostfxr and framework version, flagging unusable framework directories.
pub fn describe_layout(dotnet_root: &Path) -> Vec<String> {
    let mut lines = vec![format!("dotnet root: {}", dotnet_root.display())];

    let fxr = dotnet_root.join("host").join("fxr");
    let fxr_versions = version_dirs(&fxr);
    if fxr_versions.is_empty() {
        lines.push(format!("host/fxr: NO VERSION DIRECTORIES in {}", fxr.display()));
    }
    for v in &fxr_versions {
        let state = if fxr.join(v).join("libhostfxr.so").is_file() { "ok" } else { "libhostfxr.so MISSING" };
        lines.push(format!("host/fxr/{v}: {state}"));
    }

    let fx = dotnet_root.join("shared").join("Microsoft.NETCore.App");
    let fx_versions = version_dirs(&fx);
    if fx_versions.is_empty() {
        lines.push(format!("framework Microsoft.NETCore.App: NO VERSION DIRECTORIES in {}", fx.display()));
    }
    for v in &fx_versions {
        let dir = fx.join(v);
        let missing = missing_framework_files(&dir);
        if missing.is_empty() {
            lines.push(format!("framework Microsoft.NETCore.App/{v}: complete"));
        } else {
            let hostfxr_note = if missing.contains(&"Microsoft.NETCore.App.deps.json") {
                " (hostfxr IGNORES this version without its deps.json)"
            } else {
                ""
            };
            lines.push(format!(
                "framework Microsoft.NETCore.App/{v}: INCOMPLETE, missing {}{hostfxr_note}",
                missing.join(", ")
            ));
        }
    }
    lines
}

/// First `"key": "value"` string in a JSON text. Enough for the flat keys of a runtimeconfig.json.
pub fn json_string_value(text: &str, key: &str) -> Option<String> {
    let needle = format!("\"{key}\"");
    let mut from = 0;
    while let Some(pos) = text[from..].find(&needle) {
        let after = &text[from + pos + needle.len()..];
        let rest = after.trim_start();
        if let Some(rest) = rest.strip_prefix(':') {
            let rest = rest.trim_start();
            if let Some(rest) = rest.strip_prefix('"') {
                return rest.find('"').map(|end| rest[..end].to_string());
            }
        }
        from += pos + needle.len();
    }
    None
}

/// Requested framework, version, roll-forward policy and target framework from a runtimeconfig.json.
pub fn describe_runtimeconfig(path: &Path) -> Vec<String> {
    let mut lines = vec![format!("runtimeconfig: {}", path.display())];
    match fs::read_to_string(path) {
        Err(e) => lines.push(format!("runtimeconfig unreadable: {e}")),
        Ok(text) => {
            let get = |k: &str| json_string_value(&text, k).unwrap_or_else(|| "(not set)".to_string());
            lines.push(format!("requested framework: {} {}", get("name"), get("version")));
            lines.push(format!("rollForward: {}", get("rollForward")));
            lines.push(format!("tfm: {}", get("tfm")));
        }
    }
    lines
}

/// Whether hostfxr tracing should be switched on: unless the user opted out with [`NO_TRACE_ARG`], or the
/// environment already configured `COREHOST_TRACE` (then leave it alone).
pub fn should_enable_trace(args: &[String], existing_env: Option<&str>) -> bool {
    existing_env.is_none() && !args.iter().any(|a| a == NO_TRACE_ARG)
}

/// Whether to call `mono_set_signal_chaining(1)` before the runtime starts: on unless the user opted out with
/// [`NO_MONO_SIGNAL_CHAINING_ARG`].
pub fn should_enable_mono_signal_chaining(args: &[String]) -> bool {
    !args.iter().any(|a| a == NO_MONO_SIGNAL_CHAINING_ARG)
}

/// Environment variables that make hostfxr/hostpolicy write a verbose trace to `trace_file`.
pub fn trace_env(trace_file: &Path) -> [(&'static str, String); 3] {
    [
        ("COREHOST_TRACE", "1".to_string()),
        ("COREHOST_TRACE_VERBOSITY", "4".to_string()),
        ("COREHOST_TRACEFILE", trace_file.display().to_string()),
    ]
}

/// A short explanation for hosting status codes we have seen in practice.
pub fn hosting_error_hint(code: u32) -> Option<&'static str> {
    match code {
        FRAMEWORK_MISSING_FAILURE => Some(
            "hostfxr found no usable framework. Check the 'framework Microsoft.NETCore.App' lines above: every version \
             directory needs Microsoft.NETCore.App.deps.json, and the runtimeconfig's rollForward must allow it. \
             See hostfxr-trace.log for the exact reason.",
        ),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;
    use std::sync::atomic::{AtomicU64, Ordering};

    static N: AtomicU64 = AtomicU64::new(0);

    struct Tmp(PathBuf);
    impl Tmp {
        fn new() -> Self {
            let p = std::env::temp_dir().join(format!(
                "host_diag_{}_{}",
                std::process::id(),
                N.fetch_add(1, Ordering::SeqCst)
            ));
            fs::create_dir_all(&p).unwrap();
            Tmp(p)
        }
    }
    impl Drop for Tmp {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn make_fx(root: &Path, version: &str, files: &[&str]) {
        let d = root.join("shared/Microsoft.NETCore.App").join(version);
        fs::create_dir_all(&d).unwrap();
        for f in files {
            fs::write(d.join(f), b"x").unwrap();
        }
        let fxr = root.join("host/fxr").join(version);
        fs::create_dir_all(&fxr).unwrap();
        fs::write(fxr.join("libhostfxr.so"), b"x").unwrap();
    }

    #[test]
    fn complete_framework_has_nothing_missing() {
        let t = Tmp::new();
        make_fx(&t.0, "10.0.16", &FRAMEWORK_FILES);
        assert!(missing_framework_files(&t.0.join("shared/Microsoft.NETCore.App/10.0.16")).is_empty());
    }

    #[test]
    fn missing_deps_json_is_reported_and_flagged_as_ignored_by_hostfxr() {
        // Regression: the packaged framework once lacked Microsoft.NETCore.App.deps.json, so hostfxr skipped it.
        let t = Tmp::new();
        make_fx(&t.0, "10.0.16", &FRAMEWORK_FILES[2..]);
        let fx = t.0.join("shared/Microsoft.NETCore.App/10.0.16");
        let missing = missing_framework_files(&fx);
        assert_eq!(missing, vec!["Microsoft.NETCore.App.deps.json", "Microsoft.NETCore.App.runtimeconfig.json"]);
        let text = describe_layout(&t.0).join("\n");
        assert!(text.contains("INCOMPLETE"), "{text}");
        assert!(text.contains("hostfxr IGNORES this version"), "{text}");
    }

    #[test]
    fn layout_lists_every_version_and_empty_roots() {
        let t = Tmp::new();
        make_fx(&t.0, "8.0.6", &FRAMEWORK_FILES);
        make_fx(&t.0, "10.0.16", &FRAMEWORK_FILES);
        let text = describe_layout(&t.0).join("\n");
        assert!(text.contains("host/fxr/8.0.6: ok") && text.contains("host/fxr/10.0.16: ok"), "{text}");
        assert!(text.contains("Microsoft.NETCore.App/10.0.16: complete"), "{text}");

        let empty = Tmp::new();
        let text = describe_layout(&empty.0).join("\n");
        assert!(text.contains("host/fxr: NO VERSION DIRECTORIES"), "{text}");
        assert!(text.contains("NO VERSION DIRECTORIES in"), "{text}");
    }

    #[test]
    fn missing_libhostfxr_is_flagged() {
        let t = Tmp::new();
        make_fx(&t.0, "10.0.16", &FRAMEWORK_FILES);
        fs::remove_file(t.0.join("host/fxr/10.0.16/libhostfxr.so")).unwrap();
        assert!(describe_layout(&t.0).join("\n").contains("libhostfxr.so MISSING"));
    }

    #[test]
    fn json_values_are_found() {
        let j = r#"{ "runtimeOptions": { "tfm": "net8.0", "rollForward": "LatestMajor",
            "framework": { "name": "Microsoft.NETCore.App", "version": "8.0.0" } } }"#;
        assert_eq!(json_string_value(j, "rollForward").as_deref(), Some("LatestMajor"));
        assert_eq!(json_string_value(j, "version").as_deref(), Some("8.0.0"));
        assert_eq!(json_string_value(j, "name").as_deref(), Some("Microsoft.NETCore.App"));
        assert_eq!(json_string_value(j, "absent"), None);
        // A key whose value is not a string is skipped, not mis-read.
        assert_eq!(json_string_value(r#"{"version": 8, "x": "y"}"#, "version"), None);
    }

    #[test]
    fn runtimeconfig_description_reports_request_and_policy() {
        let t = Tmp::new();
        let p = t.0.join("c.runtimeconfig.json");
        fs::write(&p, r#"{"runtimeOptions":{"tfm":"net8.0","rollForward":"LatestMajor","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"}}}"#).unwrap();
        let text = describe_runtimeconfig(&p).join("\n");
        assert!(text.contains("requested framework: Microsoft.NETCore.App 8.0.0"), "{text}");
        assert!(text.contains("rollForward: LatestMajor"), "{text}");
        assert!(text.contains("tfm: net8.0"), "{text}");
        let text = describe_runtimeconfig(&t.0.join("nope.json")).join("\n");
        assert!(text.contains("unreadable"), "{text}");
    }

    #[test]
    fn trace_is_on_unless_opted_out_or_already_configured() {
        assert!(should_enable_trace(&[], None));
        assert!(!should_enable_trace(&[NO_TRACE_ARG.to_string()], None));
        assert!(!should_enable_trace(&[], Some("0")));
    }

    #[test]
    fn mono_signal_chaining_is_on_unless_opted_out() {
        assert!(should_enable_mono_signal_chaining(&[]));
        assert!(should_enable_mono_signal_chaining(&["--melonloader.debug".to_string()]));
        assert!(!should_enable_mono_signal_chaining(&[NO_MONO_SIGNAL_CHAINING_ARG.to_string()]));
    }

    #[test]
    fn trace_env_targets_the_given_file() {
        let env = trace_env(Path::new("/sdcard/MelonLoader/p/MelonLoader/hostfxr-trace.log"));
        assert_eq!(env[0], ("COREHOST_TRACE", "1".to_string()));
        assert_eq!(env[1], ("COREHOST_TRACE_VERBOSITY", "4".to_string()));
        assert_eq!(env[2].1, "/sdcard/MelonLoader/p/MelonLoader/hostfxr-trace.log");
    }

    #[test]
    fn framework_missing_code_has_a_hint() {
        assert_eq!(FRAMEWORK_MISSING_FAILURE, 0x80008096);
        assert!(hosting_error_hint(0x8000_8096).unwrap().contains("deps.json"));
        assert!(hosting_error_hint(0x8000_8081).is_none());
    }
}
