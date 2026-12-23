#!/usr/bin/env python3
"""Check that patching an APK left the game's own native libraries untouched.

Usage: check-game-libs.py ORIGINAL.apk PATCHED.apk [--replaceable NAME ...]

Every lib/<abi>/*.so in the original must be present, byte-identical, in the patched APK, except the names listed as
replaceable (default: libmain.so, which LemonLoader replaces by design). A mismatched engine library is not a cosmetic
difference: in device round 5 the installer had swapped NeonDrop's libunity.so (engine-code-stripped by the game's
build) for the full UnityDependencies build of the same Unity version, which then called
il2cpp_method_get_param_count(NULL) for an AdaptivePerformance method the game never shipped and crashed.
Exit 0 = unchanged, 1 = a game library was replaced or removed, 2 = usage/input error.
"""
import hashlib
import sys
import zipfile

DEFAULT_REPLACEABLE = {"libmain.so"}


def native_libs(z):
    return {n: z.read(n) for n in z.namelist() if n.startswith("lib/") and n.endswith(".so") and n.count("/") == 2}


def compare(original, patched, replaceable):
    """Returns (checked, problems) for two dicts of entry name -> bytes."""
    problems, checked = [], 0
    for name, data in sorted(original.items()):
        if name.rsplit("/", 1)[-1] in replaceable:
            continue
        checked += 1
        if name not in patched:
            problems.append(f"{name}: missing from the patched APK")
        elif patched[name] != data:
            a, b = hashlib.sha256(data).hexdigest()[:16], hashlib.sha256(patched[name]).hexdigest()[:16]
            problems.append(f"{name}: replaced (original {len(data)} bytes sha256 {a}..., patched "
                            f"{len(patched[name])} bytes sha256 {b}...)")
    return checked, problems


def main(argv):
    args, replaceable = [], set(DEFAULT_REPLACEABLE)
    it = iter(argv)
    for a in it:
        if a == "--replaceable":
            replaceable.add(next(it, ""))
        else:
            args.append(a)
    if len(args) != 2:
        print(__doc__.strip().splitlines()[2], file=sys.stderr)
        return 2
    try:
        with zipfile.ZipFile(args[0]) as o, zipfile.ZipFile(args[1]) as p:
            checked, problems = compare(native_libs(o), native_libs(p), replaceable)
    except (OSError, zipfile.BadZipFile) as e:
        print(f"error: {e}", file=sys.stderr)
        return 2
    if checked == 0:
        print("error: the original APK has no native libraries to compare", file=sys.stderr)
        return 2
    for line in problems:
        print("CHANGED " + line)
    print(f"game native libraries unchanged: {checked - len(problems)}/{checked} "
          f"(replaceable by design: {', '.join(sorted(replaceable))})")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
