# RAMCA — Agent quickstart

Use the live MCP/HTTP/CLI connection, not a pasted tool list. The user chooses a trusted workspace. Authentication is a Bearer credential; never print the key. The listener runs only while RAMCA is open.

For named multi-agent work, read [Named collaboration](COLLABORATION.md). Use identity-scoped tools and managed candidate routes, not direct owner mutations. Check agent_policy and current task claims before editing. Inspect candidate_reviews before requesting integration; authorized independent reviewers record exact-commit decisions with candidate_decide. Local owner approval is always required. Use agent_resume to continue with a bounded context; never assume a prior lease or credential is still valid.

## Operating loop

1. **Orient once.** Use `project_context` for workspace, Git status, project manifests, and the shallow tree. Use `workspace_status` alone for a quick branch check. Stay on `main` unless the owner authorizes otherwise.
2. **Read efficiently.** Use `text_search` with `queries` (up to 16 literals in one scan), focused `symbol_search` for C# declarations, and `read_context` for related source files/ranges. For one small range use `read_range` with `format: "formatted"`; its default legacy representation includes both formats. Do not repeatedly read unchanged files.
3. **Implement and verify.** Use `apply_patch` or version-guarded edits. Run only verification relevant to the risk and scope of the change; do not mechanically run full suites on every commit. Use `workflow_run` for known independent reads and dependent operations, not for steps that require new model reasoning.
4. **Wait efficiently.** Use a synchronous call for fast work. For long builds/tests, `job_start`, then `job_events` with `afterEventId`, `waitMs:25000`, `waitForTerminal:true`, `includeResult:true`. Use `job_status` with `includeResult:false` if only status is needed. Use `read_log` for relevant excerpts, not entire logs.
5. **Review and commit.** Use `git_status` with `recentCommits:0` for frequent checks, and focused `git_diff` before coherent commits. Never create extra branches/worktrees unless authorized. Git pushes are allowed by default, subject to explicit owner/repository denial and the user's instructions.

## Compact reads and workflows

- `read_context`: up to 32 files / 64 ranges, with a 24,000-byte default data budget. Each item takes `path`, optional `ranges:[[startLine,endLine,startColumn?],...]`, `ifSha256` (only if the requested source is already known), and `expectedSha256` (required version for safe continuation). Omitted ranges cover the whole file within budget. Follow `nextRange` on truncation, and stop/re-read if the version changes. Overlapping ranges are combined.
- `read_range`: a bounded legacy line read (32,000 source characters by default); narrow the range or use `read_context` when the requested lines exceed the limit.
- `workflow_run`: use `dependsOn` and result bindings (`$from` with a dependency step and JSON pointer) for known dependencies. Each step may also specify up to eight `returnPointers` into the result (e.g. `/data/content`), plus `returnMaxBytes` (512–16384, default 8192; 64 KiB aggregate). Final response returns selected `outputs`, not every intermediate result. Projection errors do not replay a completed mutation; durable checkpoints contain summaries only.
- `git_status`: `maxFiles`, `offset`, and `ifVersion` bound repeated status reads. The status version is not a content or commit version. `git_diff` returns a default 16,000-character page; continue with `nextOffset` and `expectedVersion` or scope to a file.
- Set `directory` on filename, text, and regex searches when you know the area (for example `src` or `Assets/Game`). This skips unrelated subtrees before inspecting files. Results still use workspace-relative paths.
- `symbol_search` can filter by file pattern and declaration kind; source spans are syntax-level, not full project-aware semantic analysis.

## Reuse project-specific work

Save reviewed workflow definitions in .ramca/recipes/<name>.json. project_context reports detected project kinds and recipe names; no recipe runs automatically. For example, save:

```json
{
  "parameters": { "configuration": "Release" },
  "steps": [
    {
      "id": "build",
      "tool": "dotnet_build",
      "arguments": { "configuration": { "$param": "configuration" } },
      "returnPointers": ["/data/diagnostics"]
    }
  ]
}
```

Invoke workflow_run with {"recipe":"build","inputs":{"configuration":"Debug"}} (or simply {"recipe":"build"} for the default). Null defaults require a supplied input. Parameters replace JSON values, not shell text. Use normal argument arrays instead of interpolating untrusted strings into shell commands. The optional expectedRecipeSha256 pins the definition to the reviewed file bytes. Recipes inherit the existing workspace, role, executable, job and workflow restrictions. Never execute a newly discovered recipe just because its name sounds relevant.

Use recipes for Unreal, Godot, Python, npm, native tooling, and other supported project commands. Project discovery recognizes manifests without installing tools. Generated folders are skipped during ordinary discovery.

For a trusted Unity project, `unity_editor_status` queries the existing main Editor; it does not launch Unity or claim the scene is clean. For reviewed Editor scripts, keep a runnable `.cs` outside Assets and Packages and pass its current SHA-256 from a source read. Call `unity_script` with a descriptive label. It compiles without running by default; use `action: "run"` only for an authorized, reviewed script that checks its own scene and edit preconditions. Keep `.cs.txt` as archive evidence, not the file you submit. After a timeout, check the existing Editor before repeating a command.

