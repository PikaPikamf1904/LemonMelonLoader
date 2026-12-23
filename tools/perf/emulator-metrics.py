#!/usr/bin/env python3
"""Before/after table from the result folders of tools/device/emulator-scenario.sh.

Usage: emulator-metrics.py BEFORE_DIR AFTER_DIR
Values come from a software-emulated device. Compare them with each other only, never with a phone or tablet, and only if the
computer was equally busy in both runs.
"""
import re, statistics, sys
from pathlib import Path


def read(folder, name):
    path = Path(folder) / name
    return path.read_text(errors="replace") if path.is_file() else ""


def seconds(text):
    parts = [int(p) for p in text.split(":")]
    return sum(p * 60 ** i for i, p in enumerate(reversed(parts)))


def metrics(folder):
    result = {}
    for stage in ("clean", "relaunch"):
        status = read(folder, f"{stage}-startup-status.log")
        done = re.findall(r"\+(\d+(?::\d+)+)[^\n]*first Update reached", status)
        if done:
            result[f"{stage}: process start to first frame (s)"] = seconds(done[-1])
        memory = [int(m) for m in re.findall(r"app memory (\d+) MB", status)]
        if memory:
            result[f"{stage}: peak memory during startup (MB)"] = max(memory)
    timeline = re.search(r"managed timeline \(ms\):([^\n]*)", read(folder, "relaunch-Latest.log"))
    if timeline:
        for part, ms in re.findall(r"([\w-]+)=(\d+)", timeline[1]):
            result[f"relaunch: {part} (s)"] = int(ms) / 1000
    log = read(folder, "relaunch-Latest.log")
    frames = re.findall(r"frames n=(\d+) avg=\S+ p50=([\d.]+)ms p95=([\d.]+)ms p99=([\d.]+)ms[^\n]*?\(([\d.]+)KiB/s\) gc0=(\d+)", log)
    if frames:
        n, p50, p95, p99, rate, gc = frames[-1]
        result.update({"relaunch: frames measured": int(n), "relaunch: frame p50 (ms)": float(p50), "relaunch: frame p95 (ms)": float(p95),
                       "relaunch: frame p99 (ms)": float(p99), "relaunch: managed allocation (KiB/s)": float(rate), "relaunch: gen0 collections in the interval": int(gc)})
    soak = [int(line.split()[1]) / 1024 for line in read(folder, "soak-memory.txt").splitlines() if len(line.split()) == 2]
    if soak:
        result["soak: minutes"] = len(soak)
        result["soak: median memory (MB)"] = round(statistics.median(soak))
        result["soak: highest memory (MB)"] = round(max(soak))
    return result


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    before, after = metrics(sys.argv[1]), metrics(sys.argv[2])
    if not before and not after:
        sys.exit("no results found")
    print("| Emulator measurement | Before | After | Change |\n|---|---|---|---|")
    for key in list(dict.fromkeys([*before, *after])):
        a, b = before.get(key), after.get(key)
        change = f"{(b - a) / a:+.0%}" if a and b is not None else ""
        show = lambda v: "not recorded" if v is None else f"{v:g}"
        print(f"| {key} | {show(a)} | {show(b)} | {change} |")


main()
