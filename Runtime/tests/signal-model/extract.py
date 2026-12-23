#!/usr/bin/env python3
"""Extract verbatim function/typedef/global text from the patched Mono C file.

The output file model_extract.inc is generated only. No code is hand-copied.
Functions are located by name and matched with brace matching (strings and
comments are skipped). Only definitions (name(...) followed by '{') are used.
"""
import re
import sys

FUNCTIONS = [
    "mono_threads_ml_signal_index",
    "melonloader_signal_handler_fallback",
    "ml_v2_signal_generic_handler",
    "signal_add_handler",
    "mono_melonloader_thread_suspend_reload",
]

GLOBAL_PATTERNS = [
    r"^GHashTable\*\s+mono_ml_signal_handler_patched\s*=\s*NULL\s*;",
    r"^static\s+int\s+suspend_signal_num\s*=\s*-1\s*;",
    r"^static\s+int\s+restart_signal_num\s*=\s*-1\s*;",
    r"^static\s+int\s+abort_signal_num\s*=\s*-1\s*;",
]


def _skip_string(src, i):
    quote = src[i]
    i += 1
    while i < len(src):
        if src[i] == "\\":
            i += 2
            continue
        if src[i] == quote:
            return i + 1
        i += 1
    return i


def _skip_comment(src, i):
    if src.startswith("//", i):
        nl = src.find("\n", i)
        return len(src) if nl < 0 else nl + 1
    if src.startswith("/*", i):
        end = src.find("*/", i + 2)
        return len(src) if end < 0 else end + 2
    return i


def match_brace(src, open_idx):
    """Return index of the '}' that matches the '{' at open_idx."""
    assert src[open_idx] == "{"
    depth = 0
    i = open_idx
    while i < len(src):
        c = src[i]
        if c in ('"', "'"):
            i = _skip_string(src, i)
            continue
        if c == "/" and (src.startswith("//", i) or src.startswith("/*", i)):
            i = _skip_comment(src, i)
            continue
        if c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0:
                return i
        i += 1
    raise ValueError("unmatched brace at %d" % open_idx)


def match_paren(src, open_idx):
    assert src[open_idx] == "("
    depth = 0
    i = open_idx
    while i < len(src):
        c = src[i]
        if c in ('"', "'"):
            i = _skip_string(src, i)
            continue
        if c == "/" and (src.startswith("//", i) or src.startswith("/*", i)):
            i = _skip_comment(src, i)
            continue
        if c == "(":
            depth += 1
        elif c == ")":
            depth -= 1
            if depth == 0:
                return i
        i += 1
    raise ValueError("unmatched paren at %d" % open_idx)


def extract_function(src, name):
    for m in re.finditer(r"\b" + re.escape(name) + r"\s*\(", src):
        paren = src.find("(", m.start())
        close = match_paren(src, paren)
        j = close + 1
        while j < len(src) and src[j].isspace():
            j += 1
        if j >= len(src) or src[j] != "{":
            continue
        end = match_brace(src, j)
        # Walk back over the name's preceding token(s) to find the return type.
        p = m.start() - 1
        while p >= 0 and src[p].isspace():
            p -= 1
        while p >= 0 and (src[p].isalnum() or src[p] == "_"):
            p -= 1
        line_start = src.rfind("\n", 0, p + 1) + 1
        return src[line_start:end + 1]
    raise ValueError("function definition not found: " + name)


def extract_merged_typedef(src):
    idx = src.find("struct MergedSignalHandle")
    if idx < 0:
        raise ValueError("struct MergedSignalHandle not found")
    line_start = src.rfind("\n", 0, idx) + 1
    brace = src.find("{", idx)
    end_brace = match_brace(src, brace)
    # The typedef alias is on a separate line after the closing brace.
    typedef_pos = src.find("typedef struct MergedSignalHandle", end_brace)
    if typedef_pos < 0:
        raise ValueError("typedef alias for MergedSignalHandle not found")
    semi = src.find(";", typedef_pos)
    if semi < 0:
        raise ValueError("end of MergedSignalHandle typedef not found")
    return src[line_start:semi + 1]


def main():
    if len(sys.argv) != 3:
        sys.stderr.write("usage: extract.py <patched.c> <out.inc>\n")
        return 2
    inp, outp = sys.argv[1], sys.argv[2]
    with open(inp, "r", encoding="utf-8") as f:
        src = f.read()

    parts = []
    parts.append("/* GENERATED FILE - DO NOT EDIT. Created by extract.py from "
                 + inp + " */\n")

    parts.append("/* struct MergedSignalHandle typedef (verbatim) */\n")
    parts.append(extract_merged_typedef(src) + "\n\n")

    parts.append("/* globals (verbatim) */\n")
    for pat in GLOBAL_PATTERNS:
        m = re.search(pat, src, re.MULTILINE)
        if not m:
            raise ValueError("global not found: " + pat)
        parts.append(m.group(0) + "\n")
    parts.append("\n")

    for fn in FUNCTIONS:
        parts.append("/* function %s (verbatim) */\n" % fn)
        parts.append(extract_function(src, fn) + "\n\n")

    with open(outp, "w", encoding="utf-8") as f:
        f.write("".join(parts))
    return 0


if __name__ == "__main__":
    sys.exit(main())