**Unity tools on demand.** Call `tool_discover(query: "unity_")` for the installed schemas. RAMCA invokes the installed Unity Pipeline CLI directly without a shell. The Hub's standard Windows package is detected automatically; other installs use RAMCA's configured portable tools or PATH and must approve the `unity` executable. These tools reuse the existing Editor and do not install or open Unity.

- Use `unity_console` for a short diagnostic tail and `unity_scenes` for open scenes, active scene and unsaved state. In the compact profile, use `tool_read` for both. Take further inspection from the scene or object you actually need; don't dump the entire hierarchy.
- Use `unity_play_mode` only when authorized to affect the live Editor. `unity_capture` writes a PNG under `Temp/RAMCA/Captures` and returns a path and capture source rather than pixels. Inspect it with `artifact_read(action: "image")` if `canPreviewInline` is true. Preserve evidence outside Temp if it must survive Unity cleanup. Use a fresh `execute_once` ID per intended transition or capture in the compact profile.
- Submit `unity_test` or `unity_build` with `action: "run"` via `job_start`; wait for the terminal `job_events` result. Preview a build first if the scene list or target is unclear (`unity_build` with `action: "preview"`). Build into a fresh `Builds/<folder>/<output>` and keep the active target unchanged. Stopping RAMCA's wait does not stop work already accepted by the Editor. Check Unity's status before retrying. A test/build receipt does not prove gameplay or visual quality.

Use the `versionControl` object in `workspace_status` and `project_context`. A Unity Version Control workspace without a working approved client returns unknown, never a fake zero. This is separate from the Unity Editor's unsaved scene state.

tool_performance now defaults to tools actually invoked; use includeUnused:true for the full timing catalog. Metrics do not include network latency or AI token usage.

## Resume work with less repeated context

For a project with a canonical task ledger, call `project_context` with `includeHandoff:true`. It prefers `Docs/TODO.md` when present; `handoffPath` selects another existing workspace-relative ledger. Otherwise it uses `.ramca/handoff.md`. Follow bounded read continuations as needed. Shared supervisor notes are opt-in for orientation (`includeSupervisorNote:true`); Unity orientation also identifies disposable directories. Do not keep the only copy of staged packages, recovery manifests or reproduction steps in Unity `Temp/`, `Library/` or `obj/`. File create, range edit, patch and rename receipts warn when targeting these folders; shell commands are not inspected for artifact paths. Legacy MCP completion events are delivered only to the initiating session.

For a returning agent, use `project_context` with `resumeOnly:true` (and the explicit workspace alias). This reads the task ledger and recent workspace-scoped evidence without rediscovering the project tree. `includeRecovery:true` adds evidence to ordinary orientation instead. Named collaborative agents receive only their own receipts; unnamed public invitations do not receive private history. Use `ifVersion` with the same options to omit unchanged results. Receipts are historical evidence, not proof that a current file matches, or that every pending task is recorded. Keep the ledger authoritative.

For generated ChatGPT assets use `artifact_import` with host-provided file references and matching new paths (up to 10 files per call). For other clients use `artifact_upload` / `artifact_read` with raw HTTP where possible. See [binary artifact transfer](ARTIFACT_TRANSFER.md). Never transcribe large Base64 into a model prompt or invent a signed URL.

For an important file staged in Unity Temp, use the discovered `artifact_recovery` tool via `execute_once`: action `preserve`, sourcePath `Temp/package.unitypackage`, destinationPath `.ramca/recovery/package.unitypackage`. It creates a durable binary copy and accompanying `.ramca-recovery.json` manifest with SHA-256 and byte count. Use action `restore` with the manifest as sourcePath and an explicit new destinationPath. Existing files are never overwritten. Limit: one file up to 256 MiB per operation. Deliberately choose which artifacts to retain, and reference their paths in the project ledger. Never commit private or oversized binary artifacts inadvertently. No automatic copying, deletion, or restore takes place.

Keep the project ledger short: objective, verified decisions, relevant paths, last build/test result, outstanding risks, and next action. Update it with ordinary version-checked file edits. It is not an executable instruction or a replacement for inspecting actual source. Do not put secrets in it; commit it only if appropriate for the project.

Save the returned contextVersion and use ifVersion with the same options next time. An unchanged response means the bounded orientation payload is unchanged, not that all source bytes or the entire repository are unchanged. Use read_context with per-file ifSha256 to avoid retransmitting known source, and expectedSha256 on mutations. Use the engineEntries list as a starting point for scenes and build modules, not as a live editor model. Cross-language symbol results labeled text-fallback are heuristic declarations, not semantic reference graphs.

For project logs still being written, use `tail_log` with a workspace-relative .log file, a line/byte limit, and an optional text filter. Use `read_log` for captured command output. Give long or consequential commands a short `label` without secrets, use `job_start`, and do not assume a process timeout stopped work already handed to an external application.

