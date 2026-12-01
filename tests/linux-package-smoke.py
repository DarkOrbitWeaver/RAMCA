"""Exercise a published RAMCA apphost using temporary loopback-only state."""
import json
import os
import pathlib
import re
import signal
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

root = pathlib.Path(sys.argv[1]).resolve()
exe = root / "LocalIdeBridge"
assert exe.is_file() and os.access(root / "ramca-supervise", os.X_OK)
inventory = set(re.findall(r"^\| `([^`]+)` \|", (root / "docs/LINUX_TOOL_COMPATIBILITY.md").read_text(), re.M))
registry = set(re.findall(r"^### `([^`]+)`$", (root / "docs/TOOLS.md").read_text(), re.M))
assert inventory == registry, (sorted(inventory-registry), sorted(registry-inventory))
assert len(registry) == 71

with tempfile.TemporaryDirectory() as temporary:
    home = pathlib.Path(temporary) / "state"
    workspace = pathlib.Path(temporary) / "workspace"
    subprocess.run([str(exe), "--home", str(home), "setup", "--workspace", str(workspace),
                    "--create-workspace", "--mode", "localhost", "--port", "0"],
                   check=True, timeout=30, stdout=subprocess.DEVNULL)
    with open(pathlib.Path(temporary) / "host.log", "w+") as log:
        process = subprocess.Popen([str(exe), "--home", str(home), "host"], stdout=log, stderr=log)
        try:
            pid_file = home / "data/host.pid"
            for _ in range(300):
                if process.poll() is not None:
                    log.seek(0)
                    raise RuntimeError("Published host exited: " + log.read())
                if pid_file.exists():
                    break
                time.sleep(.1)
            base = pid_file.read_text().split("|")[1]
            key = (home / "data/secret.key").read_text().strip()
            assert (home / "data/secret.key").stat().st_mode & 0o077 == 0
            try:
                urllib.request.urlopen(base + "/api/v1/info", timeout=5)
                raise AssertionError("Unauthenticated request accepted")
            except urllib.error.HTTPError as error:
                assert error.code == 401
            def rpc(method, parameters=None, name=None):
                params = dict(parameters or {})
                params["_meta"] = {
                    "io.modelcontextprotocol/protocolVersion":"2026-07-28",
                    "io.modelcontextprotocol/clientCapabilities":{},
                    "io.modelcontextprotocol/clientInfo":{"name":"linux-smoke","version":"1.0"}
                }
                headers = {
                    "Authorization":"Bearer "+key, "Content-Type":"application/json",
                    "MCP-Protocol-Version":"2026-07-28", "Mcp-Method":method
                }
                if name:
                    headers["Mcp-Name"] = name
                body = json.dumps({"jsonrpc":"2.0","id":1,"method":method,"params":params}).encode()
                with urllib.request.urlopen(urllib.request.Request(base+"/mcp", body, headers), timeout=10) as response:
                    result = json.load(response)
                assert "error" not in result, result
                return result["result"]
            advertised = {tool["name"] for tool in rpc("tools/list")["tools"]}
            assert {"run_command","project_context","execute_once","read_context","workflow_run"} <= advertised
            def call(name, arguments):
                result = rpc("tools/call", {"name":name,"arguments":arguments}, name)
                assert not result.get("isError"), result
                return result
            call("workspace_status", {})
            call("create_file", {"path":"smoke.txt","content":"portable"})
            assert (workspace / "smoke.txt").read_text() == "portable"
            call("run_command", {"command":"printf native > shell.txt","useShell":True})
            assert (workspace / "shell.txt").read_text() == "native"
            process.send_signal(signal.SIGTERM)
            assert process.wait(timeout=15) == 0
            assert not pid_file.exists(), "Host PID file not removed"
            print("Published host: auth, MCP discovery, file operation, Bash and SIGTERM passed")
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=5)
