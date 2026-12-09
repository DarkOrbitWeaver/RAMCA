# Durable execute-once operations (preview, not yet validated)

Remote tool calls can finish locally while the AI client loses the HTTP/MCP response. **Never infer that a timeout means nothing happened.**

RAMCA now exposes two additional tools (subject to clean Windows build/tests):

- `execute_once`: pass `operationId` (a stable, unique value), `tool` (ordinary engineering tool name) and `arguments` (its JSON parameters). RAMCA persists a `running` record **before** invoking the tool. After reservation, loss of the HTTP request no longer cancels the local execution. Retrying with the same operation ID never invokes it again.
- `operation_status`: read the persisted `running`, `succeeded`, `failed`, or `interrupted_unknown` state and recorded response.

Suggested flow for a non-idempotent operation:

1. Generate a unique `operationId` such as `vesper-fix123-patch-a38c5f`, and include it in your own task notes.
2. Call `execute_once` with a target tool and its exact arguments.
3. If disconnected, reconnect and query `operation_status` first.
4. You may call `execute_once` again **with the same operation ID and EXACT arguments** to retrieve the prior result or a clear status; no side effects will repeat.
5. If RAMCA crashed mid-execution it changes lingering `running` to `interrupted_unknown`. This is intentionally **not auto-replayed**. Inspect the workspace, changed files and logs, decide whether remediation is needed, and then use a new operation ID only for a deliberately new action.
6. An operation ID reused with different arguments, target tool, or workspace is rejected.

**Limitations:** A long `execute_once` operation continues only while the RAMCA host process remains alive. Host exit or machine crash moves an incomplete operation to `interrupted_unknown`; it must be inspected rather than blindly replayed. Explicit cancellation for lengthy work is better handled through a separately tracked `job_start` operation. This requires clients to use `execute_once`; ordinary raw tool invocations without operation IDs are not deduplicated. An `interrupted_unknown` state cannot prove whether execution completed. Crash consistency of file operations is handled separately by the edit transaction manifests. This does not preserve an AI model's reasoning state or guarantee continuing a ChatGPT conversation.

**Do not use on valuable repositories until .NET tests, Windows tests, and reconnect fault injection pass.**

## Returning after chat compaction or a new connection

The project-owned task ledger remains the source of truth for intent, priorities and outstanding work. Call `project_context` with `resumeOnly:true` to recover the ledger, recent edits, command/test receipts, active/recent jobs, errors, checkpoints and uncertain operations. This skips project discovery and the repository tree; recovery is capped, opt-in and filtered by workspace (and by agent identity for named collaborative invitations). An unnamed public invitation cannot retrieve private history. Retain the contextVersion for subsequent conditional reads. If results indicate truncation, inspect individual records and relevant files rather than assuming nothing else happened.

For incoming/outgoing binary files use [artifact transfer](ARTIFACT_TRANSFER.md). Incomplete uploads are staged and resumable under their identity; completed writes use the existing journal and transaction recovery. Do not confuse a historical receipt with current bytes.
Use `artifact_recovery` for explicit single-file preservation before relying on disposable Unity staging directories. The tool stages a bounded copy, verifies its SHA-256, and publishes the artifact plus a durable manifest using the existing journal and pending-edit transaction. Restore verifies the manifest's matching artifact, checksum and size before creating a new destination; it will not overwrite an existing file. Use `execute_once` with a stable operation ID for both actions. The 256 MiB per-file limit is deliberate; no directory snapshotting, silent automatic restoration or retention of unrequested packages. A manifest and artifact must stay together in project storage. The owner decides which artifacts are retained and whether they belong in version control.

These features recover recorded engineering evidence, not the model's private reasoning or unrecorded work. Live remote clients and actual Unity package-import workflows still need their own acceptance checks.
