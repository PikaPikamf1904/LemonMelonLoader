#!/usr/bin/env python3
"""Checks that a dotnet/ folder is a layout hostfxr can resolve a framework from.

Usage: tools/check-framework-layout.py DOTNET_DIR

Why: hostfxr silently skips a shared/Microsoft.NETCore.App/<version> directory that has no
Microsoft.NETCore.App.deps.json and then reports "It was not possible to find any compatible framework version".
Checks (exit 1 on any failure):
  - host/fxr/<v>/libhostfxr.so exists and a matching framework version directory exists;
  - the framework directory has Microsoft.NETCore.App.deps.json and Microsoft.NETCore.App.runtimeconfig.json,
    libhostpolicy.so, libcoreclr.so and System.Private.CoreLib.dll;
  - the deps.json targets a linux-bionic-arm64 runtime and every managed (runtime) and native asset it lists exists,
    except link-time static archives (*.a), which are intentionally not shipped.
"""
import json
import os
import sys

REQUIRED = ["Microsoft.NETCore.App.deps.json", "Microsoft.NETCore.App.runtimeconfig.json",
            "libhostpolicy.so", "libcoreclr.so", "System.Private.CoreLib.dll"]


def check(root):
    errs = []
    fxr = os.path.join(root, "host", "fxr")
    fx = os.path.join(root, "shared", "Microsoft.NETCore.App")
    fxr_versions = sorted(os.listdir(fxr)) if os.path.isdir(fxr) else []
    fx_versions = sorted(os.listdir(fx)) if os.path.isdir(fx) else []
    if not fxr_versions:
        errs.append("no host/fxr/<version> directory")
    for v in fxr_versions:
        if not os.path.isfile(os.path.join(fxr, v, "libhostfxr.so")):
            errs.append("host/fxr/%s/libhostfxr.so missing" % v)
    if not fx_versions:
        errs.append("no shared/Microsoft.NETCore.App/<version> directory")
    for v in fx_versions:
        d = os.path.join(fx, v)
        for f in REQUIRED:
            if not os.path.isfile(os.path.join(d, f)):
                errs.append("shared/Microsoft.NETCore.App/%s/%s missing" % (v, f))
        deps = os.path.join(d, "Microsoft.NETCore.App.deps.json")
        if not os.path.isfile(deps):
            continue
        try:
            data = json.load(open(deps, encoding="utf-8"))
        except ValueError as e:
            errs.append("%s is not valid JSON: %s" % (deps, e))
            continue
        target = data.get("runtimeTarget", {}).get("name", "")
        if not target.endswith("/linux-bionic-arm64"):
            errs.append("deps.json runtimeTarget is %r, expected a linux-bionic-arm64 target" % target)
        for tname, t in data.get("targets", {}).items():
            for pkg, entry in t.items():
                for section in ("runtime", "native"):
                    for asset in entry.get(section, {}):
                        base = os.path.basename(asset)
                        if base.endswith(".a"):
                            continue
                        if not os.path.exists(os.path.join(d, base)):
                            errs.append("deps.json lists %s asset %s but it is not in the framework folder" % (section, base))
    for v in fxr_versions:
        if v not in fx_versions:
            errs.append("host/fxr/%s has no matching framework directory" % v)
    return errs


def main(argv):
    if len(argv) != 2:
        print(__doc__.split("\n\n")[0], file=sys.stderr)
        return 2
    if not os.path.isdir(argv[1]):
        print("check-framework-layout: not a directory: %s" % argv[1], file=sys.stderr)
        return 2
    errs = check(argv[1])
    for e in errs:
        print("FAIL: " + e)
    if errs:
        return 1
    print("PASS: framework layout is complete (%s)" % argv[1])
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
