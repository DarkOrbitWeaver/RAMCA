#!/usr/bin/env python3
"""ramca.py - RAMCA portable client (single file, Python 3.8+ stdlib only).

Mirrors the local RAMCA CLI (Cli/CliClient.cs): same subcommand style, same exit
codes (0 ok, 2 usage, 3 auth, 4 tool error, 5 network, 6 timeout), compact output
by default and the raw server envelope with --json. Binary transfer moves raw
bytes over the wire; Base64 never passes through your context.

Configure once (the invitation's bootstrap one-liner does this for you):

    curl -fsS -H "Authorization: Bearer $KEY" "$ENDPOINT/api/v1/client/ramca.py" -o ramca.py
    RAMCA_KEY="$KEY" python3 ramca.py configure --endpoint "$ENDPOINT"

Then, from the workspace directory:

    python3 ramca.py info                       endpoint + session summary
    python3 ramca.py tools                      compact tool catalog
    python3 ramca.py help read_file             one tool's schema
    python3 ramca.py read_file path=src/a.cs    any tool, key=value arguments
    python3 ramca.py read AGENTS.md             read_file sugar (file on stdout)
    python3 ramca.py find '*.cs'                filename_search sugar (paths on stdout)
    python3 ramca.py run dotnet_test ...        job_start + poll to terminal
    python3 ramca.py job list|status|wait|cancel <jobId>
    python3 ramca.py logs <execId>              bounded execution-log read
    python3 ramca.py get dist/app.zip           raw download (no Base64 in context)
    python3 ramca.py put local.bin remote.bin   raw upload, chunked, resumable
    python3 ramca.py workspaces                 authorized workspace aliases

Configuration resolution (highest wins): --flags > environment > config file.
Config file: ~/.ramca/config.json (mode 0600), override path with RAMCA_CONFIG.
Environment: RAMCA_BASE_URL, RAMCA_KEY (or RAMCA_ACCESS_KEY), RAMCA_WORKSPACE,
RAMCA_CANDIDATE, RAMCA_RETRIES (default 4).

Output contract: stdout carries only machine-readable results (compact JSON by
default, the raw server envelope with --json, file content for `read`, one path
per line for `find`). Summaries, warnings, job events and errors go to stderr.
The access key is never printed.
"""

import hashlib
import json
import os
import re
import socket
import ssl
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

VERSION = "1.0.0"
EXIT_OK, EXIT_USAGE, EXIT_AUTH, EXIT_TOOL, EXIT_NETWORK, EXIT_TIMEOUT = 0, 2, 3, 4, 5, 6
RETRY_STATUSES = (429, 502, 503, 504)
RAW_LIMIT = 1024 * 1024          # server hard cap per raw chunk / body slice
DEFAULT_TIMEOUT = 60.0           # seconds per HTTP request
DEFAULT_WAIT = 3600.0            # seconds a `run` / `job wait` may poll
MAX_RESUME_HOPS = 64

USAGE = """usage: ramca.py <command> [options]

  configure [--endpoint URL] [--key-stdin] [--workspace W] [--candidate C]
                                 save endpoint/key/workspace to the config file
  info | status                 server/session summary (GET /api/v1/info)
  tools [--full]                compact tool catalog; --full prints schemas
  help <tool> | schema <tool>   print one tool's description + input schema
  call <tool> [k=v ...] [--arg k=v] [--json-args JSON] [--async] [--notify]
                                 invoke a tool (any bare word = tool shorthand)
  read <path> [--max N] [--numbers]     read_file sugar: file content on stdout
  find <pattern> [--dir D] [--max N]    filename_search sugar: paths on stdout
  get <remote> [local] [--force]        raw binary download (chunked, verified)
  put <local> [remote] [--force] [--replace-sha256 H] [--upload-id ID]
                                 raw binary upload (chunked, resumable)
  run <tool> [k=v ...] [--wait-timeout S]   job_start + poll until terminal
  job list [--status S] [--limit N] [--offset N]
  job status <jobId> | job wait <jobId> [--wait-timeout S] | job cancel <jobId>
  logs <execId> [--start N] [--lines N] [--contains S]
  board [--snapshot] [--after N] [--room R] [--agent A] [--credential C]
                                 board_sync (collaborative rooms)
  workspaces                    authorized workspace aliases
  version                       client version (offline)

global options (anywhere):
  --endpoint URL  --key K  --key-env NAME  --config PATH  --workspace W
  --candidate C   --timeout S (per request, default 60)  --json  --notify
  --operation-id ID (execute-once header)  --insecure-tls  --key-stdin  -h

exit codes: 0 ok, 2 usage, 3 auth, 4 tool error, 5 network, 6 timeout
stdout = machine-readable result only; summaries/errors -> stderr; key never printed.
"""

# --------------------------------------------------------------------------- errors


class CliError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code
        self.message = message


class TransportError(Exception):
    """kind is 'network' or 'timeout'."""

    def __init__(self, kind, cause):
        super().__init__(str(cause))
        self.kind = kind
        self.cause = cause


def usage(message):
    raise CliError(EXIT_USAGE, message)


def eprint(*args):
    print(*args, file=sys.stderr)


def compact(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(",", ":"))


# --------------------------------------------------------------------------- config


def config_path():
    env = os.environ.get("RAMCA_CONFIG")
    if env:
        return Path(env).expanduser()
    return Path.home() / ".ramca" / "config.json"


