#!/usr/bin/env python3
"""End-to-end tests for scripts/ramca.py against a stdlib mock of the RAMCA
gateway (no dotnet available in this sandbox).

The mock implements the contracts the CLI depends on:
  - GET /health (open), everything else Bearer-authenticated
  - gateway error envelope {success,errorCode,errorMessage} and local-listener
    envelope {ok:false,error:{code,message}} (style flag)
  - GET /api/v1/info, GET /api/v1/tools[?profile=full], GET /api/v1/client/ramca.py
  - POST /api/v1/tools/{tool}/invoke incl. raw octet-stream upload/download
  - transfer protocol (begin/chunk/status/finish, nextOffset, transfer_* codes)
  - job lifecycle (job_start/job_events/job_status/job_cancel/job_list)
  - Origin rejection, one-shot 429 with Retry-After

Run:  python3 tests/portable-cli/test_ramca_cli.py
"""

import hashlib
import json
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import urllib.error
import urllib.parse
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
SCRIPT = REPO_ROOT / "scripts" / "ramca.py"
KEY = "ramca_test_" + "0123456789abcdef" * 4  # stands in for the 68-char session key
WS_NAME = "mockws"

TERMINAL = {"succeeded", "failed", "timed_out", "cancelled", "interrupted_restart"}


# --------------------------------------------------------------------------- mock state


class MockState:
    def __init__(self, ws_dir, style="gateway"):
        self.ws = Path(ws_dir)
        self.style = style
        self.origin_seen = False
        self.rate_limit_next_info = False
        self.info_hits = 0
        self.mutations = 0
        self.op_store = {}
        self.jobs = {}
        self.job_seq = 0
        self.uploads = {}
        self.last_notifications = []
        self.last_operation_ids = []
        self.raw_upload_saw_operation_id = False
        self.scripts_bytes = SCRIPT.read_bytes()


def _json_bytes(obj):
    return json.dumps(obj, ensure_ascii=False).encode("utf-8")


def _sha(data):
    return hashlib.sha256(data).hexdigest()


