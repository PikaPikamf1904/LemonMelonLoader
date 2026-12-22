#!/usr/bin/env python3
"""Compare frame times recorded in the same game before and after a change.

  compare-sessions.py --before A.csv [A2.csv ...] --after B.csv [B2.csv ...] [--skip SECONDS]

The files come from the PerformanceMonitorMod (RecordSession = true). Record the same scene on the same device, at the
same starting temperature, and alternate before/after runs: heat and scene differences otherwise look like a result.
Neighbouring frames are alike, so uncertainty comes from resampling 5-second blocks, not single frames. A difference is
only called one when the whole 95% interval is on one side of zero. Exit: 0 = compared, 2 = unusable input.
"""
import argparse, random, sys

BLOCK_MS = 5000.0
MIN_BLOCKS = 6

def load(path, skip):
    frames, label = [], ""
    with open(path, encoding="utf-8") as f:
        if not f.readline().startswith("# lemon-session 1"):
            sys.exit_with(f"{path}: not a session recording")
        for line in f:
            if line.startswith("f,"):
                frames.append(float(line[2:]))
            elif line.startswith("# label "):
                label = line[8:].strip()
            elif line.startswith("# dropped"):
                sys.exit_with(f"{path}: frames were lost while recording; it cannot be compared")
    start, t = 0, 0.0
    while start < len(frames) and t < skip * 1000:
        t += frames[start]; start += 1
    blocks, block, t = [], [], 0.0
    for ms in frames[start:]:
        block.append(ms); t += ms
        if t >= BLOCK_MS:
            blocks.append(block); block, t = [], 0.0
    return label, blocks

def quantile(values, q):
    values = sorted(values)
    pos = q * (len(values) - 1); lo = int(pos); hi = min(lo + 1, len(values) - 1)
    return values[lo] + (values[hi] - values[lo]) * (pos - lo)

METRICS = [("average", lambda v: sum(v) / len(v)), ("median", lambda v: quantile(v, .5)),
           ("p95", lambda v: quantile(v, .95)), ("p99", lambda v: quantile(v, .99))]

def flat(blocks):
    return [ms for b in blocks for ms in b]

def main():
    def fail(message):
        print("ERROR: " + message, file=sys.stderr); raise SystemExit(2)
    sys.exit_with = fail
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--before", nargs="+", required=True); p.add_argument("--after", nargs="+", required=True)
    p.add_argument("--skip", type=float, default=10, help="seconds to ignore at the start of each file (default 10)")
    a = p.parse_args()
    sides = []
    for name, files in (("before", a.before), ("after", a.after)):
        blocks = []
        for path in files:
            label, b = load(path, a.skip)
            print(f"{name}: {path} label=\"{label}\" {sum(map(len, b))} frames in {len(b)} blocks")
            blocks += b
        if len(blocks) < MIN_BLOCKS:
            fail(f"{name}: only {len(blocks)} blocks of 5 s; at least {MIN_BLOCKS} are needed")
        sides.append(blocks)
    before, after = sides
    rng = random.Random(1)
    # Enough resamples for a 95% interval, limited so that long recordings stay quick to compare.
    rounds = max(200, min(1000, 4_000_000 // (len(flat(before)) + len(flat(after)))))
    changes = {name: [] for name, _ in METRICS}
    for _ in range(rounds):
        x, y = flat(rng.choices(before, k=len(before))), flat(rng.choices(after, k=len(after)))
        for name, f in METRICS:
            changes[name].append(f(y) / f(x) - 1)
    print(f"{'frame time':<10}{'before':>12}{'after':>12}{'change':>9}   95% interval")
    x, y = flat(before), flat(after)
    for name, f in METRICS:
        lo, hi = quantile(changes[name], .025), quantile(changes[name], .975)
        verdict = "faster" if hi < 0 else "slower" if lo > 0 else "no measurable difference"
        print(f"{name:<10}{f(x):>9.2f} ms{f(y):>9.2f} ms{f(y) / f(x) - 1:>+9.1%}   {lo:+.1%} to {hi:+.1%}  {verdict}")
    print("One recording per side cannot separate the change from heat or scene differences." if min(len(a.before), len(a.after)) < 2 else
          "Valid for this device and scene only.")

main()
