#!/usr/bin/env python3
"""Transfer a file through RAMCA's authenticated API without model-visible Base64.

Uses only the Python standard library. Credentials come from environment variables.
No redirects, remote HTTP, automatic unpacking, or implicit destination overwrite.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

LIMIT = 256 * 1024 * 1024
CHUNK = 1024 * 1024


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class Client:
    def __init__(self):
        self.base = os.environ.get("RAMCA_BASE_URL", "").rstrip("/")
        parsed = urllib.parse.urlsplit(self.base)
        if not parsed.hostname or parsed.username or parsed.password or parsed.query or parsed.fragment:
            raise ValueError("Set RAMCA_BASE_URL to the authenticated RAMCA server base URL.")
        if parsed.scheme != "https" and not (
            parsed.scheme == "http" and parsed.hostname in ("localhost", "127.0.0.1", "::1")
        ):
            raise ValueError("Remote transfers require HTTPS.")
        key = os.environ.get("RAMCA_ACCESS_KEY")
        if not key:
            raise ValueError("Set RAMCA_ACCESS_KEY privately in the client environment.")
        self.headers = {"Authorization": "Bearer " + key}
        if os.environ.get("RAMCA_WORKSPACE"):
            self.headers["X-RAMCA-Workspace"] = os.environ["RAMCA_WORKSPACE"]
        if os.environ.get("RAMCA_CANDIDATE"):
            self.headers["X-RAMCA-Candidate"] = os.environ["RAMCA_CANDIDATE"]
        self.opener = urllib.request.build_opener(NoRedirect())

    def request(self, tool, args=None, raw=None, query=None, download=False):
        url = self.base + "/api/v1/tools/" + tool + "/invoke"
        if query:
            url += "?" + urllib.parse.urlencode(query)
        headers = self.headers.copy()
        headers["Content-Type"] = "application/octet-stream" if raw is not None else "application/json"
        headers["Accept"] = "application/octet-stream" if download else "application/json"
        data = raw if raw is not None else json.dumps(args).encode("utf-8")
        for attempt in range(4):
            request = urllib.request.Request(url, data=data, headers=headers, method="POST")
            try:
                with self.opener.open(request, timeout=60) as response:
                    body = response.read(CHUNK + 65537)
                    if len(body) > CHUNK + 65536:
                        raise ValueError("Unexpected oversized response.")
                    if download and response.headers.get_content_type() == "application/octet-stream":
                        return body, response.headers
                    result = json.loads(body)
                    if not result.get("success"):
                        raise ValueError(result.get("summary", "Transfer refused."))
                    return result["data"]
            except urllib.error.HTTPError as error:
                if error.code not in (429, 502, 503, 504) or attempt == 3:
                    body = error.read(8192)
                    try:
                        result = json.loads(body)
                        message = result.get("summary") or result.get("errorMessage") or str(result.get("error", ""))
                    except (ValueError, UnicodeError):
                        message = "HTTP request refused."
                    raise ValueError(f"RAMCA HTTP {error.code}: {message}") from None
                retry = error.headers.get("Retry-After", "")
                time.sleep(min(60, int(retry)) if retry.isdigit() else 2 ** attempt)
            except (urllib.error.URLError, TimeoutError, ConnectionError):
                if attempt == 3:
                    raise
                time.sleep(2 ** attempt)
        raise RuntimeError("Transfer request failed.")


def file_hash(stream):
    digest = hashlib.sha256()
    for block in iter(lambda: stream.read(CHUNK), b""):
        digest.update(block)
    return digest.hexdigest()


def upload(client, args):
    source = Path(args.source)
    size = source.stat().st_size
    if size > LIMIT:
        raise ValueError("Source exceeds the 256 MiB transfer limit.")
    upload_id = args.upload_id or uuid.uuid4().hex
    common = {"uploadId": upload_id, "path": args.destination}
    print(f"Upload ID: {upload_id}", flush=True)
    with source.open("rb") as stream:
        sha = file_hash(stream)
        begin = dict(common, action="begin", sizeBytes=size, sha256=sha)
        if args.replace_sha256:
            begin["expectedSha256"] = args.replace_sha256
        receipt = client.request("artifact_upload", begin)
        offset = receipt["nextOffset"]
        if not 0 <= offset <= size:
            raise ValueError("Invalid resume offset.")
        stream.seek(offset)
        while offset < size:
            block = stream.read(min(args.chunk_size, receipt["maxChunkBytes"], size - offset))
            if not block:
                raise ValueError("Source changed during upload.")
            result = client.request("artifact_upload", raw=block, query=dict(common, offset=offset))
            expected = offset + len(block)
            if result["nextOffset"] != expected:
                raise ValueError("Unexpected acknowledged offset; resume with the same upload ID.")
            offset = expected
        receipt = client.request("artifact_upload", dict(common, action="finish"))
        if not receipt["complete"] or receipt["sha256"] != sha or receipt.get("reverted"):
            raise ValueError("Publication receipt did not confirm the requested file.")
        # A repeated finish confirms the historical receipt; confirm present bytes too.
        current = client.request("artifact_read", {"path": args.destination})
        if current["sha256"] != sha or current["sizeBytes"] != size:
            raise ValueError("Destination changed after publication.")
        print(json.dumps(receipt, indent=2))


def download(client, args):
    target = Path(args.destination)
    if target.exists():
        raise FileExistsError("Destination already exists; choose a new local filename.")
    info = client.request("artifact_read", {"path": args.source})
    size = info["sizeBytes"]
    if not 0 <= size <= LIMIT:
        raise ValueError("Remote file exceeds the transfer limit.")
    # Unique staging file, published without replacing an existing destination.
    stage = target.with_name(target.name + ".ramca-" + uuid.uuid4().hex + ".part")
    digest = hashlib.sha256()
    try:
        with stage.open("xb") as stream:
            offset = 0
            while offset < size:
                count = min(args.chunk_size, info["maxChunkBytes"], size - offset)
                result = client.request("artifact_read", {
                    "path": args.source, "action": "chunk", "version": info["version"],
                    "offset": offset, "count": count
                }, download=True)
                if not isinstance(result, tuple):
                    raise ValueError("Server did not return raw binary content.")
                block, headers = result
                if len(block) != count or int(headers["X-RAMCA-Offset"]) != offset or (
                    hashlib.sha256(block).hexdigest() != headers["X-RAMCA-Chunk-Sha256"]
                ):
                    raise ValueError("Chunk integrity check failed.")
                stream.write(block)
                digest.update(block)
                offset += len(block)
            stream.flush()
            os.fsync(stream.fileno())
        if digest.hexdigest() != info["sha256"]:
            raise ValueError("Final SHA-256 mismatch; destination unchanged.")
        os.link(stage, target)  # Atomic no-overwrite publication on supported filesystems.
        print(json.dumps({"path": str(target), "sizeBytes": size, "sha256": info["sha256"]}, indent=2))
    finally:
        stage.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("direction", choices=("upload", "download"))
    parser.add_argument("source")
    parser.add_argument("destination")
    parser.add_argument("--chunk-size", type=int, default=CHUNK)
    parser.add_argument("--upload-id", help="Resume a prior upload using its printed ID.")
    parser.add_argument("--replace-sha256", help="Exact prior destination hash for an explicit overwrite.")
    args = parser.parse_args()
    if not 1 <= args.chunk_size <= CHUNK:
        parser.error("--chunk-size must be between 1 and 1048576.")
    try:
        client = Client()
        (upload if args.direction == "upload" else download)(client, args)
    except (OSError, ValueError, RuntimeError) as error:
        print(f"Transfer failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