def make_handler(state):
    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, *args):
            pass

        # ---------------------------------------------------------- helpers
        def _read_body(self):
            length = int(self.headers.get("Content-Length") or 0)
            return self.rfile.read(length) if length else b""

        def _send(self, status, body, content_type="application/json; charset=utf-8", extra=None):
            if isinstance(body, (dict, list)):
                body = _json_bytes(body)
            self.send_response(status)
            self.send_header("Content-Type", content_type)
            self.send_header("Content-Length", str(len(body)))
            for name, value in (extra or {}).items():
                self.send_header(name, value)
            self.end_headers()
            self.wfile.write(body)

        def _error(self, status, code, message, data=None):
            if state.style == "local":
                payload = {"ok": False, "error": {"code": code, "message": message}}
                if data is not None:
                    payload["error"]["data"] = data
                extra = {"WWW-Authenticate": "Bearer"} if status == 401 else None
            else:
                payload = {"success": False, "errorCode": code, "errorMessage": message}
                if data is not None:
                    payload["data"] = data
                extra = None
            self._send(status, payload, extra=extra)

        def _ok(self, summary, data=None, status=200):
            payload = {"success": True, "summary": summary, "data": data}
            self._send(status, payload)

        def _authorized(self):
            if self.headers.get("Origin"):
                state.origin_seen = True
                self._error(403, "forbidden_origin", "Browser-origin requests are not supported.")
                return False
            auth = self.headers.get("Authorization") or ""
            if auth != "Bearer " + KEY:
                self._error(401, "unauthorized", "A valid temporary RAMCA session key is required.")
                return False
            return True

        # ---------------------------------------------------------- routing
        def do_GET(self):
            path = self.path.split("?", 1)[0]
            if path == "/health":
                self._send(200, {"ok": True})
                return
            if not self._authorized():
                return
            if path == "/api/v1/info":
                state.info_hits += 1
                if state.rate_limit_next_info:
                    state.rate_limit_next_info = False
                    self._send(429, {"success": False, "errorCode": "request_rate_limited",
                                     "errorMessage": "Session request limit exceeded."},
                              extra={"Retry-After": "0"})
                    return
                self._send(200, {"ok": True, "service": "RAMCA-mock", "version": "1.0.0",
                                 "status": "online", "sessionId": "mock-session",
                                 "workspace": str(state.ws), "activeWorkspace": str(state.ws)})
                return
            if path == "/api/v1/tools":
                profile = "full" if "profile=full" in self.path else "compact"
                tools = catalog(state, full=(profile == "full"))
                self._send(200, {"ok": True, "profile": profile, "count": len(tools),
                                 "total": len(tools), "tools": tools})
                return
            if path == "/api/v1/client/ramca.py":
                self._send(200, state.scripts_bytes, content_type="text/x-python; charset=utf-8",
                           extra={"X-RAMCA-Client-Sha256": _sha(state.scripts_bytes)})
                return
            self._error(404, "not_found", "No such route: %s" % path)

        def do_POST(self):
            path = self.path.split("?", 1)[0]
            if not self._authorized():
                self._read_body()
                return
            match = re.fullmatch(r"/api/v1/tools/([^/]+)/invoke", path)
            if not match:
                self._read_body()
                self._error(404, "not_found", "No such route: %s" % path)
                return
            tool = urllib.parse.unquote(match.group(1))
            content_type = (self.headers.get("Content-Type") or "").split(";")[0].strip()
            if tool == "artifact_upload" and content_type == "application/octet-stream":
                if self.headers.get("X-RAMCA-Operation-Id"):
                    state.raw_upload_saw_operation_id = True
                    self._read_body()
                    self._error(400, "malformed_json", "Operation-Id is not allowed on raw upload")
                    return
                self._handle_upload_chunk()
                return
            body = self._read_body()
            try:
                args = json.loads(body.decode("utf-8")) if body else {}
            except ValueError:
                self._error(400, "malformed_json", "Request body must be a JSON object.")
                return
            if not isinstance(args, dict):
                self._error(400, "malformed_json", "Request body must be a JSON object.")
                return
            if self.headers.get("X-RAMCA-Notifications"):
                state.last_notifications.append(tool)
            if self.headers.get("X-RAMCA-Operation-Id"):
                state.last_operation_ids.append(self.headers.get("X-RAMCA-Operation-Id"))
            self._handle_tool(tool, args)

        # ---------------------------------------------------------- tools
        def _handle_tool(self, tool, args):
            handler = TOOLS.get(tool)
            if handler is None:
                self._error(404, "unknown_tool", "Unknown tool '%s'." % tool)
                return
            handler(self, state, args)

        def _bad_args(self, message):
            # local listener maps invalid_arguments -> 400; gateway -> 422
            if state.style == "local":
                self._error(400, "invalid_arguments", message)
            else:
                self._error(422, "invalid_arguments", message)

        # ---------------------------------------------------------- raw upload
        def _handle_upload_chunk(self):
            query = urllib.parse.parse_qs(urllib.parse.urlsplit(self.path).query)
            upload_id = (query.get("uploadId") or [""])[0].lower()
            rel = (query.get("path") or [""])[0]
            try:
                offset = int((query.get("offset") or ["-1"])[0])
            except ValueError:
                offset = -1
            block = self._read_body()
            manifest = state.uploads.get(upload_id)
            if manifest is None or manifest["path"] != rel:
                self._error(404, "not_found", "Transfer is not available to this identity and destination.")
                return
            staged = manifest["staged"]
            if len(block) > 1024 * 1024:
                self._error(413, "artifact_limit", "Chunk exceeds the 1 MiB limit.")
                return
            if offset > len(staged):
                self._error(422, "transfer_offset", "Resume at the returned byte offset.",
                           data={"nextOffset": len(staged)})
                return
            if offset < len(staged):
                self._error(422, "transfer_conflict", "Chunk overlaps already-staged bytes.",
                           data={"nextOffset": len(staged)})
                return
            if manifest.get("drop_at") is not None and offset == manifest["drop_at"] \
                    and not manifest.get("dropped"):
                # acknowledge the chunk without persisting it (respond-then-crash simulation),
                # so the next offset is a lie and the client must recover via transfer_offset
                manifest["dropped"] = True
                receipt = manifest_receipt(manifest)
                receipt["nextOffset"] = offset + len(block)
                self._ok("Stored chunk.", receipt)
                return
            staged.extend(block)
            self._ok("Stored chunk.", manifest_receipt(manifest))

        # ---------------------------------------------------------- job events
        def _job_events(self, args):
            job_id = args.get("jobId")
            job = state.jobs.get(job_id)
            if job is None:
                self._error(404, "not_found", "Job '%s' not found." % job_id)
                return
            after = int(args.get("afterEventId") or 0)
            include_result = bool(args.get("includeResult"))
            job["polls"] += 1
            if job["outcome"] != "never" and job["status"] == "running" and job["polls"] >= 2:
                job["status"] = "succeeded" if job["outcome"] == "succeeded" else "failed"
                job["events"].append({"eventId": len(job["events"]) + 1, "kind": "completed",
                                      "message": "job %s" % job["status"]})
                if job["outcome"] == "succeeded":
                    job["result"] = {"success": True, "summary": "job finished",
                                     "data": {"tool": job["tool"], "value": 42}}
                else:
                    job["result"] = {"success": False, "errorCode": "execution_error",
                                     "errorMessage": "job exploded"}
            events = [e for e in job["events"] if e["eventId"] > after]
            last_id = max((e["eventId"] for e in job["events"]), default=after)
            terminal = job["status"] in TERMINAL
            data = {"jobId": job_id, "jobStatus": job["status"], "lastEventId": last_id,
                    "changed": bool(events), "terminal": terminal, "count": len(events),
                    "events": events, "logExecId": "exec_%s" % job_id}
            if terminal and include_result:
                data["result"] = job["result"]
            self._ok("Polled job %s." % job_id, data)

        # ---------------------------------------------------------- artifact read
        def _artifact_read(self, args):
            rel = args.get("path")
            if not rel:
                self._bad_args("path is required.")
                return
            target = state.ws / rel
            action = args.get("action") or "info"
            if not target.is_file():
                self._error(404, "not_found", "File not found: %s" % rel)
                return
            data = target.read_bytes()
            version = "%d:%d" % (len(data), target.stat().st_mtime_ns)
            if action == "info":
                self._ok("Artifact metadata.", {"path": rel, "sizeBytes": len(data),
                                                "sha256": _sha(data), "version": version,
                                                "maxChunkBytes": 1024})
                return
            if action == "chunk":
                if str(args.get("version")) != version:
                    self._error(409, "stale_file", "Version mismatch; re-read info.")
                    return
                offset = int(args.get("offset") or 0)
                count = min(int(args.get("count") or 65536), 1024 * 1024)
                block = data[offset:offset + count]
                if "application/octet-stream" in (self.headers.get("Accept") or ""):
                    self._send(200, block, content_type="application/octet-stream",
                               extra={"X-RAMCA-Chunk-Sha256": _sha(block),
                                      "X-RAMCA-File-Size": str(len(data)),
                                      "X-RAMCA-Offset": str(offset)})
                else:
                    import base64
                    self._ok("Chunk.", {"path": rel, "offset": offset,
                                        "dataBase64": base64.b64encode(block).decode("ascii")})
                return
            self._bad_args("Unknown action: %s" % action)

    return Handler


