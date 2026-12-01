"""Standalone native supervisor tests; no .NET, network or real workspace required."""
import os
import pathlib
import subprocess
import sys
import tempfile
import time

helper = str(pathlib.Path(sys.argv[1]).resolve())
args = subprocess.run([helper, str(os.getpid()), "/bin/bash", "-c",
                       'printf "%s" "$1"; exit 17', "_", "a b; $c"],
                      text=True, capture_output=True, timeout=5)
assert args.returncode == 17 and args.stdout == "a b; $c", args
privileges = subprocess.run([helper, str(os.getpid()), "/bin/bash", "-c",
                             "grep '^NoNewPrivs:' /proc/self/status"],
                            text=True, capture_output=True, timeout=5)
assert privileges.returncode == 0 and privileges.stdout.split()[-1] == "1", privileges
print("no_new_privs inherited by child")

with tempfile.TemporaryDirectory() as folder:
    for mode in ("normal", "cancel", "crash"):
        marker = pathlib.Path(folder) / mode
        script = 'setsid sleep 60 & echo $! > "$1"; sleep .05; '
        script += "exit 17" if mode == "normal" else "wait"
        command = [helper, str(os.getpid()), "/bin/bash", "-c", script, "_", str(marker)]
        if mode == "crash":
            host_code = (
                "import subprocess,os,sys,time; "
                "subprocess.Popen([sys.argv[1],str(os.getpid()),*sys.argv[2:]],"
                "stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL); time.sleep(60)"
            )
            command = [sys.executable, "-c", host_code, helper, *command[2:]]
        process = subprocess.Popen(command, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            for _ in range(200):
                if marker.exists() and marker.stat().st_size:
                    break
                time.sleep(.01)
            child = int(marker.read_text())
            if mode != "normal":
                time.sleep(.1)
            if mode == "cancel":
                process.terminate()
            if mode == "crash":
                process.kill()
            assert process.wait(timeout=5) == {"normal":17, "cancel":143, "crash":-9}[mode]
            for _ in range(200):
                if not pathlib.Path(f"/proc/{child}/stat").exists():
                    break
                time.sleep(.01)
            assert not pathlib.Path(f"/proc/{child}/stat").exists(), (mode, child)
            print(mode, "passed; detached descendant reaped")
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=5)