def load_config():
    try:
        with open(config_path(), "r", encoding="utf-8") as fh:
            data = json.load(fh)
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def save_config(cfg):
    path = config_path()
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        try:
            os.chmod(path.parent, 0o700)
        except OSError:
            pass
        tmp = path.with_name(path.name + ".tmp")
        fd = os.open(str(tmp), os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            json.dump(cfg, fh, ensure_ascii=False, indent=2)
            fh.write("\n")
        os.replace(str(tmp), str(path))
        try:
            os.chmod(path, 0o600)
        except OSError:
            pass
    except OSError as exc:
        raise CliError(EXIT_TOOL, "cannot write config %s: %s" % (path, exc))


def normalize_endpoint(url):
    url = (url or "").strip().rstrip("/")
    parts = urllib.parse.urlsplit(url)
    if parts.scheme not in ("http", "https") or not parts.netloc:
        usage("endpoint must be an absolute http(s) URL, got: %r" % url)
    if parts.scheme == "http" and parts.hostname not in ("localhost", "127.0.0.1", "::1"):
        usage("plain http is only allowed for localhost; use an https endpoint")
    return url


def resolve_endpoint(opts, cfg):
    for candidate in (opts.get("--endpoint"), os.environ.get("RAMCA_BASE_URL"), cfg.get("endpoint")):
        if candidate:
            return normalize_endpoint(candidate)
    usage("no endpoint configured (ramca.py configure --endpoint URL, or RAMCA_BASE_URL)")


def resolve_key(opts, cfg):
    if opts.get("--key") is not None:
        return opts["--key"]
    value = os.environ.get(opts.get("--key-env") or "RAMCA_KEY")
    if value:
        return value
    value = os.environ.get("RAMCA_ACCESS_KEY")
    if value:
        return value
    return cfg.get("key") or ""


def resolve_workspace(opts, cfg):
    return opts.get("--workspace") or os.environ.get("RAMCA_WORKSPACE") or cfg.get("workspace") or ""


def resolve_candidate(opts, cfg):
    return opts.get("--candidate") or os.environ.get("RAMCA_CANDIDATE") or cfg.get("candidate") or ""


# --------------------------------------------------------------------------- HTTP


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def _is_timeout(exc):
    if isinstance(exc, (socket.timeout, TimeoutError)):
        return True
    reason = getattr(exc, "reason", None)
    if isinstance(reason, (socket.timeout, TimeoutError)):
        return True
    return "timed out" in str(exc).lower()


def _is_refused(exc):
    if isinstance(exc, ConnectionRefusedError):
        return True
    reason = getattr(exc, "reason", None)
    if isinstance(reason, ConnectionRefusedError):
        return True
    return "refused" in str(exc).lower()


def _retry_delay(headers, attempt):
    value = headers.get("Retry-After") or headers.get("retry-after")
    if value:
        try:
            return min(60.0, max(0.0, float(value)))
        except ValueError:
            pass
    return min(2.0, 0.5 * (2 ** attempt))


class Client:
    def __init__(self, endpoint, key, workspace="", candidate="", timeout=DEFAULT_TIMEOUT,
                 insecure=False, notify=False, operation_id="", retries=4):
        self.endpoint = endpoint
        self.key = key
        self.workspace = workspace
        self.candidate = candidate
        self.timeout = timeout
        self.notify = notify
        self.operation_id = operation_id
        self.retries = max(1, retries)
        handlers = [_NoRedirect()]
        if insecure:
            handlers.append(urllib.request.HTTPSHandler(context=ssl._create_unverified_context()))
        self._opener = urllib.request.build_opener(*handlers)

    def request(self, method, path, *, body=None, json_body=None, query=None, headers=None,
                timeout=None, accept=None, retry_network=True, raw=False):
        """Returns (status, body_bytes, headers_dict) for any HTTP status.
        Network/timeouts raise TransportError; retry policy is applied in place.
        `raw=True` strips the execute-once header (raw upload bodies must not carry it)."""
        url = self.endpoint + path
        if query:
            url += ("&" if "?" in path else "?") + urllib.parse.urlencode(query)
        merged = {"User-Agent": "ramca.py/%s" % VERSION, "Accept": accept or "application/json"}
        if self.key:
            merged["Authorization"] = "Bearer " + self.key
        if self.workspace:
            merged["X-RAMCA-Workspace"] = self.workspace
        if self.candidate:
            merged["X-RAMCA-Candidate"] = self.candidate
        if self.operation_id and not raw:
            merged["X-RAMCA-Operation-Id"] = self.operation_id
        if self.notify:
            merged["X-RAMCA-Notifications"] = "1"
        if headers:
            merged.update(headers)
        data = body
        if json_body is not None:
            data = json.dumps(json_body, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
            merged["Content-Type"] = "application/json; charset=utf-8"
        req = urllib.request.Request(url, data=data, headers=merged, method=method)
        use_timeout = self.timeout if timeout is None else timeout
        attempts = self.retries
        for attempt in range(attempts):
            try:
                with self._opener.open(req, timeout=use_timeout) as resp:
                    return resp.getcode(), resp.read(), dict(resp.headers or {})
            except urllib.error.HTTPError as exc:
                err_body = exc.read() if hasattr(exc, "read") else b""
                err_headers = dict(exc.headers or {})
                if exc.code in RETRY_STATUSES and attempt < attempts - 1:
                    time.sleep(_retry_delay(err_headers, attempt))
                    continue
                return exc.code, err_body, err_headers
            except (urllib.error.URLError, ConnectionError, OSError) as exc:
                safe_retry = retry_network or method == "GET" or _is_refused(exc)
                if safe_retry and attempt < attempts - 1:
                    time.sleep(min(2.0, 0.5 * (2 ** attempt)))
                    continue
                raise TransportError("timeout" if _is_timeout(exc) else "network", exc)
        raise TransportError("network", RuntimeError("retries exhausted"))

    def get_json(self, path, query=None, timeout=None):
        status, body, _ = self.request("GET", path, query=query, timeout=timeout)
        return parse_envelope(status, body)

    def invoke(self, tool, args, async_=False, timeout=None):
        path = "/api/v1/tools/%s/invoke" % urllib.parse.quote(tool, safe="")
        query = {"async": "true"} if async_ else None
        # No network-level retry for JSON invokes: a timed-out POST may already have run.
        status, body, _ = self.request("POST", path, json_body=args, query=query,
                                       timeout=timeout, retry_network=False)
        return parse_envelope(status, body)

    def invoke_raw(self, tool, args, *, query=None, body=None, content_type=None,
                   accept=None, timeout=None):
        """Raw-chunk transport (offset-safe to retry): body bytes in, (status, bytes, headers) out."""
        path = "/api/v1/tools/%s/invoke" % urllib.parse.quote(tool, safe="")
        headers = {}
        if content_type:
            headers["Content-Type"] = content_type
        return self.request("POST", path, json_body=None if body is not None else args,
                            body=body, query=query, headers=headers, timeout=timeout,
                            accept=accept, retry_network=True, raw=True)


# --------------------------------------------------------------------------- envelopes


class Envelope:
    __slots__ = ("success", "code", "message", "summary", "data", "raw_text", "status", "notification")

    def __init__(self):
        self.success = False
        self.code = ""
        self.message = ""
        self.summary = None
        self.data = None
        self.raw_text = ""
        self.status = 0
        self.notification = None


def parse_envelope(status, body):
    """Understands both error shapes: gateway {success,errorCode,errorMessage}
    and local listener {ok:false,error:{code,message}}."""
    env = Envelope()
    env.status = status
    text = body.decode("utf-8", "replace") if isinstance(body, (bytes, bytearray)) else (body or "")
    env.raw_text = text
    obj = None
    if text.strip():
        try:
            obj = json.loads(text)
        except ValueError:
            obj = None
    if isinstance(obj, dict):
        err = obj.get("error") if isinstance(obj.get("error"), dict) else None
        env.code = obj.get("errorCode") or (err or {}).get("code") or ""
        env.message = obj.get("errorMessage") or (err or {}).get("message") or ""
        env.summary = obj.get("summary")
        env.data = obj.get("data")
        env.notification = obj.get("notification")
        if "success" in obj:
            env.success = bool(obj.get("success"))
        elif "ok" in obj:
            env.success = bool(obj.get("ok"))
        else:
            env.success = True
    else:
        env.success = True
        env.message = text.strip()[:800]
    if status < 200 or status >= 300:
        env.success = False
    if not env.code and status >= 300:
        env.code = "http_%d" % status
    if not env.message and status >= 300:
        env.message = "HTTP %d%s" % (status, (": " + text.strip()[:300]) if text.strip() and not isinstance(obj, dict) else "")
    return env


def body_object(env):
    """Top-level JSON object of a response (REST routes like /api/v1/info and
    /api/v1/tools return their payload without a data wrapper)."""
    try:
        obj = json.loads(env.raw_text)
    except ValueError:
        return None
    return obj if isinstance(obj, dict) else None


def exit_for(env):
    if env.status in (401, 403):
        return EXIT_TOOL if "workspace_violation" in env.raw_text else EXIT_AUTH
    if env.status == 408:
        return EXIT_TIMEOUT
    if env.status == 400:
        return EXIT_USAGE
    if env.status >= 300:
        return EXIT_TOOL
    if not env.success:
        return EXIT_TOOL
    return EXIT_OK


def fail(env):
    code = exit_for(env)
    detail = env.message or env.summary or "request failed"
    if env.code and env.code not in detail:
        detail = "%s: %s" % (env.code, detail)
    raise CliError(code, detail)


# --------------------------------------------------------------------------- output


def emit(env, opts, *, note=None):
    """Default: summary+notification -> stderr, data -> compact JSON on stdout.
    --json: the raw server envelope verbatim on stdout. Raises CliError on failure."""
    if env.notification is not None:
        eprint("notice: " + compact(env.notification))
    if not env.success:
        if opts.get("--json") and env.raw_text:
            sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
        fail(env)
    if opts.get("--json"):
        sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
        return
    if env.summary:
        eprint(env.summary)
    if note:
        eprint(note)
    if env.data is not None:
        if isinstance(env.data, str):
            sys.stdout.write(env.data)
            if env.data and not env.data.endswith("\n"):
                sys.stdout.write("\n")
        else:
            print(compact(env.data))


# --------------------------------------------------------------------------- argument parsing

GLOBAL_VALUE = {"--endpoint", "--key", "--key-env", "--config", "--workspace", "--candidate",
                "--timeout", "--operation-id"}
GLOBAL_BOOL = {"--json", "--notify", "--insecure-tls", "--key-stdin", "-h", "--help", "--version"}


def split_globals(argv):
    opts, rest = {}, []
    i = 0
    while i < len(argv):
        token = argv[i]
        head = token.split("=", 1)[0]
        if token.startswith("--") and head in GLOBAL_VALUE:
            if "=" in token:
                opts[head] = token.split("=", 1)[1]
                i += 1
            else:
                if i + 1 >= len(argv):
                    usage("%s requires a value" % head)
                opts[head] = argv[i + 1]
                i += 2
        elif token in GLOBAL_BOOL:
            opts[token] = True
            i += 1
        else:
            rest.append(token)
            i += 1
    return opts, rest


def take_flags(rest, value_flags=(), bool_flags=()):
    opts, positionals = {}, []
    i = 0
    while i < len(rest):
        token = rest[i]
        head = token.split("=", 1)[0]
        if token.startswith("--") and head in value_flags:
            if "=" in token:
                opts[head] = token.split("=", 1)[1]
                i += 1
            else:
                if i + 1 >= len(rest):
                    usage("%s requires a value" % head)
                opts[head] = rest[i + 1]
                i += 2
        elif token in bool_flags:
            opts[token] = True
            i += 1
        elif token.startswith("-") and token != "-":
            usage("unknown option: %s" % token)
        else:
            positionals.append(token)
            i += 1
    return opts, positionals


def coerce_value(raw):
    lowered = raw.lower()
    if lowered in ("true", "false"):
        return lowered == "true"
    if re.fullmatch(r"-?\d+", raw):
        return int(raw)
    if raw[:1] in "[{":
        try:
            return json.loads(raw)
        except ValueError:
            pass
    return raw


def parse_tool_args(value_pairs, positionals, tool, client):
    pairs = list(value_pairs)
    bare = []
    for token in positionals:
        if re.match(r"^[A-Za-z_][A-Za-z0-9_.]*=", token):
            pairs.append(token)
        else:
            bare.append(token)
    args = {}
    for pair in pairs:
        if "=" not in pair:
            usage("expected key=value argument, got: %r" % pair)
        key, raw = pair.split("=", 1)
        if not key:
            usage("empty argument name in %r" % pair)
        args[key] = coerce_value(raw)
    if bare:
        schema = fetch_schema(client, tool, cache_ok=True)
        required = [p for p in schema.get("required", []) if p != "workspace"]
        targets = [p for p in required if p not in args]
        if len(bare) > len(targets):
            usage("%s takes %s; extra: %s" % (
                tool, ", ".join(targets) or "no positional arguments",
                " ".join(bare[len(targets):])))
        missing = targets[len(bare):]
        if missing:
            usage("%s requires: %s (missing %s)" % (tool, ", ".join(targets), ", ".join(missing)))
        for name, value in zip(targets, bare):
            args[name] = coerce_value(value)
    return args


def schema_cache_path(tool):
    return config_path().parent / "schemas" / (re.sub(r"[^A-Za-z0-9_.-]", "_", tool) + ".json")


def discover_exact(client, tool, cache_ok=True):
    """Returns the tool_discover item for an exact tool name (with inputSchema)."""
    cache = schema_cache_path(tool)
    if cache_ok:
        try:
            with open(cache, "r", encoding="utf-8") as fh:
                cached = json.load(fh)
            if isinstance(cached, dict) and cached.get("_name") == tool:
                return cached
        except (OSError, ValueError):
            pass
    env = client.invoke("tool_discover", {"query": tool, "limit": 8, "schemas": True})
    if not env.success:
        fail(env)
    items = (env.data or {}).get("tools") or []
    exact = next((t for t in items if str(t.get("name", "")).lower() == tool.lower()), None)
    if exact is None or "inputSchema" not in exact:
        raise CliError(EXIT_TOOL, "unknown tool: %s" % tool)
    try:
        cache.parent.mkdir(parents=True, exist_ok=True)
        with open(cache, "w", encoding="utf-8") as fh:
            json.dump(dict(exact, _name=tool), fh)
    except OSError:
        pass
    return exact


def fetch_schema(client, tool, cache_ok=True):
    return discover_exact(client, tool, cache_ok=cache_ok).get("inputSchema") or {}


# --------------------------------------------------------------------------- job polling


def poll_job(client, opts, job_id, wait_seconds):
    after = 0
    deadline = time.monotonic() + wait_seconds
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise CliError(EXIT_TIMEOUT,
                           "timeout: job %s still running after %gs (resume: ramca.py job wait %s)"
                           % (job_id, wait_seconds, job_id))
        wait_ms = int(min(25000, max(1000, remaining * 1000)))
        http_timeout = max(client.timeout, wait_ms / 1000.0 + 30)
        env = client.invoke("job_events", {
            "jobId": job_id, "afterEventId": after, "waitMs": wait_ms,
            "waitForTerminal": True, "includeResult": True,
        }, timeout=http_timeout)
        if not env.success:
            fail(env)
        data = env.data or {}
        after = data.get("lastEventId", after) or after
        for event in data.get("events") or []:
            eprint(compact(event) if not isinstance(event, str) else event)
        if not data.get("terminal"):
            time.sleep(0.15)
            continue
        status = str(data.get("jobStatus") or data.get("status") or "")
        result = data.get("result")
        if isinstance(result, dict):
            res_env = Envelope()
            res_env.status = env.status
            res_env.raw_text = compact(result)
            res_env.success = bool(result.get("success", False))
            res_env.code = result.get("errorCode") or ""
            res_env.message = result.get("errorMessage") or ""
            res_env.summary = result.get("summary")
            res_env.data = result.get("data")
            if status == "timed_out":
                raise CliError(EXIT_TIMEOUT, "job %s timed out" % job_id)
            emit(res_env, opts)
            return EXIT_OK if res_env.success else EXIT_TOOL
        eprint("job %s: %s" % (job_id, status or "finished"))
        if status == "succeeded":
            return EXIT_OK
        if status == "timed_out":
            raise CliError(EXIT_TIMEOUT, "job %s timed out" % job_id)
        raise CliError(EXIT_TOOL, "job %s ended with status %s" % (job_id, status or "unknown"))


# --------------------------------------------------------------------------- commands


def cmd_configure(opts):
    cfg = load_config()
    endpoint = opts.get("--endpoint") or os.environ.get("RAMCA_BASE_URL") or cfg.get("endpoint")
    if endpoint:
        cfg["endpoint"] = normalize_endpoint(endpoint)
    if opts.get("--key-stdin"):
        line = sys.stdin.readline().strip()
        if not line:
            usage("--key-stdin: no key read from stdin")
        cfg["key"] = line
    elif opts.get("--key") is not None:
        cfg["key"] = opts["--key"]
    else:
        env_key = os.environ.get("RAMCA_KEY") or os.environ.get("RAMCA_ACCESS_KEY")
        if env_key:
            cfg["key"] = env_key
    for flag, name in (("--workspace", "workspace"), ("--candidate", "candidate"),
                       ("--agent-id", "agentId"), ("--credential", "credential"),
                       ("--room-id", "roomId")):
        if opts.get(flag) is not None:
            cfg[name] = opts[flag]
    if not cfg.get("endpoint"):
        usage("nothing to save: pass --endpoint URL (or RAMCA_BASE_URL)")
    key = cfg.get("key") or ""
    save_config(cfg)
    eprint("saved %s" % config_path())
    print(compact({
        "endpoint": cfg["endpoint"],
        "workspace": cfg.get("workspace") or None,
        "key": "set(%d chars)" % len(key) if key else "unset",
    }))
    return EXIT_OK


def cmd_info(client, opts):
    env = client.get_json("/api/v1/info")
    if not env.success:
        emit(env, opts)  # raises
    if opts.get("--json"):
        sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
        return EXIT_OK
    obj = body_object(env)
    print(compact(obj if obj is not None else {"raw": env.raw_text}))
    return EXIT_OK


def cmd_tools(client, opts, rest):
    local, positionals = take_flags(rest, bool_flags=("--full",))
    if positionals:
        usage("tools takes no positional arguments")
    full = bool(opts.get("--json") or local.get("--full"))
    env = client.get_json("/api/v1/tools", query={"profile": "full"} if full else None)
    if not env.success:
        emit(env, opts)  # raises
    if full:
        if opts.get("--json"):
            sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
        else:
            obj = body_object(env) or {}
            print(json.dumps(obj.get("tools", obj), ensure_ascii=False, indent=2))
        return EXIT_OK
    obj = body_object(env) or {}
    tools = obj.get("tools") or []
    for tool in tools:
        flags = []
        if tool.get("readOnly"):
            flags.append("ro")
        if tool.get("idempotent"):
            flags.append("idem")
        suffix = ("  [" + ",".join(flags) + "]") if flags else ""
        print("%s  %s  %s%s" % (tool.get("name", "?"), tool.get("category", ""),
                                tool.get("description", ""), suffix))
    eprint("%d tool(s); schema: ramca.py help <tool>  |  full list: --full or --json" % len(tools))
    return EXIT_OK


def cmd_help(client, opts, rest):
    _, positionals = take_flags(rest)
    if len(positionals) != 1:
        usage("help requires exactly one tool name")
    tool = positionals[0]
    item = discover_exact(client, tool, cache_ok=False)
    schema = item.get("inputSchema") or {}
    if opts.get("--json"):
        print(compact(item))
        return EXIT_OK
    flags = []
    if item.get("readOnly"):
        flags.append("read-only")
    if item.get("idempotent"):
        flags.append("idempotent")
    print("%s  [%s]%s" % (item.get("name", tool), item.get("category", ""),
                          ("  (" + ", ".join(flags) + ")") if flags else ""))
    print(item.get("description", ""))
    print("input schema:")
    print(json.dumps(schema, ensure_ascii=False, indent=2))
    return EXIT_OK


def _merged_json_args(pairs, positionals, tool, client, local):
    args = parse_tool_args(pairs, positionals, tool, client)
    raw_json = local.get("--json-args")
    if raw_json:
        try:
            parsed = json.loads(raw_json)
        except ValueError as exc:
            usage("--json-args must be a JSON object: %s" % exc)
        if not isinstance(parsed, dict):
            usage("--json-args must be a JSON object")
        args.update(parsed)
    return args


def cmd_call(client, opts, rest, tool=None):
    local, positionals = take_flags(rest, value_flags=("--arg", "--json-args"),
                                    bool_flags=("--async",))
    if tool is None:
        if not positionals:
            usage("call requires a tool name")
        tool, positionals = positionals[0], positionals[1:]
    pairs = [local["--arg"]] if local.get("--arg") else []
    args = _merged_json_args(pairs, positionals, tool, client, local)
    env = client.invoke(tool, args, async_=bool(local.get("--async")))
    if env.success and local.get("--async"):
        job_id = (env.data or {}).get("jobId")
        if job_id:
            eprint("job %s started; poll: ramca.py job wait %s" % (job_id, job_id))
    emit(env, opts)
    return EXIT_OK if env.success else exit_for(env)


def cmd_read(client, opts, rest):
    local, positionals = take_flags(rest, value_flags=("--max",), bool_flags=("--numbers",))
    if len(positionals) != 1:
        usage("read requires exactly one workspace-relative path")
    args = {"path": positionals[0]}
    if local.get("--max"):
        try:
            args["maxChars"] = int(local["--max"])
        except ValueError:
            usage("--max must be an integer (256..128000)")
    if local.get("--numbers"):
        args["includeLineNumbers"] = True
    env = client.invoke("read_file", args)
    if not env.success:
        emit(env, opts)  # raises
    if opts.get("--json"):
        emit(env, opts)
        return EXIT_OK
    data = env.data or {}
    content = data.get("content")
    if not isinstance(content, str):
        emit(env, opts)
        return EXIT_OK
    sys.stdout.write(content)
    if content and not content.endswith("\n"):
        sys.stdout.write("\n")
    meta = "%s: %s lines, %s bytes, sha256=%s" % (
        data.get("path", positionals[0]), data.get("totalLines", "?"),
        data.get("sizeBytes", "?"), str(data.get("sha256", "?"))[:16])
    if data.get("truncated"):
        meta += "  [truncated at %s chars; raise with --max]" % args.get("maxChars", 32000)
        eprint("warning: output truncated")
    eprint(meta)
    return EXIT_OK


def cmd_find(client, opts, rest):
    local, positionals = take_flags(rest, value_flags=("--dir", "--max"))
    if len(positionals) != 1:
        usage("find requires exactly one filename pattern (glob or substring)")
    args = {"pattern": positionals[0]}
    if local.get("--dir"):
        args["directory"] = local["--dir"]
    if local.get("--max"):
        try:
            args["maxResults"] = int(local["--max"])
        except ValueError:
            usage("--max must be an integer (1..500)")
    env = client.invoke("filename_search", args)
    if not env.success:
        emit(env, opts)  # raises
    if opts.get("--json"):
        emit(env, opts)
        return EXIT_OK
    data = env.data or {}
    matches = data.get("matches") or []
    for match in matches:
        print(match.get("path", "") if isinstance(match, dict) else str(match))
    count = data.get("count", len(matches))
    note = "%s match(es)" % count
    if data.get("truncated"):
        note += " (truncated; narrow with --dir or --max)"
    eprint(note)
    return EXIT_OK


def _artifact_info(client, remote):
    return client.invoke("artifact_read", {"path": remote, "action": "info"})


def cmd_get(client, opts, rest):
    local, positionals = take_flags(rest, bool_flags=("--force",))
    if not 1 <= len(positionals) <= 2:
        usage("get requires <remote> [local]")
    remote = positionals[0]
    target = Path(positionals[1]) if len(positionals) == 2 else Path(remote).name
    force = bool(local.get("--force"))
    if target.exists() and not force:
        raise CliError(EXIT_USAGE, "%s exists; choose another name or pass --force" % target)
    info = _artifact_info(client, remote)
    if not info.success:
        emit(info, opts)  # raises
    meta = info.data or {}
    size = int(meta.get("sizeBytes", 0))
    declared_sha = str(meta.get("sha256", ""))
    version = str(meta.get("version", ""))
    max_chunk = min(RAW_LIMIT, max(1, int(meta.get("maxChunkBytes", RAW_LIMIT) or RAW_LIMIT)))
    try:
        target.parent.mkdir(parents=True, exist_ok=True)
    except OSError as exc:
        raise CliError(EXIT_TOOL, "cannot create %s: %s" % (target.parent, exc))
    stage = target.with_name("%s.ramca-%s.part" % (target.name, uuid.uuid4().hex))
    digest = hashlib.sha256()
    offset = 0
    try:
        with open(stage, "wb") as fh:
            while offset < size:
                count = min(max_chunk, RAW_LIMIT, size - offset)
                status, chunk, headers = client.invoke_raw(
                    "artifact_read",
                    {"path": remote, "action": "chunk", "version": version,
                     "offset": offset, "count": count},
                    accept="application/octet-stream")
                if status < 200 or status >= 300:
                    env = parse_envelope(status, chunk)
                    if opts.get("--json"):
                        sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
                    fail(env)
                want_sha = _header(headers, "X-RAMCA-Chunk-Sha256")
                if want_sha and want_sha.lower() != hashlib.sha256(chunk).hexdigest():
                    raise CliError(EXIT_TOOL, "chunk checksum mismatch at offset %d" % offset)
                want_off = _header(headers, "X-RAMCA-Offset")
                if want_off is not None and int(want_off) != offset:
                    raise CliError(EXIT_TOOL, "unexpected chunk offset %s (wanted %d)" % (want_off, offset))
                want_size = _header(headers, "X-RAMCA-File-Size")
                if want_size is not None and int(want_size) != size:
                    raise CliError(EXIT_TOOL, "server reports file size %s, info said %d" % (want_size, size))
                fh.write(chunk)
                digest.update(chunk)
                offset += len(chunk)
            fh.flush()
            os.fsync(fh.fileno())
        local_sha = digest.hexdigest()
        if declared_sha and local_sha != declared_sha:
            raise CliError(EXIT_TOOL, "file sha256 mismatch: got %s want %s" % (local_sha, declared_sha))
        if target.exists() and not force:
            raise CliError(EXIT_USAGE, "%s appeared during transfer; refusing to overwrite" % target)
        os.replace(str(stage), str(target))
    except OSError as exc:
        raise CliError(EXIT_TOOL, "cannot write %s: %s" % (target, exc))
    finally:
        if stage.exists():
            try:
                stage.unlink()
            except OSError:
                pass
    receipt = {"path": remote, "local": str(target), "sizeBytes": size,
               "sha256": declared_sha or local_sha}
    if opts.get("--json"):
        print(compact({"success": True, "summary": "Downloaded %s." % remote, "data": receipt}))
    else:
        eprint("downloaded %s -> %s (%d bytes)" % (remote, target, size))
        print(compact(receipt))
    return EXIT_OK


def _header(headers, name):
    value = headers.get(name) or headers.get(name.lower())
    return value


def _upload_next_offset(client, upload_id, remote):
    """Learn the authoritative staged offset via the status action."""
    status, body, _ = client.invoke_raw(
        "artifact_upload", {"action": "status", "uploadId": upload_id, "path": remote})
    env = parse_envelope(status, body)
    if env.success and isinstance(env.data, dict) and env.data.get("nextOffset") is not None:
        return int(env.data["nextOffset"])
    return None


def cmd_put(client, opts, rest):
    local, positionals = take_flags(rest, value_flags=("--replace-sha256", "--upload-id", "--chunk"),
                                    bool_flags=("--force",))
    if not 1 <= len(positionals) <= 2:
        usage("put requires <local> [remote]")
    source = Path(positionals[0])
    if not source.is_file():
        raise CliError(EXIT_USAGE, "local file not found: %s" % source)
    remote = positionals[1] if len(positionals) == 2 else source.name
    force = bool(local.get("--force"))
    expected = local.get("--replace-sha256") or ""
    if force and not expected:
        probe = _artifact_info(client, remote)
        if probe.success:
            expected = str((probe.data or {}).get("sha256", ""))
    size = source.stat().st_size
    digest = hashlib.sha256()
    try:
        with open(source, "rb") as fh:
            for block in iter(lambda: fh.read(1024 * 1024), b""):
                digest.update(block)
    except OSError as exc:
        raise CliError(EXIT_TOOL, "cannot read %s: %s" % (source, exc))
    source_sha = digest.hexdigest()
    begin = {"action": "begin", "path": remote, "sizeBytes": size, "sha256": source_sha}
    if expected:
        begin["expectedSha256"] = expected
    upload_id = (local.get("--upload-id") or uuid.uuid4().hex).lower()
    status, body, _ = client.invoke_raw("artifact_upload", dict(begin, uploadId=upload_id))
    env = parse_envelope(status, body)
    if not env.success:
        if opts.get("--json"):
            sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
        fail(env)
    receipt = env.data or {}
    max_chunk = min(RAW_LIMIT, max(1, int(receipt.get("maxChunkBytes", RAW_LIMIT) or RAW_LIMIT)))
    if local.get("--chunk"):
        try:
            max_chunk = min(max_chunk, int(local["--chunk"]))
        except ValueError:
            usage("--chunk must be an integer byte count")
    offset = int(receipt.get("nextOffset", 0) or 0)
    hops = 0
    env = None
    try:
        with open(source, "rb") as fh:
            while True:
                while offset < size:
                    fh.seek(offset)
                    block = fh.read(min(max_chunk, RAW_LIMIT, size - offset))
                    if not block:
                        break
                    status, body, _ = client.invoke_raw(
                        "artifact_upload", None,
                        query={"uploadId": upload_id, "path": remote, "offset": str(offset)},
                        body=block, content_type="application/octet-stream")
                    env = parse_envelope(status, body)
                    if not env.success:
                        if env.code in ("transfer_offset", "transfer_incomplete", "transfer_conflict"):
                            nxt = _next_offset_of(env)
                            if nxt is None:
                                nxt = _upload_next_offset(client, upload_id, remote)
                            if nxt is None or nxt == offset:
                                fail(env)
                            hops += 1
                            if hops > MAX_RESUME_HOPS:
                                fail(env)
                            eprint("resume at byte %d (server: %s)" % (nxt, env.code))
                            offset = nxt
                            continue
                        if opts.get("--json"):
                            sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
                        fail(env)
                    got = (env.data or {}).get("nextOffset")
                    offset = int(got) if got is not None else offset + len(block)
                if offset >= size:
                    status, body, _ = client.invoke_raw(
                        "artifact_upload", {"action": "finish", "uploadId": upload_id, "path": remote})
                    env = parse_envelope(status, body)
                    if env.success:
                        break
                    if env.code == "transfer_incomplete":
                        nxt = _next_offset_of(env)
                        if nxt is None:
                            nxt = _upload_next_offset(client, upload_id, remote)
                        if nxt is not None and hops <= MAX_RESUME_HOPS:
                            eprint("resume at byte %d (server: incomplete)" % nxt)
                            offset = nxt
                            hops += 1
                            continue
                    if opts.get("--json"):
                        sys.stdout.write(env.raw_text.rstrip("\n") + "\n")
                    fail(env)
                hops += 1
                if hops > MAX_RESUME_HOPS:
                    raise CliError(EXIT_TOOL, "transfer stalled at byte %d" % offset)
    except OSError as exc:
        raise CliError(EXIT_TOOL, "cannot read %s: %s" % (source, exc))
    receipt = (env.data if env else None) or {}
    got_sha = str(receipt.get("sha256") or source_sha)
    if got_sha != source_sha:
        raise CliError(EXIT_TOOL, "uploaded sha256 mismatch: got %s want %s" % (got_sha, source_sha))
    if int(receipt.get("sizeBytes", size) or size) != size:
        raise CliError(EXIT_TOOL, "uploaded size mismatch")
    out = {"uploadId": upload_id, "path": remote, "sizeBytes": size, "sha256": source_sha,
           "complete": bool(receipt.get("complete", True))}
    if opts.get("--json"):
        print(compact({"success": True, "summary": "Uploaded %s." % remote, "data": out}))
    else:
        eprint("uploaded %s (%d bytes, sha256=%s)" % (remote, size, source_sha[:16]))
        print(compact(out))
    return EXIT_OK


def _next_offset_of(env):
    data = env.data
    if isinstance(data, dict) and data.get("nextOffset") is not None:
        try:
            return int(data["nextOffset"])
        except (TypeError, ValueError):
            return None
    return None


def _wait_seconds(local):
    raw = local.get("--wait-timeout")
    if raw is None:
        return DEFAULT_WAIT
    try:
        value = float(raw)
    except ValueError:
        usage("--wait-timeout must be seconds")
    if value <= 0:
        usage("--wait-timeout must be > 0")
    return value


def cmd_run(client, opts, rest, tool=None):
    local, positionals = take_flags(rest, value_flags=("--arg", "--json-args", "--wait-timeout"))
    if tool is None:
        if not positionals:
            usage("run requires a tool name")
        tool, positionals = positionals[0], positionals[1:]
    pairs = [local["--arg"]] if local.get("--arg") else []
    args = _merged_json_args(pairs, positionals, tool, client, local)
    wait_seconds = _wait_seconds(local)
    env = client.invoke("job_start", {"tool": tool, "arguments": args})
    if not env.success:
        emit(env, opts)  # raises
    job_id = (env.data or {}).get("jobId")
    if not job_id:
        raise CliError(EXIT_TOOL, "job_start returned no jobId")
    eprint("job %s started (%s)" % (job_id, tool))
    return poll_job(client, opts, job_id, wait_seconds)


def int_or_usage(raw, flag):
    try:
        return int(raw)
    except ValueError:
        usage("%s must be an integer" % flag)


def cmd_job(client, opts, rest):
    local, positionals = take_flags(rest, value_flags=("--status", "--limit", "--offset",
                                                       "--wait-timeout"))
    if not positionals:
        usage("job requires a verb: list | status <jobId> | wait <jobId> | cancel <jobId>")
    verb = positionals[0]
    if verb == "list":
        args = {}
        if local.get("--status"):
            args["status"] = local["--status"]
        if local.get("--limit"):
            args["limit"] = int_or_usage(local["--limit"], "--limit")
        if local.get("--offset"):
            args["offset"] = int_or_usage(local["--offset"], "--offset")
        env = client.invoke("job_list", args)
        if not env.success:
            emit(env, opts)  # raises
        if opts.get("--json"):
            emit(env, opts)
            return EXIT_OK
        data = env.data
        jobs = data.get("jobs") if isinstance(data, dict) else data
        if isinstance(jobs, list):
            for job in jobs:
                if isinstance(job, dict):
                    print("%s  %s  %s" % (job.get("jobId", "?"), job.get("status", "?"),
                                          job.get("tool", "")))
                else:
                    print(str(job))
            eprint("%d job(s)" % len(jobs))
        else:
            print(compact(data))
        if env.summary:
            eprint(env.summary)
        return EXIT_OK
    if len(positionals) != 2:
        usage("job %s requires exactly one jobId" % verb)
    job_id = positionals[1]
    if verb == "status":
        env = client.invoke("job_status", {"jobId": job_id, "includeResult": True})
        emit(env, opts)
        return EXIT_OK if env.success else exit_for(env)
    if verb == "wait":
        return poll_job(client, opts, job_id, _wait_seconds(local))
    if verb == "cancel":
        env = client.invoke("job_cancel", {"jobId": job_id})
        emit(env, opts)
        return EXIT_OK if env.success else exit_for(env)
    usage("unknown job verb: %s (list | status | wait | cancel)" % verb)


def cmd_logs(client, opts, rest):
    local, positionals = take_flags(rest, value_flags=("--start", "--lines", "--contains"))
    if len(positionals) != 1:
        usage("logs requires exactly one execution id")
    args = {"execId": positionals[0]}
    if local.get("--start"):
        args["startLine"] = int_or_usage(local["--start"], "--start")
    if local.get("--lines"):
        args["maxLines"] = int_or_usage(local["--lines"], "--lines")
    if local.get("--contains"):
        args["contains"] = local["--contains"]
    env = client.invoke("read_log", args)
    if not env.success:
        emit(env, opts)  # raises
    if opts.get("--json"):
        emit(env, opts)
        return EXIT_OK
    data = env.data or {}
    lines = data.get("lines") or data.get("Lines") or []
    for line in lines:
        print(line)
    eprint("lines %s-%s of %s (returned %s)" % (
        _pick(data, "startLine", "StartLine"), _pick(data, "endLine", "EndLine"),
        _pick(data, "totalLines", "TotalLines"), _pick(data, "returnedLines", "ReturnedLines")))
    return EXIT_OK


def _pick(data, *keys):
    for key in keys:
        if data.get(key) is not None:
            return data[key]
    return "?"


def cmd_board(client, opts, rest, cfg):
    local, positionals = take_flags(rest, value_flags=("--after", "--limit", "--task-offset",
                                                       "--room", "--agent", "--credential"),
                                    bool_flags=("--snapshot",))
    if positionals:
        usage("board takes options only (e.g. --snapshot --after 0)")
    room = local.get("--room") or cfg.get("roomId")
    agent = local.get("--agent") or cfg.get("agentId")
    credential = local.get("--credential") or cfg.get("credential")
    if not (room and agent and credential):
        raise CliError(EXIT_USAGE,
                       "board needs roomId/agentId/credential (from agent_join): pass "
                       "--room/--agent/--credential, or save them with "
                       "ramca.py configure --room-id ... --agent-id ... --credential ...")
    args = {"roomId": room, "agentId": agent, "credential": credential}
    if local.get("--after"):
        args["after"] = int_or_usage(local["--after"], "--after")
    if local.get("--limit"):
        args["limit"] = int_or_usage(local["--limit"], "--limit")
    if local.get("--task-offset"):
        args["taskOffset"] = int_or_usage(local["--task-offset"], "--task-offset")
    if local.get("--snapshot"):
        args["includeSnapshot"] = True
    env = client.invoke("board_sync", args)
    emit(env, opts)
    return EXIT_OK if env.success else exit_for(env)


def cmd_workspaces(client, opts, rest):
    _, positionals = take_flags(rest)
    if positionals:
        usage("workspaces takes no positional arguments")
    env = client.invoke("workspace_list", {})
    if not env.success:
        emit(env, opts)  # raises
    if opts.get("--json"):
        emit(env, opts)
        return EXIT_OK
    data = env.data
    items = data if isinstance(data, list) else (
        data.get("workspaces") if isinstance(data, dict) else None) or []
    for item in items:
        if not isinstance(item, dict):
            print(str(item))
            continue
        markers = "".join(m for m, on in (
            ("  [active]", item.get("isActive")),
            ("  [default]", item.get("isDefault")),
            ("  [missing]", not item.get("exists", True))) if on)
        print("%s  %s%s" % (item.get("name", "?"), item.get("path", ""), markers))
    eprint("%d workspace(s)" % len(items))
    return EXIT_OK


def cmd_version(opts):
    print("ramca.py %s" % VERSION)
    cfg = load_config()
    endpoint = opts.get("--endpoint") or os.environ.get("RAMCA_BASE_URL") or cfg.get("endpoint")
    if endpoint:
        print("endpoint: %s" % normalize_endpoint(endpoint))
    print("config: %s" % config_path())
    return EXIT_OK


# --------------------------------------------------------------------------- main


def build_client(opts, cfg):
    endpoint = resolve_endpoint(opts, cfg)
    key = resolve_key(opts, cfg)
    if not key:
        raise CliError(EXIT_AUTH,
                       "unauthorized: no access key (ramca.py configure --key-stdin, or RAMCA_KEY)")
    try:
        timeout = float(opts.get("--timeout") or DEFAULT_TIMEOUT)
    except ValueError:
        usage("--timeout must be seconds")
    if timeout <= 0:
        usage("--timeout must be > 0")
    try:
        retries = int(os.environ.get("RAMCA_RETRIES", "4"))
    except ValueError:
        retries = 4
    return Client(endpoint, key,
                  workspace=resolve_workspace(opts, cfg),
                  candidate=resolve_candidate(opts, cfg),
                  timeout=timeout,
                  insecure=bool(opts.get("--insecure-tls")),
                  notify=bool(opts.get("--notify")),
                  operation_id=opts.get("--operation-id") or "",
                  retries=retries)


def main(argv):
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(errors="replace")
        except Exception:
            pass
    opts, rest = split_globals(argv)
    if opts.get("--config"):
        os.environ["RAMCA_CONFIG"] = opts["--config"]
    if opts.get("-h") or opts.get("--help"):
        sys.stdout.write(USAGE)
        return EXIT_OK
    if opts.get("--version"):
        return cmd_version(opts)
    if not rest:
        sys.stderr.write(USAGE)
        return EXIT_USAGE
    command, remainder = rest[0], rest[1:]
    cfg = load_config()

    if command == "configure":
        extra, positionals = take_flags(remainder, value_flags=("--agent-id", "--credential",
                                                                "--room-id"))
        opts.update(extra)
        if positionals:
            usage("configure takes options only")
        return cmd_configure(opts)

    if command == "version":
        return cmd_version(opts)

    if command in ("info", "status"):
        _, positionals = take_flags(remainder)
        if positionals:
            usage("%s takes no positional arguments" % command)
        return cmd_info(build_client(opts, cfg), opts)

    if command == "tools":
        return cmd_tools(build_client(opts, cfg), opts, remainder)

    if command in ("help", "schema"):
        return cmd_help(build_client(opts, cfg), opts, remainder)

    if command in ("call", "invoke"):
        return cmd_call(build_client(opts, cfg), opts, remainder)

    if command == "read":
        return cmd_read(build_client(opts, cfg), opts, remainder)

    if command == "find":
        return cmd_find(build_client(opts, cfg), opts, remainder)

    if command in ("get", "download"):
        return cmd_get(build_client(opts, cfg), opts, remainder)

    if command in ("put", "upload"):
        return cmd_put(build_client(opts, cfg), opts, remainder)

    if command == "run":
        return cmd_run(build_client(opts, cfg), opts, remainder)

    if command == "job":
        return cmd_job(build_client(opts, cfg), opts, remainder)

    if command == "jobs":
        return cmd_job(build_client(opts, cfg), opts, ["list"] + remainder)

    if command in ("logs", "log"):
        return cmd_logs(build_client(opts, cfg), opts, remainder)

    if command in ("board", "agent_board"):
        return cmd_board(build_client(opts, cfg), opts, remainder, cfg)

    if command == "workspaces":
        return cmd_workspaces(build_client(opts, cfg), opts, remainder)

    # Bare word: tool shorthand (e.g. `ramca.py read_file path=src/a.cs`).
    if command.startswith("-"):
        usage("unknown option: %s" % command)
    return cmd_call(build_client(opts, cfg), opts, remainder, tool=command)


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except CliError as exc:
        eprint("error: " + exc.message)
        sys.exit(exc.code)
    except TransportError as exc:
        if exc.kind == "timeout":
            eprint("error: request timed out: %s" % exc.cause)
            sys.exit(EXIT_TIMEOUT)
        eprint("error: network: %s" % exc.cause)
        sys.exit(EXIT_NETWORK)
    except OSError as exc:
        eprint("error: i/o: %s" % exc)
        sys.exit(EXIT_TOOL)
    except KeyboardInterrupt:
        eprint("interrupted")
        sys.exit(130)
