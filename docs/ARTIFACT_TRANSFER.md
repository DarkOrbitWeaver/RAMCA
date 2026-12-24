# Binary artifact transfer

RAMCA now separates **transfer** (bytes arriving from another environment), **preservation** (an existing local file saved from disposable storage), and **publication** (a verified, journaled edit). No file type is executed, imported into Unity, unpacked or interpreted by the bridge. Images, audio, FBX, Blender files, ZIPs, PDFs and other binary files use the same byte path.

## Choose the actual source

- A client with the file bytes and an authenticated RAMCA HTTP connection uses raw byte chunks. No Base64 needs to enter an LLM prompt.
- MCP-only clients that can access bytes can use `artifact_upload` with bounded Base64 chunks. This is a compatibility path, not a way to magically access the model's cloud filesystem. Do not invent bytes or ask the model to transcribe a large binary.
- The desktop's overflow menu **Import downloaded files…** accepts owner-selected local files, then publishes them to a trusted workspace through the same verified transfer tools. No overwrite; multiple files are independent edits. If one fails, earlier successful files remain journaled.
- If the asset already exists inside the workspace, use `artifact_recovery` when preserving important temporary output. It does not import cloud attachments.
- OpenAI-generated files are not automatically accessible to RAMCA. A ChatGPT client must have both byte access and an authorized transport. Some hosted execution environments prohibit outbound HTTP; a local server change cannot change those restrictions. The owner-selected import remains available in that case.

## ChatGPT-native file reference import

Preferred when ChatGPT supplies a file reference: call `artifact_import` directly with `files` (1–10 selected file objects) and `paths` (matching explicit new workspace-relative filenames). The MCP descriptor advertises `_meta["openai/fileParams"] = ["files"]` and the documented file-object schema. ChatGPT's host, not the model, is responsible for providing an authorized temporary download URL and file ID. Do not invent a URL or use an opaque file ID as if it were a downloadable file.

RAMCA accepts public HTTPS file URLs on port 443 without provider or regional hostname allowlists. It resolves DNS and connects directly to a checked public address, rejects non-public or special-purpose addresses, retains normal TLS validation, and disables redirects, cookies and proxies for this importer. Plain HTTP is not supported by this signed-file workflow. It streams bytes to bounded staging, computes SHA-256 during download, checks the destination again, and publishes through the existing edit journal. All source downloads must succeed before any file is published. Publication is per-file, not an all-or-nothing batch; failures return completed receipts, and no existing file is overwritten. No archives are unpacked or executed. Signed URLs are never included in receipts or network-error messages. Use fresh references when a URL expires. Do not place signed references in persistent workflow/job arguments.

Reference validation reports unresolved objects, missing IDs/URLs, invalid HTTPS syntax and non-public destinations separately. Signed URLs, query strings and file IDs are never echoed. Live acceptance on the previous release imported an ImageGen PNG of 1,889,107 bytes directly to the starter project with a SHA-256 receipt, without manual downloading. The provider-independent follow-up passed 31 targeted tests and both release builds; live acceptance of the changed network connector is pending installation.

Limits: 10 files per call, 256 MiB per file, 512 MiB total, one active cloud-import batch, three-minute download deadline. The workspace mutation gate remains held for that batch. The implementation uses one bounded streaming buffer; model context contains file references and receipts, not encoded bytes.