def manifest_receipt(manifest):
    staged = manifest["staged"]
    return {"uploadId": manifest["uploadId"], "path": manifest["path"],
            "sizeBytes": manifest["size"], "sha256": manifest["sha256"],
            "nextOffset": len(staged), "complete": len(staged) >= manifest["size"],
            "reverted": False, "editId": "ed_" + manifest["uploadId"][:8],
            "maxChunkBytes": 1024}


# --------------------------------------------------------------------------- tool catalog


def _schema(properties, required=None):
    schema = {"type": "object", "properties": properties}
    if required:
        schema["required"] = required
    return schema


def catalog(state, full):
    entries = [
        ("read_file", "editing", "Read a workspace file.", True, True,
         _schema({"path": {"type": "string"}, "maxChars": {"type": "integer"},
                  "includeLineNumbers": {"type": "boolean"}}, ["path"])),
        ("filename_search", "code_intel", "Search filenames by glob or substring.", True, True,
         _schema({"pattern": {"type": "string"}, "directory": {"type": "string"},
                  "maxResults": {"type": "integer"}}, ["pattern"])),
        ("tool_discover", "discovery", "Find tools by exact name or keyword.", True, True,
         _schema({"query": {"type": "string"}, "offset": {"type": "integer"},
                  "limit": {"type": "integer"}, "schemas": {"type": "boolean"}})),
        ("workspace_list", "workspace", "List trusted workspace aliases.", True, True,
         _schema({})),
        ("execute_once", "operations", "Replay-safe mutation wrapper.", False, True,
         _schema({"operationId": {"type": "string"}, "tool": {"type": "string"},
                  "arguments": {"type": "object"}}, ["operationId", "tool", "arguments"])),
        ("mock_mutations", "testing", "Counts mutations for replay tests.", False, False,
         _schema({})),
        ("job_start", "jobs", "Start a tool as a background job.", False, False,
         _schema({"tool": {"type": "string"}, "arguments": {"type": "object"},
                  "timeoutSeconds": {"type": "integer"}}, ["tool", "arguments"])),
        ("job_events", "jobs", "Poll job events.", True, True,
         _schema({"jobId": {"type": "string"}, "afterEventId": {"type": "integer"},
                  "limit": {"type": "integer"}, "waitMs": {"type": "integer"},
                  "waitForTerminal": {"type": "boolean"},
                  "includeResult": {"type": "boolean"}}, ["jobId"])),
        ("job_status", "jobs", "Job status snapshot.", True, True,
         _schema({"jobId": {"type": "string"}, "includeResult": {"type": "boolean"}}, ["jobId"])),
        ("job_cancel", "jobs", "Cancel a running job.", False, True,
         _schema({"jobId": {"type": "string"}}, ["jobId"])),
        ("job_list", "jobs", "Paginated job list.", True, True,
         _schema({"sessionId": {"type": "string"}, "status": {"type": "string"},
                  "limit": {"type": "integer"}, "offset": {"type": "integer"}})),
        ("artifact_read", "editing", "Inspect or read binary artifacts.", True, True,
         _schema({"path": {"type": "string"}, "action": {"type": "string"},
                  "offset": {"type": "integer"}, "count": {"type": "integer"},
                  "version": {"type": "string"}}, ["path"])),
        ("artifact_upload", "editing", "Chunked binary transfer.", False, True,
         _schema({"action": {"type": "string"}, "uploadId": {"type": "string"},
                  "path": {"type": "string"}, "sizeBytes": {"type": "integer"},
                  "sha256": {"type": "string"}, "expectedSha256": {"type": "string"}},
                 ["action", "uploadId", "path"])),
        ("read_log", "execution", "Read an execution log range.", True, True,
         _schema({"execId": {"type": "string"}, "startLine": {"type": "integer"},
                  "maxLines": {"type": "integer"}, "contains": {"type": "string"}}, ["execId"])),
        ("board_sync", "board", "Read room messages and tasks.", True, True,
         _schema({"roomId": {"type": "string"}, "agentId": {"type": "string"},
                  "credential": {"type": "string"}, "after": {"type": "integer"},
                  "limit": {"type": "integer"}, "taskOffset": {"type": "integer"},
                  "includeSnapshot": {"type": "boolean"}},
                 ["roomId", "agentId", "credential"])),
        ("slow_tool", "testing", "Sleeps three seconds.", False, False, _schema({})),
        ("fail_tool", "testing", "Always fails.", False, False, _schema({})),
        ("bad_request_tool", "testing", "Always 400.", False, False, _schema({})),
        ("workspace_violation_tool", "testing", "Always 403 workspace_violation.", False, False,
         _schema({})),
    ]
    tools = []
    for name, category, description, ro, idem, schema in entries:
        item = {"name": name, "category": category, "description": description,
                "readOnly": ro, "idempotent": idem}
        if full:
            item["inputSchema"] = schema
        tools.append(item)
    return tools


# --------------------------------------------------------------------------- tool handlers


def _require(args, key, handler):
    value = args.get(key)
    if value is None or value == "":
        handler._bad_args("%s is required." % key)
        return None
    return value


