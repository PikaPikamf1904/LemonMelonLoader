#!/usr/bin/env python3
"""Inventory of the libil2cpp.so exports LemonLoader uses, checked against one game's library.

Usage:
  tools/check-il2cpp-exports.py GAME.apk|libil2cpp.so   report; exit 1 if a startup or injection export is missing
  tools/check-il2cpp-exports.py --self-check            exit 1 if the sources use an export this file does not classify

Categories (what happens on the device when the export is missing):
  startup    Bootstrap cannot hook or drive IL2CPP (unity-rs, Rust/Bootstrap). Startup fails.
  injection  An Il2CppInterop class-injection hook finder needs it. That hook is skipped and injected
             types (the support module's component, mods' MonoBehaviours) do not work.
  optional   Looked up with a fallback, or only used by code that never runs (see notes).
  lazy       Il2CppInterop P/Invoke (IL2CPP.cs). Bound on first call; missing only throws
             EntryPointNotFoundException if something calls it.
Found on Unity 6000.4.2f1 (NeonDrop): every startup/injection export is present; the only lazy ones missing are
the class bitmap, liveness and get_all_attached_threads exports, none of which is called.
"""
import os
import re
import struct
import sys
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

STARTUP = {
    # unity-rs (Rust/Bootstrap dependency) Il2CppExports; il2cpp_init and il2cpp_runtime_invoke are detoured.
    "il2cpp_init", "il2cpp_runtime_invoke", "il2cpp_thread_current", "il2cpp_thread_attach",
    "il2cpp_domain_get", "il2cpp_method_get_name", "il2cpp_add_internal_call", "il2cpp_string_new",
}
INJECTION = {
    # Il2CppInterop Injection/Hooks/*: GetIl2CppExport(nameof(...)) then xref scanning.
    "il2cpp_class_from_il2cpp_type",     # Class::FromIl2CppType
    "il2cpp_class_from_name",            # Class::FromName
    "il2cpp_object_get_virtual_method",  # GenericMethod::GetMethod
    "il2cpp_image_get_class",            # MetadataCache::GetTypeInfoFromTypeDefinitionIndex
    "il2cpp_field_static_get_value",     # Class::GetFieldDefaultValue
}
OPTIONAL = {
    # Rust/Bootstrap base_assembly/dotnet.rs: only read by the Mono thread checker, which the live signal handler
    # does not call (Runtime/REVIEW-0001.md M4). Unity 6 no longer exports it.
    "il2cpp_thread_get_all_attached_threads",
    # InjectorHelpers.FindClassInit: BNM route first, then mono_* / il2cpp_class_has_references substitutes.
    "il2cpp_array_new_specific", "il2cpp_class_has_references",
}

SOURCE_PATTERNS = [
    # (directory, file regex, name regex)
    ("Rust/Bootstrap/src", r"\.rs$", r'"(il2cpp_\w+)"'),
    ("External/Il2CppInterop/Il2CppInterop.Runtime", r"\.cs$", r"GetIl2CppExport\(nameof\(IL2CPP\.(il2cpp_\w+)\)"),
    ("MelonLoader", r"\.cs$", r'GetIl2CppExport\(nameof\(IL2CPP\.(il2cpp_\w+)\)|Export\("(il2cpp_\w+)"'),
    ("Dependencies", r"\.cs$", r'GetIl2CppExport\(nameof\(IL2CPP\.(il2cpp_\w+)\)|Export\("(il2cpp_\w+)"'),
]
IL2CPP_CS = "External/Il2CppInterop/Il2CppInterop.Runtime/IL2CPP.cs"


def source_names():
    found = {}
    for rel, file_re, name_re in SOURCE_PATTERNS:
        for dirpath, _, files in os.walk(os.path.join(ROOT, rel)):
            for f in files:
                if not re.search(file_re, f):
                    continue
                path = os.path.join(dirpath, f)
                text = open(path, encoding="utf-8", errors="replace").read()
                for m in re.finditer(name_re, text):
                    name = next(g for g in m.groups() if g)
                    found.setdefault(name, os.path.relpath(path, ROOT))
    return found


def lazy_names():
    text = open(os.path.join(ROOT, IL2CPP_CS), encoding="utf-8", errors="replace").read()
    return set(re.findall(r"static extern [^(]*?\b(il2cpp_\w+)\s*\(", text))


def elf_exports(data):
    """Defined dynamic symbols of an ELF64 little-endian shared object."""
    if data[:4] != b"\x7fELF" or data[4] != 2 or data[5] != 1:
        raise ValueError("not an ELF64 little-endian file")
    shoff, = struct.unpack_from("<Q", data, 0x28)
    shentsize, shnum = struct.unpack_from("<HH", data, 0x3A)
    secs = [struct.unpack_from("<IIQQQQIIQQ", data, shoff + i * shentsize) for i in range(shnum)]
    names = set()
    for sec in secs:
        if sec[1] != 11:  # SHT_DYNSYM
            continue
        strtab = secs[sec[6]]
        for off in range(sec[4], sec[4] + sec[5], sec[9] or 24):
            st_name, st_info, _, st_shndx, st_value, _ = struct.unpack_from("<IBBHQQ", data, off)
            if st_name == 0 or st_shndx == 0:
                continue
            start = strtab[4] + st_name
            names.add(data[start:data.index(b"\0", start)].decode("ascii", "replace"))
    return names


def load(path):
    if zipfile.is_zipfile(path):
        with zipfile.ZipFile(path) as z:
            return z.read("lib/arm64-v8a/libil2cpp.so")
    return open(path, "rb").read()


def self_check():
    classified = STARTUP | INJECTION | OPTIONAL
    unknown = {n: f for n, f in source_names().items() if n not in classified}
    lazy = lazy_names()
    if unknown:
        for n, f in sorted(unknown.items()):
            print(f"UNCLASSIFIED {n} (first use: {f})")
        return 1
    if len(lazy) < 100:
        print(f"FAIL: only {len(lazy)} P/Invokes parsed from {IL2CPP_CS}; the pattern no longer matches")
        return 1
    print(f"self-check: {len(classified)} classified exports cover every source lookup; {len(lazy)} lazy P/Invokes")
    return 0


def main(argv):
    if len(argv) == 2 and argv[1] == "--self-check":
        return self_check()
    if len(argv) != 2:
        print(__doc__)
        return 2
    exports = {n for n in elf_exports(load(argv[1])) if n.startswith("il2cpp_")}
    lazy = lazy_names() - STARTUP - INJECTION - OPTIONAL
    status = 0
    for label, names, fatal in (("startup", STARTUP, True), ("injection", INJECTION, True),
                                ("optional", OPTIONAL, False), ("lazy", lazy, False)):
        missing = sorted(names - exports)
        print(f"{label:9} {len(names) - len(missing)}/{len(names)} present"
              + (f"; MISSING: {', '.join(missing)}" if missing else ""))
        if missing and fatal:
            status = 1
    print(f"il2cpp exports in library: {len(exports)}")
    print("RESULT=" + ("OK" if status == 0 else "MISSING_REQUIRED"))
    return status


if __name__ == "__main__":
    sys.exit(main(sys.argv))
