#!/usr/bin/env python3
"""Checks that a libhostpolicy.so (arm64) formats HOST_RUNTIME_CONTRACT into a buffer that fits a 16-digit pointer.

hostpolicy does snprintf(buffer, ARRAY_SIZE(buffer), "0x%zx", &host_contract). Stock 10.0.16 passes 18, which cuts a
tagged Android heap pointer (0xb4...) to 15 digits; Runtime/patches/0002 makes it 19. This finds the "0x%zx" string,
the instruction that loads its address, and the `mov w1, #n` size argument next to it.

Usage: check-hostpolicy-contract.py libhostpolicy.so [more.so ...]     exit 0 = all patched, 1 = not, 2 = error
"""
import os, re, subprocess, sys

FMT = b"0x%zx\0"
MIN_SIZE = len("0xffffffffffffffff") + 1


def tool(name):
    ndk = os.environ.get("ANDROID_NDK_HOME", os.path.expanduser("~/android/android-ndk-r28c"))
    path = os.path.join(ndk, "toolchains/llvm/prebuilt/linux-x86_64/bin", name)
    return path if os.path.exists(path) else name


def string_vaddr(path):
    data = open(path, "rb").read()
    offsets = [m.start() for m in re.finditer(re.escape(FMT), data)]
    if len(offsets) != 1:
        raise ValueError(f'expected one "0x%zx" string, found {len(offsets)}')
    off = offsets[0]
    out = subprocess.run([tool("llvm-readelf"), "-lW", path], capture_output=True, text=True, check=True).stdout
    for line in out.splitlines():
        f = line.split()
        if f and f[0] == "LOAD":
            foff, vaddr, filesz = int(f[1], 16), int(f[2], 16), int(f[4], 16)
            if foff <= off < foff + filesz:
                return off - foff + vaddr
    raise ValueError("format string is not in a LOAD segment")


def buffer_sizes(path, addr):
    page, low = addr & ~0xFFF, addr & 0xFFF
    out = subprocess.run([tool("llvm-objdump"), "-d", "--no-show-raw-insn", path],
                         capture_output=True, text=True, check=True).stdout.splitlines()
    sizes = []
    for i, line in enumerate(out):
        m = re.search(r"\badd\s+(x\d+), (x\d+), #0x([0-9a-f]+)$", line)
        if not m or int(m.group(3), 16) != low:
            continue
        prev = "\n".join(out[max(0, i - 3):i])
        if not re.search(rf"\badrp\s+{m.group(2)}, 0x{page:x}\b", prev):
            continue
        for near in out[max(0, i - 4):i + 5]:
            s = re.search(r"\bmov\s+w1, #0x([0-9a-f]+)", near)
            if s:
                sizes.append(int(s.group(1), 16))
                break
    return sizes


def main(paths):
    if not paths:
        print(__doc__.strip().splitlines()[-1], file=sys.stderr)
        return 2
    status = 0
    for path in paths:
        try:
            sizes = buffer_sizes(path, string_vaddr(path))
        except (OSError, ValueError, subprocess.CalledProcessError) as e:
            print(f"ERROR {path}: {e}")
            return 2
        if not sizes:
            print(f"ERROR {path}: could not find the snprintf size argument")
            return 2
        if min(sizes) >= MIN_SIZE:
            print(f"PASS {path}: HOST_RUNTIME_CONTRACT buffer {min(sizes)} bytes (patch 0002 present)")
        else:
            print(f"FAIL {path}: HOST_RUNTIME_CONTRACT buffer {min(sizes)} bytes, needs {MIN_SIZE} "
                  "(stock hostpolicy; truncates tagged Android pointers)")
            status = 1
    return status


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