def t_read_file(h, state, args):
    rel = _require(args, "path", h)
    if rel is None:
        return
    target = state.ws / rel
    if not target.is_file():
        h._error(404, "not_found", "File not found: %s" % rel)
        return
    raw = target.read_bytes()
    try:
        content = raw.decode("utf-8")
    except UnicodeDecodeError:
        content = raw.decode("utf-8", "replace")
    max_chars = int(args.get("maxChars") or 32000)
    max_chars = max(256, min(max_chars, 128000))
    truncated = len(content) > max_chars
    if truncated:
        content = content[:max_chars]
    lines = content.count("\n") + (1 if content and not content.endswith("\n") else 0)
    data = {"path": rel, "sha256": _sha(raw), "encoding": "utf-8", "lineEnding": "LF",
            "totalLines": lines, "sizeBytes": len(raw), "truncated": truncated,
            "content": content}
    if args.get("includeLineNumbers"):
        data["content"] = "\n".join("%d\t%s" % (i + 1, line)
                                    for i, line in enumerate(content.splitlines()))
    h._ok("Read %s." % rel, data)


def t_filename_search(h, state, args):
    rel_dir = _require(args, "pattern", h)
    if rel_dir is None:
        return
    pattern = rel_dir
    directory = args.get("directory") or ""
    max_results = int(args.get("maxResults") or 100)
    max_results = max(1, min(max_results, 500))
    matches = []
    globby = ("*" in pattern) or ("?" in pattern)
    for root, dirs, files in os.walk(state.ws):
        dirs[:] = [d for d in dirs if d not in (".git", "bin", "obj", "node_modules")]
        for name in files:
            full = Path(root) / name
            rel = full.relative_to(state.ws).as_posix()
            if directory and not rel.startswith(directory.rstrip("/") + "/"):
                continue
            hit = re.fullmatch(re.escape(pattern).replace(r"\*", ".*").replace(r"\?", "."),
                               name) if globby else (pattern.lower() in name.lower())
            if globby and not hit:
                continue
            if not globby and not hit:
                continue
            matches.append({"path": rel, "sizeBytes": full.stat().st_size})
            if len(matches) >= max_results:
                break
    h._ok("Found %d file name match(es)." % len(matches),
          {"pattern": pattern, "count": len(matches), "truncated": False, "matches": matches})


def t_tool_discover(h, state, args):
    query = str(args.get("query") or "").strip()
    limit = max(1, min(int(args.get("limit") or 8), 20))
    offset = max(0, int(args.get("offset") or 0))
    want_schemas = bool(args.get("schemas"))
    all_tools = catalog(state, full=True)
    exact = next((t for t in all_tools if t["name"].lower() == query.lower()), None)
    if exact is not None:
        items = [exact]
    elif query == "":
        items = all_tools
    else:
        lowered = query.lower()
        items = [t for t in all_tools
                 if lowered in t["name"].lower() or lowered in t["category"].lower()
                 or lowered in t["description"].lower()]
    page = items[offset:offset + limit]
    if not want_schemas and exact is None:
        page = [{k: v for k, v in t.items() if k != "inputSchema"} for t in page]
    h._ok("Found %d tool(s)." % len(items), {"tools": page, "total": len(items),
                                              "nextOffset": (offset + len(page)
                                                             if offset + len(page) < len(items)
                                                             else None)})


def t_workspace_list(h, state, args):
    h._ok("Listed workspaces.", [{"name": WS_NAME, "path": str(state.ws), "exists": True,
                                  "isActive": True, "isDefault": True}])


def t_execute_once(h, state, args):
    op_id = _require(args, "operationId", h)
    tool = _require(args, "tool", h)
    if op_id is None or tool is None:
        return
    if op_id in state.op_store:
        stored = json.loads(json.dumps(state.op_store[op_id]))
        stored.setdefault("data", {})["replayed"] = True
        stored["summary"] = "Replayed operation %s." % op_id
        h._send(200, stored)
        return
    inner = args.get("arguments") or {}
    if tool == "mock_mutations":
        state.mutations += 1
        envelope = {"success": True, "summary": "mutated",
                    "data": {"count": state.mutations, "operationId": op_id}}
    else:
        handler = TOOLS.get(tool)
        if handler is None:
            h._error(404, "unknown_tool", "Unknown tool '%s'." % tool)
            return
        # only mock_mutations supported inside execute_once for these tests
        h._error(422, "invalid_arguments", "execute_once target not supported in mock.")
        return
    state.op_store[op_id] = envelope
    h._send(200, envelope)


def t_mock_mutations(h, state, args):
    state.mutations += 1
    h._ok("mutated", {"count": state.mutations})


def t_job_start(h, state, args):
    tool = _require(args, "tool", h)
    if tool is None:
        return
    state.job_seq += 1
    job_id = "job_20260101_%06d" % state.job_seq
    if tool == "slow_tool":
        outcome = "never"
    elif tool == "fail_tool":
        outcome = "failed"
    else:
        outcome = "succeeded"
    state.jobs[job_id] = {"tool": tool, "arguments": args.get("arguments") or {},
                          "status": "running", "outcome": outcome, "polls": 0,
                          "events": [{"eventId": 1, "kind": "started",
                                      "message": "job started"}], "result": None}
    h._ok("Job queued.", {"jobId": job_id, "sessionId": "mock-session", "tool": tool,
                          "status": "running", "createdAtUtc": "2026-01-01T00:00:00Z",
                          "note": "queued"})


def t_job_status(h, state, args):
    job_id = _require(args, "jobId", h)
    if job_id is None:
        return
    job = state.jobs.get(job_id)
    if job is None:
        h._error(404, "not_found", "Job '%s' not found." % job_id)
        return
    data = {"jobId": job_id, "sessionId": "mock-session", "workspace": str(state.ws),
            "tool": job["tool"], "isIdempotent": False,
            "createdAtUtc": "2026-01-01T00:00:00Z",
            "status": job["status"], "errorMessage": None, "logExecId": "exec_%s" % job_id}
    if args.get("includeResult", True) and job["status"] in TERMINAL:
        data["result"] = job["result"]
    h._ok("Job status.", data)


