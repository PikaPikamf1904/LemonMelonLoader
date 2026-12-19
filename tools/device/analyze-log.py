#!/usr/bin/env python3
"""Analyze an Android logcat dump (adb logcat -d -v threadtime), an optional
LemonLoader Latest.log, and an optional Latest-Bootstrap.log.

Exit codes: 0 = pass, 1 = fail, 2 = usage error.
"""

import argparse
import json
import os
import re
import sys

# ---------------------------------------------------------------------------
# Check table. Each entry has:
#   id          unique check id
#   category    init | loader | performance | crash | native | gc | dependency
#   regex       regular expression searched in the selected source lines
#   kind        required | recommended | forbidden
#   source      logcat | latest_log | any (logcat, Latest.log, Bootstrap.log)
#   logcat_tag  optional tag that must appear on a matching logcat line
#   description short human readable description
#
# The bootstrap log is searched for the same markers as logcat. For logcat
# lines the tag must be MelonLoader; bootstrap log lines only need the marker.
# ---------------------------------------------------------------------------
CHECKS = [
    # Required: loader bootstrap lines from logcat, tag must be MelonLoader.
    {
        "id": "init_loadstage1",
        "category": "init",
        "regex": r"\[Dotnet\] Invoking LoadStage1",
        "kind": "required",
        "source": "logcat",
        "logcat_tag": "MelonLoader",
        "description": "MelonLoader bootstrap invokes LoadStage1",
    },
    {
        "id": "loader_loadstage2",
        "category": "loader",
        "regex": r"\[Dotnet\] Invoking LoadStage2",
        "kind": "required",
        "source": "logcat",
        "logcat_tag": "MelonLoader",
        "description": "MelonLoader bootstrap invokes LoadStage2",
    },
    {
        "id": "loader_thread_checker",
        "category": "loader",
        "regex": r"\[Dotnet\] Installed thread checker",
        "kind": "required",
        "source": "logcat",
        "logcat_tag": "MelonLoader",
        "description": "MelonLoader installs the thread checker",
    },
    {
        "id": "loader_mono_patches",
        "category": "loader",
        "regex": r"\[Dotnet\] Applying Mono runtime patches",
        "kind": "required",
        "source": "logcat",
        "logcat_tag": "MelonLoader",
        "description": "MelonLoader applies Mono runtime patches",
    },
    {
        "id": "init_jni",
        "category": "init",
        "regex": r"Initialized JNI",
        "kind": "required",
        "source": "latest_log",
        "description": "Latest.log shows JNI initialization",
    },
    {
        "id": "perf_lemonperformance",
        "category": "performance",
        "regex": r"LemonPerformance",
        "kind": "recommended",
        "source": "any",
        "description": "Performance module LemonPerformance is active (optional)",
    },
    # Forbidden: crashes.
    {
        "id": "crash_fatal_signal",
        "category": "crash",
        "regex": r"Fatal signal",
        "kind": "forbidden",
        "source": "any",
        "description": "Native fatal signal reported",
    },
    {
        "id": "crash_sigsegv",
        "category": "crash",
        "regex": r"SIGSEGV",
        "kind": "forbidden",
        "source": "any",
        "description": "SIGSEGV crash",
    },
    {
        "id": "crash_sigabrt",
        "category": "crash",
        "regex": r"SIGABRT",
        "kind": "forbidden",
        "source": "any",
        "description": "SIGABRT crash",
    },
    {
        "id": "crash_sigbus",
        "category": "crash",
        "regex": r"SIGBUS",
        "kind": "forbidden",
        "source": "any",
        "description": "SIGBUS crash",
    },
    {
        "id": "crash_backtrace",
        "category": "crash",
        "regex": r"backtrace:",
        "kind": "forbidden",
        "source": "any",
        "description": "Native backtrace block present",
    },
    {
        "id": "crash_abort_message",
        "category": "crash",
        "regex": r"Abort message",
        "kind": "forbidden",
        "source": "any",
        "description": "Abort message present",
    },
    {
        "id": "crash_assertion",
        "category": "crash",
        "regex": r"\*\* Assertion",
        "kind": "forbidden",
        "source": "any",
        "description": "Native assertion failure",
    },
    {
        "id": "crash_unhandled_exception",
        "category": "crash",
        "regex": r"Unhandled Exception",
        "kind": "forbidden",
        "source": "any",
        "description": "Unhandled managed exception",
    },
    {
        "id": "crash_anr",
        "category": "crash",
        "regex": r"ANR in",
        "kind": "forbidden",
        "source": "any",
        "description": "Application Not Responding",
    },
    {
        "id": "crash_am_crash",
        "category": "crash",
        "regex": r"am_crash",
        "kind": "forbidden",
        "source": "any",
        "description": "ActivityManager crash event",
    },
    {
        "id": "crash_tombstone",
        "category": "crash",
        "regex": r"tombstone",
        "kind": "forbidden",
        "source": "any",
        "description": "Tombstone mentioned in logs",
    },
    # Forbidden: native loader / linker.
    {
        "id": "native_dlopen_failed",
        "category": "native",
        "regex": r"dlopen failed",
        "kind": "forbidden",
        "source": "any",
        "description": "dlopen failed",
    },
    {
        "id": "native_cannot_locate_symbol",
        "category": "native",
        "regex": r"cannot locate symbol",
        "kind": "forbidden",
        "source": "any",
        "description": "Symbol resolution failure",
    },
    {
        "id": "native_page_alignment",
        "category": "native",
        "regex": r"program alignment .* cannot be smaller than system page size",
        "kind": "forbidden",
        "source": "any",
        "description": "ELF alignment smaller than system page size",
    },
    {
        "id": "native_dt_hash",
        "category": "native",
        "regex": r"empty/missing DT_HASH",
        "kind": "forbidden",
        "source": "any",
        "description": "Missing DT_HASH in native library",
    },
    {
        "id": "dependency_library_not_found",
        "category": "dependency",
        "regex": r"library .* not found",
        "kind": "forbidden",
        "source": "any",
        "description": "Shared library not found",
    },
    # Forbidden: garbage collector / memory.
    {
        "id": "gc_warning",
        "category": "gc",
        "regex": r"GC Warning",
        "kind": "forbidden",
        "source": "any",
        "description": "Garbage collector warning",
    },
    {
        "id": "gc_out_of_memory",
        "category": "gc",
        "regex": r"Out of memory",
        "kind": "forbidden",
        "source": "any",
        "description": "Out of memory message",
    },
    {
        "id": "gc_outofmemory",
        "category": "gc",
        "regex": r"OutOfMemory",
        "kind": "forbidden",
        "source": "any",
        "description": "OutOfMemory exception",
    },
]