Official contract: [OpenAI plugin file inputs](https://developers.openai.com/plugins/reference#define-file-inputs). Native selection of a generated artifact depends on the host's supported file sources and actual connector configuration. Refresh the connector after installing. The server-side implementation and schema can be tested locally; actual hosted generated-file delivery still requires live acceptance. The desktop import remains the fallback if the host cannot supply a compatible reference.

## Automated client

The repository includes `scripts/ramca-transfer.py`, a Python 3 standard-library client. Run it in the environment containing the source file, **if** that environment is permitted to reach RAMCA. Python is optional; the server and desktop do not depend on it.

Configure `RAMCA_BASE_URL` (the server base URL, not /mcp), `RAMCA_ACCESS_KEY` in the client's private environment, and `RAMCA_WORKSPACE` if needed. For a named collaborative candidate, the existing `RAMCA_CANDIDATE` header can be supplied. Use the authorized connection and keep its credential out of prompts, source files, command history and logs. Remote connections require HTTPS. Local loopback HTTP is allowed. The helper does not follow redirects.

    python scripts/ramca-transfer.py upload concept.png Docs/References/concept.png
    python scripts/ramca-transfer.py download Assets/Textures/floor.png floor.png

Invitation-bootstrapped agents can use the portable client instead: `python3 ramca.py put concept.png Docs/References/concept.png` and `python3 ramca.py get Assets/Textures/floor.png floor.png`. It is the same raw-chunk protocol (chunk size follows the server's `maxChunkBytes`, interrupted uploads resume via `--upload-id`, replacement requires `--force` with the exact current hash), with results on stdout and progress on stderr.

For an interrupted upload, use the same source, destination, credentials, and printed `--upload-id`. To explicitly replace a file, inspect its current hash and supply `--replace-sha256 HASH`. The client rechecks the published file hash. Download publishes a verified new file without overwrite; the local filesystem must support hard links. If a smaller configured request limit applies, set `--chunk-size` accordingly. The client never extracts archives or runs downloaded content.

## MCP or JSON HTTP

Both new tools are directly advertised in the standard and compact catalogs. After upgrading, refresh or reconnect clients with cached tool schemas.

### Upload

Use the same explicit workspace, destination and client-generated 32 hexadecimal UUID for every request.

1. `artifact_upload(action: "begin", uploadId, path, sizeBytes, sha256, expectedSha256?)`. The expected SHA-256 is mandatory if the destination exists. Omitting it means create a new file.
2. `artifact_upload(action: "chunk", uploadId, path, offset, dataBase64)`. Each chunk is 1 MiB maximum **decoded** bytes; configured transport request limits may be lower. Use the returned `nextOffset`. Resending an identical fully staged chunk is safe; overlapping partial or different bytes are refused.
3. `artifact_upload(action: "status", uploadId, path)` returns current staging offset or a recorded publication receipt. An interrupted write resumes from actual staged length.
4. `artifact_upload(action: "finish", uploadId, path)` requires the full declared size and SHA-256, rechecks destination preimage and permissions, creates a verified undo backup for replacements, and publishes atomically through the edit journal.
5. `artifact_upload(action: "abort", uploadId, path)` discards only uncommitted staging. A committed transfer returns the existing receipt rather than deleting the workspace file. Use normal journal undo for a published edit.

A completed receipt identifies the historical edit; it is not proof nobody subsequently changed or reverted the destination. Inspect current bytes when that matters. Each file has its own transaction; a collection is not an all-or-nothing batch.

### Read

`artifact_read(action: "info", path)` returns byte count, SHA-256 and a file version token. `artifact_read(action: "chunk", path, version, offset, count)` returns bounded Base64, chunk SHA-256, offset and size. The version token detects ordinary length/last-write changes; the full checksum is required for end-to-end content integrity. The reader does not follow paths outside the authorized workspace.

## Native visual inspection

Use `artifact_read(action: "image", path: "Docs/Recovery/screenshot.png")` as a direct MCP call to inspect an actual screenshot, icon or texture. The returned MCP image content contains the original PNG, JPEG or still WebP bytes; text and structured JSON contain only path, MIME type, dimensions, byte count and SHA-256. No Base64 is duplicated in model-visible text. Client support for native MCP image blocks is required. Do not wrap image previews in jobs, workflows, or operation-result replay, which retain JSON metadata rather than image payloads.

Limits: PNG/JPEG/still WebP, at most 4 MiB, 4096 pixels per side and 12 megapixels. The host checks the file header and bounds rather than decoding or rendering untrusted images. For larger or unsupported formats, export a bounded PNG/JPEG preview using the project's authoring tools. This does not alter the original file. HTTP callers can request the actual preview bytes with Accept: image/png, image/jpeg, image/webp (matching format), or application/octet-stream.

## Raw HTTP

Use existing authenticated routes, with the same bearer authentication and workspace/candidate headers as other requests. Begin/status/finish/abort and read-info remain ordinary JSON requests.

- POST `/api/v1/tools/artifact_upload/invoke?uploadId=ID&path=ENCODED_PATH&offset=0` with Content-Type `application/octet-stream` and the raw bytes. Do not wrap chunks in async jobs or operation IDs.
- POST `/api/v1/tools/artifact_read/invoke` with a normal JSON chunk request and Accept `application/octet-stream`. Successful direct chunks return raw bytes and `X-RAMCA-Chunk-Sha256`, `X-RAMCA-File-Size` and `X-RAMCA-Offset` headers. Errors remain JSON.

Raw bytes are converted inside the host to the shared bounded handler input. Both private and universal invitation HTTP listeners use the same authorization, candidate scopes, workspace guard, pause state, resource limits and journal. The raw option avoids model-visible Base64; it is not a new unauthenticated file server.

## Limits and safety

- 256 MiB per artifact, 1 MiB per chunk, 16 pending transfers and a total of 512 MiB reserved staging size. Up to 1024 retained manifests (including completed receipts), expired after 24 hours of inactivity; abandoned staging is pruned during transfer use. These are bounded defaults, not OS free-space guarantees.
- Staging is in portable host data, not Unity Temp or project assets. A destination is invisible until the full checksum verifies. The edit journal records published bytes and undo preimage, not all chunk data.
- Pending transfers are scoped to workspace, destination and initiating identity/session. Named agents must have their current identity and edit capability; a solo invitation is bound to the same invitation lifetime. Direct clients share the default local session as before. Resume after reconnect depends on retaining the relevant identity/session and manifest. No automatic replay after ambiguous publication; inspect status and journal.
- Path escapes, Git internals, denied paths, disabled writes, task scopes, candidate constraints and revocations retain their existing restrictions. Exact destination hashes prevent routine stale overwrites. Existing host and filesystem concurrency boundaries still apply.
- No credential extraction, third-party relay, browser automation, automatic execution or archive extraction. Public HTTPS file-reference import does not depend on a particular storage provider. Existing authentication, workspace policy and command permissions are unchanged.

## Verification — 9 December 2026

Windows warning-as-error core and desktop builds passed. Full suite: 187 passed, 0 failed, 2 environment-dependent skips. New tests cover binary round-trip over authenticated raw HTTP (2 MiB + 39 bytes), resumable offsets, identical-chunk retry, conflicting chunks, corrupt hashes, stale/verified overwrite and undo, forbidden paths and disabled writes, separate invitation ownership and revocation. The isolated desktop smoke passed owner-selected file import through the actual transfer handler as well as existing UI and approval checks. Both Windows x64 executables staged without replacing the running host. The optional Python helper was not executed end-to-end on a source-side runtime; no real hosted ChatGPT image was transferred. Refresh the actual connector after installing before claiming end-to-end compatibility.

Visual inspection follow-up: native MCP PNG image response and raw HTTP output verified in auto, text and structured result modes; text/structured metadata never duplicate image bytes. Oversized dimensions, non-image input and workspace escapes are rejected. Full suite after visual changes: 191 passed, 0 failed, 2 environment-dependent skips; desktop smoke and both Windows x64 release builds passed. Actual hosted ChatGPT image response rendering and cloud file delivery remain client acceptance checks.