def t_job_cancel(h, state, args):
    job_id = _require(args, "jobId", h)
    if job_id is None:
        return
    job = state.jobs.get(job_id)
    if job is None:
        h._error(404, "not_found", "Job '%s' not found." % job_id)
        return
    if job["status"] not in TERMINAL:
        job["status"] = "cancelled"
        job["result"] = None
    h._ok("Cancel signaled.", {"jobId": job_id, "cancelSignaled": True,
                               "status": job["status"]})


def t_job_list(h, state, args):
    jobs = [{"jobId": jid, "status": job["status"], "tool": job["tool"],
             "sessionId": "mock-session"}
            for jid, job in state.jobs.items()]
    status_filter = args.get("status")
    if status_filter:
        jobs = [j for j in jobs if j["status"] == status_filter]
    limit = max(1, min(int(args.get("limit") or 25), 100))
    offset = max(0, int(args.get("offset") or 0))
    page = jobs[offset:offset + limit]
    h._ok("Listed %d job(s)." % len(page), {"jobs": page, "total": len(jobs)})


def t_read_log(h, state, args):
    exec_id = _require(args, "execId", h)
    if exec_id is None:
        return
    lines = ["line one", "line two", "error: boom"]
    contains = args.get("contains")
    if contains:
        lines = [l for l in lines if contains.lower() in l.lower()]
    start = max(1, int(args.get("startLine") or 1))
    max_lines = max(1, min(int(args.get("maxLines") or 120), 500))
    page = lines[start - 1:start - 1 + max_lines]
    h._ok("Read log.", {"execId": exec_id, "startLine": start,
                        "endLine": start - 1 + len(page), "totalLines": len(lines),
                        "returnedLines": len(page), "lines": page})


def t_board_sync(h, state, args):
    for key in ("roomId", "agentId", "credential"):
        if not args.get(key):
            h._bad_args("%s is required." % key)
            return
    data = {"events": [], "next": 0}
    if args.get("includeSnapshot"):
        data["snapshot"] = {"tasks": [], "pins": [], "members": [], "acknowledgments": []}
    h._ok("Board synced.", data)


def t_slow(h, state, args):
    time.sleep(3)
    h._ok("finally", {"slept": True})


def t_fail(h, state, args):
    h._error(422, "execution_error", "command failed")


def t_bad_request(h, state, args):
    h._error(400, "invalid_arguments", "malformed request")


def t_workspace_violation(h, state, args):
    h._error(403, "workspace_violation", "Path is outside the authorized workspace roots.")


def t_artifact_read(h, state, args):
    h._artifact_read(args)


def t_artifact_upload(h, state, args):
    action = args.get("action")
    upload_id = str(args.get("uploadId") or "").lower()
    rel = args.get("path")
    if not re.fullmatch(r"[0-9a-f]{32}", upload_id):
        h._error(400, "invalid_arguments", "uploadId must be a 32-character hexadecimal UUID.")
        return
    if not rel:
        h._bad_args("path is required.")
        return
    if action == "begin":
        size = int(args.get("sizeBytes") or -1)
        sha = args.get("sha256")
        if size < 0 or not sha:
            h._bad_args("sizeBytes and sha256 are required.")
            return
        target = state.ws / rel
        allow_overwrite = False
        if target.exists():
            expected = args.get("expectedSha256")
            current = _sha(target.read_bytes())
            if not expected:
                h._error(409, "already_exists", "Destination exists; pass expectedSha256 to overwrite.")
                return
            if expected != current:
                h._error(409, "stale_file", "Destination changed since it was read.")
                return
            allow_overwrite = True
        existing = state.uploads.get(upload_id)
        if existing is not None and (existing["path"] != rel or existing["size"] != size
                                     or existing["sha256"] != sha):
            h._error(404, "not_found", "Transfer is not available to this identity and destination.")
            return
        if existing is None:
            drop_at = 1024 if Path(rel).name.startswith("drop") else None
            state.uploads[upload_id] = {"uploadId": upload_id, "path": rel, "size": size,
                                        "sha256": sha, "staged": bytearray(),
                                        "drop_at": drop_at, "dropped": False,
                                        "allow_overwrite": allow_overwrite}
        h._ok("Transfer staged.", manifest_receipt(state.uploads[upload_id]))
        return
    manifest = state.uploads.get(upload_id)
    if manifest is None or manifest["path"] != rel:
        h._error(404, "not_found", "Transfer is not available to this identity and destination.")
        return
    if action == "status":
        h._ok("Transfer status.", manifest_receipt(manifest))
        return
    if action == "finish":
        staged = manifest["staged"]
        if len(staged) < manifest["size"]:
            h._error(422, "transfer_incomplete", "Upload incomplete.",
                    data={"nextOffset": len(staged)})
            return
        if _sha(bytes(staged)) != manifest["sha256"]:
            h._error(422, "artifact_checksum_mismatch", "Staged bytes do not match declared sha256.")
            return
        target = state.ws / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(bytes(staged))
        del state.uploads[upload_id]
        h._ok("Transfer complete.", {"uploadId": upload_id, "path": rel,
                                     "sizeBytes": len(staged),
                                     "sha256": manifest["sha256"], "complete": True,
                                     "editId": "ed_" + upload_id[:8], "maxChunkBytes": 1024})
        return
    if action == "abort":
        del state.uploads[upload_id]
        h._ok("Transfer aborted.", {"uploadId": upload_id, "aborted": True})
        return
    h._bad_args("Unknown action: %s" % action)