PID_RE = re.compile(
    r"^\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d{3}\s+(\d+)\s+\d+\s+[VDIWEFA]\s+MelonLoader\s*:"
)
SIGNAL_RE = re.compile(
    r"(?:Fatal signal\s+\d+|signal\s+\d+)\s+\((?P<signal>[A-Z0-9_]+)\)"
)
FAULT_RE = re.compile(r"fault addr\s+(?P<addr>0x[0-9a-fA-F]+)")
FRAME_RE = re.compile(
    r"#(?P<num>\d+)\s+pc\s+(?P<pc>[0-9a-fA-F]+)\s+(?P<path>\S+)(?:\s+(?P<symbol>\(.*\)))?\s*$"
)


def truncate(text, limit=160):
    return text.strip()[:limit]


def find_first(check, sources):
    """Return (matched_line, source_name) or (None, None)."""
    pattern = re.compile(check["regex"])
    tag = check.get("logcat_tag")
    tag_re = re.compile(r"\b" + re.escape(tag) + r"\s*:") if tag else None
    if check["source"] == "logcat":
        order = [("logcat", sources["logcat"]),
                 ("bootstrap_log", sources["bootstrap_log"])]
    elif check["source"] == "latest_log":
        order = [("latest_log", sources["latest_log"])]
    else:
        order = [("logcat", sources["logcat"]),
                 ("latest_log", sources["latest_log"]),
                 ("bootstrap_log", sources["bootstrap_log"])]
    for name, lines in order:
        if lines is None:
            continue
        for line in lines:
            if not pattern.search(line):
                continue
            if name == "logcat" and tag_re is not None and not tag_re.search(line):
                continue
            return line.strip(), name
    return None, None


def extract_pids(logcat_lines):
    pids = []
    for line in logcat_lines:
        match = PID_RE.search(line)
        if match:
            pid = int(match.group(1))
            if pid not in pids:
                pids.append(pid)
    return pids


def extract_crash(lines):
    for idx, line in enumerate(lines):
        match = SIGNAL_RE.search(line)
        if not match:
            continue
        window = lines[idx:idx + 150]
        fault = None
        for candidate in window:
            fm = FAULT_RE.search(candidate)
            if fm:
                fault = fm.group("addr")
                break
        bt_idx = None
        for j, candidate in enumerate(window):
            if "backtrace:" in candidate:
                bt_idx = j
                break
        scan = window[bt_idx + 1:] if bt_idx is not None else window[1:]
        frames = []
        for candidate in scan:
            if SIGNAL_RE.search(candidate):
                break
            fm = FRAME_RE.search(candidate)
            if not fm:
                continue
            path = fm.group("path")
            library = os.path.basename(path.rstrip("/")) if "/" in path else path
            if not library:
                library = path
            num = int(fm.group("num"))
            pc = fm.group("pc")
            symbol = fm.group("symbol") or ""
            summary = "#%02d %s%s" % (num, library, (" " + symbol) if symbol else "")
            frames.append({
                "index": num,
                "pc": pc,
                "path": path,
                "library": library,
                "symbol": symbol,
                "summary": summary,
                "raw": candidate.strip(),
            })
            if len(frames) >= 5:
                break
        return {
            "signal": match.group("signal"),
            "fault_addr": fault,
            "frames": frames,
        }
    return None