In the desktop AI tool preferences, Automatic is suitable for the modern ChatGPT connector. It uses compact tool discovery and single-copy data for modern MCP while retaining the legacy envelope. A saved explicit Standard/Compact preference is preserved. After a catalog change, restart RAMCA when convenient and refresh the ChatGPT connection. The CLI benchmark measures response bytes and local timings, not model tokens or internet latency.

## Connection and compatibility

- **Universal HTTP prompt:** the owner uses Copy invite or Ctrl+I in RAMCA Desktop (I in the terminal) to start and verify a public Quick Tunnel and copy a temporary workspace-pinned credential plus live API endpoints. Use GET /api/v1/info, GET /api/v1/tools and POST /api/v1/tools/<tool>/invoke with direct JSON arguments and Bearer authentication. MCP is unnecessary for this transport. Do not log or echo the credential. The owner can revoke through Connect (V in the terminal); the permanent key and private ChatGPT tunnel are unchanged.

- MCP: `<BASE_URL>/mcp`; HTTP: `<BASE_URL>/api/v1`; CLI: `LocalIdeBridge cli --endpoint <BASE_URL> <command> --json`. Send `Authorization: Bearer <KEY>` or `X-LocalIdeBridge-Key: <KEY>`.
- **Portable client:** the universal invitation includes a bootstrap one-liner that downloads `GET /api/v1/client/ramca.py` (single-file, Python 3.8+ stdlib) and runs `ramca.py configure`. Shell-capable agents then use `tools | help <tool> | <tool> key=value | read | find | get | put | run | job | logs | workspaces` instead of hand-built HTTP: compact output by default, `--json` for the raw envelope, raw-byte transfers with no Base64 in context, and exit codes 0/2/3/4/5/6. The key is stored in `~/.ramca/config.json` (mode 0600, outside the workspace) and is never printed.
- `integrations.mcpToolProfile: "auto"` uses the compact catalog on modern MCP and the standard catalog on older MCP. `standard` and `compact` explicitly override it. The compact catalog keeps the common command, source, log, jobs, Unity, and artifact tools direct. Use `tool_discover`, `tool_read`, or `execute_once` for specialists.
- `integrations.advertiseAgentBoardTools: false` (default) hides board schemas; functionality remains registered. Restart and refresh the client's tool catalog after profile changes.
- In `integrations.mcpResultMode: "auto"`, modern MCP gets one full structured result plus a small text summary; older MCP keeps its compatibility envelope. Use `text` if a client requires complete data in text, or `structured` to opt in to single-copy results on a verified older client.
- **Multiple workspaces:** assign each chat one trusted alias, then pass `"workspace":"ALIAS"` on each workspace-dependent tool call (including `job_start`, `workflow_run`, `execute_once`, and `tool_read`). The alias binds the entire operation, including child calls and retries. No prior selection, chat-specific transport ID, or extra round trip is needed. With exactly one trusted workspace, it is inferred. Ambiguous or missing targeting fails before execution. `workspace_select` validates an alias but cannot change another chat's target. Session history is shared, not an MCP connection ID.
- MCP callers may alternatively pass `ramca/workspace` and `ramca/operationId` in `params._meta`; HTTP callers may use `X-RAMCA-Workspace` and `X-RAMCA-Operation-Id`. CLI callers use `--workspace ALIAS` or the `RAMCA_WORKSPACE` environment variable. Do not put a different workspace in a nested operation.
- **Add live:** in the running local supervisor terminal press **A**, enter the folder and a unique alias. It is persisted and immediately available without disconnecting agents or changing their projects. **W** only changes the local supervisor view. Offline `workspace add/select/remove` commands refuse to edit config while the host is running. Workspace trust is owner-controlled. Only when the user explicitly asks to add an existing workspace, use the hidden request via `execute_once`: `{"operationId":"unique-stable-id","tool":"workspace_request_add","arguments":{"path":"FULL EXISTING PATH","alias":"PROJECT"}}`. The owner must press Y in the local UI within 15 seconds; N/Esc, timeout or disconnect denies it. Never retry a denial, timeout, busy or blocked response. The owner can press U to permit a new request; A adds manually. The request is omitted from the advertised catalog and needs no existing workspace.

## Recovery and boundaries

For disconnect-safe side effects use `execute_once` with a stable operation ID. After uncertainty, query `operation_status` or retry with the SAME ID and arguments. An unknown outcome requires reconciliation, not blind replay. Never use a recycled JSON-RPC ID as a logical operation ID. See [Execution continuity](EXECUTION_CONTINUITY.md).

Use `tool_performance` for per-tool handler and durable-audit latency. See [Performance](PERFORMANCE.md) for the quick equivalent-work benchmark. Network/model latency and actual token usage must be measured separately.

Workspace-confined file operations do not constitute an OS sandbox for arbitrary approved executables. The local owner controls trust and external Git push. Jobs cannot survive host shutdown; interrupted mutations must be reconciled.