TOOLS = {
    "read_file": t_read_file,
    "filename_search": t_filename_search,
    "tool_discover": t_tool_discover,
    "workspace_list": t_workspace_list,
    "execute_once": t_execute_once,
    "mock_mutations": t_mock_mutations,
    "job_start": t_job_start,
    "job_events": lambda h, s, a: h._job_events(a),
    "job_status": t_job_status,
    "job_cancel": t_job_cancel,
    "job_list": t_job_list,
    "read_log": t_read_log,
    "board_sync": t_board_sync,
    "artifact_read": t_artifact_read,
    "artifact_upload": t_artifact_upload,
    "slow_tool": t_slow,
    "fail_tool": t_fail,
    "bad_request_tool": t_bad_request,
    "workspace_violation_tool": t_workspace_violation,
}


class MockServer:
    def __init__(self, ws_dir, style="gateway"):
        self.state = MockState(ws_dir, style=style)
        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), make_handler(self.state))
        self.thread = threading.Thread(target=self.httpd.serve_forever, daemon=True)
        self.thread.start()

    @property
    def url(self):
        host, port = self.httpd.server_address[:2]
        return "http://%s:%d" % (host, port)

    def stop(self):
        self.httpd.shutdown()
        self.httpd.server_close()


# --------------------------------------------------------------------------- test suite