def read_lines(path, label):
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as handle:
            return handle.read().splitlines()
    except OSError as exc:
        print("ERROR: cannot read %s '%s': %s" % (label, path, exc), file=sys.stderr)
        return None


def main(argv=None):
    parser = argparse.ArgumentParser(
        description="Analyze an Android logcat dump and optional LemonLoader Latest.log."
    )
    parser.add_argument("logcat_file", help="logcat dump file (adb logcat -d -v threadtime)")
    parser.add_argument("--latest-log", dest="latest_log", default=None,
                        help="optional LemonLoader Latest.log")
    parser.add_argument("--bootstrap-log", dest="bootstrap_log", default=None,
                        help="optional LemonLoader Latest-Bootstrap.log")
    parser.add_argument("--json", dest="json_out", default=None,
                        help="write a machine-readable JSON report to this file")
    args = parser.parse_args(argv)

    logcat_lines = read_lines(args.logcat_file, "logcat file")
    if logcat_lines is None:
        return 2

    latest_lines = None
    if args.latest_log is not None:
        latest_lines = read_lines(args.latest_log, "Latest.log")
        if latest_lines is None:
            return 2

    bootstrap_lines = None
    if args.bootstrap_log is not None:
        bootstrap_lines = read_lines(args.bootstrap_log, "Latest-Bootstrap.log")
        if bootstrap_lines is None:
            return 2

    sources = {
        "logcat": logcat_lines,
        "latest_log": latest_lines,
        "bootstrap_log": bootstrap_lines,
    }

    results = []
    failed = False
    counts = {"pass": 0, "fail": 0, "warn": 0}

    for check in CHECKS:
        match_line, matched_source = find_first(check, sources)
        kind = check["kind"]
        note = None
        if kind == "forbidden":
            status = "FAIL" if match_line is not None else "PASS"
            if match_line is not None:
                failed = True
        elif kind == "recommended":
            status = "PASS" if match_line is not None else "WARN"
        else:
            status = "PASS" if match_line is not None else "FAIL"
            if match_line is None:
                failed = True
                if check["source"] == "latest_log" and latest_lines is None:
                    note = "Latest.log not provided"
        counts[status.lower()] += 1
        entry = {
            "id": check["id"],
            "category": check["category"],
            "regex": check["regex"],
            "kind": kind,
            "source": check["source"],
            "description": check["description"],
            "status": status,
            "matched_source": matched_source,
            "first_match": match_line,
        }
        if note:
            entry["note"] = note
        results.append(entry)

    pids = extract_pids(logcat_lines)
    all_lines = list(logcat_lines)
    if latest_lines is not None:
        all_lines.extend(latest_lines)
    if bootstrap_lines is not None:
        all_lines.extend(bootstrap_lines)
    crash = extract_crash(all_lines)

    result = "FAIL" if failed else "PASS"

    report = {
        "logcat_file": os.path.abspath(args.logcat_file),
        "latest_log_file": os.path.abspath(args.latest_log) if args.latest_log else None,
        "bootstrap_log_file": os.path.abspath(args.bootstrap_log) if args.bootstrap_log else None,
        "result": result,
        "counts": counts,
        "melonloader_pid": pids[0] if pids else None,
        "melonloader_pids": pids,
        "crash": crash,
        "checks": results,
    }

    if args.json_out:
        try:
            with open(args.json_out, "w", encoding="utf-8") as handle:
                json.dump(report, handle, indent=2)
                handle.write("\n")
        except OSError as exc:
            print("ERROR: cannot write JSON report '%s': %s" % (args.json_out, exc),
                  file=sys.stderr)
            return 2

    print("== Checks ==")
    for entry in results:
        shown = truncate(entry["first_match"]) if entry["first_match"] else "(no match)"
        src = entry["matched_source"] or "none"
        print("[%s] %s (%s/%s): %s | source=%s | match: %s" % (
            entry["status"], entry["id"], entry["kind"], entry["category"],
            entry["description"], src, shown))
        if entry.get("note"):
            print("       note: %s" % entry["note"])

    print("== Process ==")
    if pids:
        print("MELONLOADER_PID=" + ",".join(str(p) for p in pids))
    else:
        print("MELONLOADER_PID=none")

    print("== Native crash ==")
    if crash is not None:
        print("NATIVE_CRASH=present")
        print("CRASH_SIGNAL=%s" % crash["signal"])
        print("CRASH_FAULT_ADDR=%s" % (crash["fault_addr"] or "unknown"))
        print("CRASH_FRAMES=%d" % len(crash["frames"]))
        for i, frame in enumerate(crash["frames"], start=1):
            print("CRASH_FRAME_%d=%s" % (i, frame["summary"]))
    else:
        print("NATIVE_CRASH=none")

    print("== Verdict ==")
    print("RESULT=%s" % result)
    return 0 if result == "PASS" else 1


if __name__ == "__main__":
    sys.exit(main())
