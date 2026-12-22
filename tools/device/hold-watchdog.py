#!/usr/bin/env python3
"""Keeps an emulated Android's watchdog from restarting the system because emulation is slow.

  hold-watchdog.py ADB SERIAL

Android's watchdog kills system_server after a minute without an answer, except while a debugger is attached to it. This
attaches one (a JDWP connection that sets nothing) and attaches again if system_server restarts. It ends with the
emulator. Only for emulators; the app under test and its checks are not touched.
"""
import socket, struct, subprocess, sys, time

adb = [sys.argv[1], "-s", sys.argv[2]]

def run(*args):
    try:
        r = subprocess.run(adb + list(args), capture_output=True, text=True, timeout=60)
        return r.stdout.strip() if r.returncode == 0 else ""
    except subprocess.TimeoutExpired:
        return ""

def receive(s, n):
    data = b""
    while len(data) < n:
        part = s.recv(n - len(data))
        if not part:
            raise OSError("closed")
        data += part
    return data

def hold(pid):
    port = run("forward", "tcp:0", f"jdwp:{pid}")
    if not port:
        return
    try:
        with socket.create_connection(("127.0.0.1", int(port)), timeout=300) as s:
            s.sendall(b"JDWP-Handshake")
            if receive(s, 14) != b"JDWP-Handshake":
                return
            s.sendall(struct.pack(">IIBBB", 11, 1, 0, 1, 1))  # VirtualMachine.Version: a first command makes the debugger count
            receive(s, struct.unpack(">I", receive(s, 4))[0] - 4)
            print(time.strftime("%H:%M:%S"), "attached to system_server", pid, flush=True)
            s.settimeout(None)
            while s.recv(4096):
                pass
    except OSError as e:
        print(time.strftime("%H:%M:%S"), "system_server", pid, e, flush=True)
    finally:
        run("forward", "--remove", f"tcp:{port}")

if __name__ == "__main__":
    if "1" not in run("wait-for-device", "shell", "getprop ro.kernel.qemu; getprop ro.boot.qemu").split():
        sys.exit("ERROR: not an emulator; refusing")
    # Now, not later: switching to root restarts the guest's adb and would drop the debugger.
    run("root"); time.sleep(3); run("wait-for-device")
    failures = 0
    while failures < 20:
        pid = (run("shell", "pidof system_server").split() or [""])[0]  # a forked child can be listed after it
        if pid.isdigit():
            failures = 0
            hold(pid)
        elif not run("get-state"):
            failures += 1
        time.sleep(3)