class RamcaCliE2ETests(unittest.TestCase):
    maxDiff = None

    @classmethod
    def setUpClass(cls):
        cls.tmp = Path(tempfile.mkdtemp(prefix="ramca-cli-"))
        cls.ws = cls.tmp / "ws"
        cls.ws.mkdir()
        (cls.ws / "README.md").write_text("# Fixture\nhello ramca\n", encoding="utf-8")
        (cls.ws / "src" / "deep").mkdir(parents=True)
        (cls.ws / "src" / "deep" / "file.cs").write_text("class C {}\n", encoding="utf-8")
        cls.binary = bytes(((i * 7 + 3) % 256) for i in range(2500))
        (cls.ws / "binary.bin").write_bytes(cls.binary)
        cls.server = MockServer(cls.ws, style="gateway")
        cls.local_server = MockServer(cls.tmp / "ws2", style="local")
        (cls.tmp / "ws2").mkdir(exist_ok=True)
        cls.config = cls.tmp / "config.json"
        cls.empty_config = cls.tmp / "empty.json"
        cls.empty_config.write_text("{}", encoding="utf-8")

    # -------------------------------------------------------------- helpers
    def run_cli(self, *args, server=None, key=KEY, config=None, extra_env=None, stdin=None,
                timeout=40, use_env_endpoint=True):
        server = server or self.server
        env = {k: v for k, v in os.environ.items() if not k.startswith("RAMCA_")}
        env["RAMCA_CONFIG"] = str(config or self.config)
        if use_env_endpoint:
            env["RAMCA_BASE_URL"] = server.url
        if key is not None:
            env["RAMCA_KEY"] = key
        env["RAMCA_RETRIES"] = "2"
        env["PYTHONIOENCODING"] = "utf-8"
        if extra_env:
            env.update(extra_env)
        proc = subprocess.run([sys.executable, str(SCRIPT)] + list(args),
                              capture_output=True, text=True, env=env, input=stdin,
                              timeout=timeout)
        # standing rule: the access key never appears in any output
        if key:
            self.assertNotIn(key, proc.stdout + proc.stderr,
                             "key leaked in output of: %s" % (args,))
        return proc

    def ok(self, proc, *args):
        self.assertEqual(proc.returncode, 0,
                         "exit %d for %s\nstdout: %s\nstderr: %s"
                         % (proc.returncode, args, proc.stdout, proc.stderr))
        return proc

    # -------------------------------------------------------------- tests
    def test_01_bootstrap_route_serves_repo_script(self):
        req = urllib.request.Request(self.server.url + "/api/v1/client/ramca.py",
                                     headers={"Authorization": "Bearer " + KEY})
        with urllib.request.urlopen(req, timeout=10) as resp:
            body = resp.read()
            sha = resp.headers.get("X-RAMCA-Client-Sha256")
        self.assertEqual(body, SCRIPT.read_bytes())
        self.assertEqual(sha, hashlib.sha256(body).hexdigest())
        self.assertTrue(body.startswith(b"#!/usr/bin/env python3"))
        # anonymous fetch is rejected
        try:
            urllib.request.urlopen(self.server.url + "/api/v1/client/ramca.py", timeout=10)
            self.fail("anonymous fetch should be 401")
        except urllib.error.HTTPError as exc:
            self.assertEqual(exc.code, 401)

    def test_02_configure_then_info_from_config_only(self):
        cfg = self.tmp / "cfg2.json"
        proc = self.ok(self.run_cli("configure", "--endpoint", self.server.url,
                                    key=KEY, config=cfg))
        self.assertIn("set(", proc.stdout)
        self.assertNotIn(KEY, proc.stdout)
        if os.name != "nt":  # POSIX permission bits are not meaningful on Windows
            mode = stat.S_IMODE(cfg.stat().st_mode)
            self.assertEqual(mode, 0o600, "config must be private (got %o)" % mode)
        # now endpoint+key come from the config file alone
        proc = self.ok(self.run_cli("info", key=None, config=cfg, use_env_endpoint=False))
        info = json.loads(proc.stdout)
        self.assertEqual(info.get("sessionId"), "mock-session")

    def test_03_missing_key_exits_3(self):
        proc = self.run_cli("info", key=None, config=self.empty_config)
        self.assertEqual(proc.returncode, 3, proc.stderr)
        self.assertIn("no access key", proc.stderr)

    def test_04_wrong_key_exits_3(self):
        proc = self.run_cli("info", key="wrong-key")
        self.assertEqual(proc.returncode, 3, proc.stderr)
        self.assertIn("unauthorized", proc.stderr)

    def test_05_local_style_envelope_also_parses(self):
        proc = self.run_cli("info", server=self.local_server, key="wrong-key")
        self.assertEqual(proc.returncode, 3, proc.stderr)
        self.assertIn("unauthorized", proc.stderr)

    def test_06_tools_catalog_and_help(self):
        proc = self.ok(self.run_cli("tools"))
        self.assertIn("read_file", proc.stdout)
        self.assertNotIn("inputSchema", proc.stdout)  # compact default strips schemas
        proc = self.ok(self.run_cli("tools", "--full"))
        json.loads(proc.stdout)  # full mode is valid JSON
        proc = self.ok(self.run_cli("help", "read_file"))
        self.assertIn('"path"', proc.stdout)
        proc = self.run_cli("help", "no_such_tool")
        self.assertEqual(proc.returncode, 4, proc.stderr)

    def test_07_call_json_modes(self):
        proc = self.ok(self.run_cli("call", "read_file", "path=README.md"))
        data = json.loads(proc.stdout)
        self.assertIn("hello ramca", data.get("content", ""))
        self.assertNotIn("success", data)  # default stdout is data only
        proc = self.ok(self.run_cli("call", "read_file", "path=README.md", "--json"))
        envelope = json.loads(proc.stdout)
        self.assertTrue(envelope.get("success"))
        self.assertIn("summary", envelope)

    def test_08_call_error_exit_codes(self):
        cases = [
            (("call", "read_file"), 4),            # gateway invalid_arguments -> 422 -> 4
            (("call", "read_file", "path=missing.txt"), 4),  # 404 -> 4
            (("call", "no_such_tool"), 4),         # unknown_tool -> 404 -> 4
            (("call", "bad_request_tool"), 2),     # 400 -> 2
            (("call", "workspace_violation_tool"), 4),  # 403 workspace_violation -> 4
            (("call", "fail_tool"), 4),            # 422 execution_error -> 4
        ]
        for args, want in cases:
            proc = self.run_cli(*args)
            self.assertEqual(proc.returncode, want,
                             "%s -> %d (want %d)\nstderr: %s" % (args, proc.returncode, want,
                                                                 proc.stderr))
        # local listener maps invalid_arguments to 400 -> exit 2
        proc = self.run_cli("call", "read_file", server=self.local_server)
        self.assertEqual(proc.returncode, 2, proc.stderr)

    def test_09_usage_errors_exit_2(self):
        for args in ((), ("job",), ("help",), ("read",), ("find", "--bogus-flag"),
                     ("call",), ("run",)):
            proc = self.run_cli(*args)
            self.assertEqual(proc.returncode, 2,
                             "%s -> %d\nstderr: %s" % (args, proc.returncode, proc.stderr))

    def test_10_read_and_find_sugar(self):
        proc = self.ok(self.run_cli("read", "README.md"))
        self.assertEqual(proc.stdout, "# Fixture\nhello ramca\n")
        self.assertIn("sha256=", proc.stderr)
        proc = self.run_cli("read", "missing.txt")
        self.assertEqual(proc.returncode, 4, proc.stderr)
        proc = self.ok(self.run_cli("find", "*.cs"))
        self.assertIn("src/deep/file.cs", proc.stdout)
        self.assertNotIn("\n\n", proc.stdout)
        proc = self.ok(self.run_cli("find", "README"))
        self.assertIn("README.md", proc.stdout)

    def test_11_positional_shorthand_via_schema(self):
        proc = self.ok(self.run_cli("read_file", "README.md"))  # schema-mapped positional
        self.assertIn("hello ramca", proc.stdout)
        proc = self.run_cli("read_file", "a", "b", "c")  # too many positionals
        self.assertEqual(proc.returncode, 2, proc.stderr)

    def test_12_get_put_roundtrip_raw_bytes(self):
        proc = self.ok(self.run_cli("put", str(self.ws / "binary.bin"), "copy1.bin"))
        receipt = json.loads(proc.stdout)
        self.assertEqual(receipt["sha256"], hashlib.sha256(self.binary).hexdigest())
        self.assertNotIn("dataBase64", proc.stdout)
        out = self.tmp / "out" / "copy1.bin"
        proc = self.ok(self.run_cli("get", "copy1.bin", str(out)))
        self.assertEqual(out.read_bytes(), self.binary)
        self.assertNotIn("dataBase64", proc.stdout)
        # second get without --force refuses to clobber
        proc = self.run_cli("get", "copy1.bin", str(out))
        self.assertEqual(proc.returncode, 2, proc.stderr)
        proc = self.ok(self.run_cli("get", "copy1.bin", str(out), "--force"))
        self.assertEqual(out.read_bytes(), self.binary)

    def test_13_put_resumes_after_dropped_chunk(self):
        proc = self.ok(self.run_cli("put", str(self.ws / "binary.bin"), "drop.bin"))
        receipt = json.loads(proc.stdout)
        self.assertTrue(receipt["complete"])
        self.assertIn("resume at byte", proc.stderr)
        self.assertEqual((self.ws / "drop.bin").read_bytes(), self.binary)

    def test_14_put_force_uses_exact_preimage(self):
        dest = self.ws / "existing.bin"
        dest.write_bytes(b"old content")
        proc = self.run_cli("put", str(self.ws / "binary.bin"), "existing.bin")
        self.assertEqual(proc.returncode, 4, proc.stderr)  # already_exists -> 409 -> 4
        proc = self.ok(self.run_cli("put", str(self.ws / "binary.bin"), "existing.bin", "--force"))
        self.assertEqual(dest.read_bytes(), self.binary)
        # --operation-id must be stripped from raw uploads (gateway rejects it)
        proc = self.ok(self.run_cli("put", str(self.ws / "binary.bin"), "existing2.bin",
                                    "--force", "--operation-id", "op-raw-test"))
        self.assertFalse(self.server.state.raw_upload_saw_operation_id)

    def test_15_run_job_success(self):
        proc = self.ok(self.run_cli("run", "read_file", "path=README.md"))
        data = json.loads(proc.stdout)
        self.assertEqual(data.get("value"), 42)
        self.assertIn("job job_", proc.stderr)

    def test_16_run_job_failure_exits_4(self):
        proc = self.run_cli("run", "fail_tool")
        self.assertEqual(proc.returncode, 4, proc.stderr)
        self.assertIn("job exploded", proc.stderr)

    def test_17_run_job_wait_timeout_exits_6(self):
        proc = self.run_cli("run", "slow_tool", "--wait-timeout", "1")
        self.assertEqual(proc.returncode, 6, proc.stderr)
        self.assertIn("still running", proc.stderr)

    def test_18_job_status_list_wait_cancel(self):
        proc = self.ok(self.run_cli("call", "job_start", "tool=slow_tool",
                                    "arguments={}", "--json"))
        job_id = json.loads(proc.stdout)["data"]["jobId"]
        proc = self.ok(self.run_cli("job", "status", job_id))
        self.assertIn(job_id, proc.stdout)
        proc = self.ok(self.run_cli("job", "list"))
        self.assertIn(job_id, proc.stdout)
        proc = self.ok(self.run_cli("job", "cancel", job_id))
        self.assertIn("cancelled", proc.stdout)
        proc = self.run_cli("job", "wait", job_id)
        self.assertEqual(proc.returncode, 4, proc.stderr)  # cancelled is terminal, not success
        proc = self.run_cli("job", "status", "job_does_not_exist")
        self.assertEqual(proc.returncode, 4, proc.stderr)

    def test_19_execute_once_replays(self):
        args = ("call", "execute_once", "operationId=op-e2e-1", "tool=mock_mutations",
                "arguments={}")
        proc = self.ok(self.run_cli(*args))
        first = json.loads(proc.stdout)
        self.assertEqual(first["count"], 1)
        proc = self.ok(self.run_cli(*args))
        second = json.loads(proc.stdout)
        self.assertEqual(second["count"], 1)  # replayed, not re-executed
        self.assertTrue(second.get("replayed"))
        self.assertEqual(self.server.state.mutations, 1)
        # the execute-once header is forwarded on JSON invokes
        proc = self.ok(self.run_cli("call", "mock_mutations", "--operation-id", "op-hdr"))
        self.assertIn("op-hdr", self.server.state.last_operation_ids)

    def test_20_retries_on_429_then_succeeds(self):
        self.server.state.rate_limit_next_info = True
        before = self.server.state.info_hits
        proc = self.ok(self.run_cli("info"))
        self.assertEqual(json.loads(proc.stdout).get("sessionId"), "mock-session")
        self.assertGreaterEqual(self.server.state.info_hits, before + 2)

    def test_21_network_failure_exits_5(self):
        proc = self.run_cli("info", extra_env={"RAMCA_BASE_URL": "http://127.0.0.1:9",
                                               "RAMCA_RETRIES": "1"})
        self.assertEqual(proc.returncode, 5, proc.stderr)
        self.assertIn("network", proc.stderr)

    def test_22_timeout_exits_6(self):
        proc = self.run_cli("call", "slow_tool", "--timeout", "1")
        self.assertEqual(proc.returncode, 6, proc.stderr)
        self.assertIn("timed out", proc.stderr)

    def test_23_notify_header_forwarded(self):
        self.server.state.last_notifications.clear()
        self.ok(self.run_cli("call", "read_file", "path=README.md", "--notify"))
        self.assertIn("read_file", self.server.state.last_notifications)
        self.server.state.last_notifications.clear()
        self.ok(self.run_cli("call", "read_file", "path=README.md"))
        self.assertNotIn("read_file", self.server.state.last_notifications)

    def test_24_logs_and_workspaces_sugar(self):
        proc = self.ok(self.run_cli("logs", "exec-123"))
        self.assertIn("error: boom", proc.stdout)
        self.assertIn("returned 3", proc.stderr)
        proc = self.ok(self.run_cli("workspaces"))
        self.assertIn(WS_NAME, proc.stdout)

    def test_25_board_requires_credentials_then_works(self):
        proc = self.run_cli("board", "--snapshot")
        self.assertEqual(proc.returncode, 2, proc.stderr)
        self.assertIn("agent_join", proc.stderr)
        proc = self.ok(self.run_cli("board", "--snapshot", "--room", "room1",
                                    "--agent", "agent1", "--credential", "cred1"))
        self.assertIn("snapshot", proc.stdout)

    def test_26_version_is_offline(self):
        proc = self.ok(self.run_cli("version", extra_env={"RAMCA_BASE_URL": "http://127.0.0.1:9"}))
        self.assertIn("ramca.py", proc.stdout)

    @classmethod
    def tearDownClass(cls):
        # the CLI must never send an Origin header (gateway rejects browser origins)
        assert not cls.server.state.origin_seen, "CLI sent an Origin header"
        cls.server.stop()
        cls.local_server.stop()
        shutil.rmtree(cls.tmp, ignore_errors=True)


if __name__ == "__main__":
    if not SCRIPT.is_file():
        print("missing %s" % SCRIPT, file=sys.stderr)
        sys.exit(1)
    unittest.main(verbosity=2)
