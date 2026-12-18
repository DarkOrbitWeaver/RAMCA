# RAMCA Desktop

Native Windows Forms frontend for the existing portable RAMCA host. CLI, HTTP and MCP remain available. The desktop owns its host for the lifetime of the window; do not run two hosts on the same portable state directory.

## Build and run

From the repository root, with the .NET 10 SDK on Windows:

    .\build.ps1

Double-click Build.cmd or run .\\build.ps1. Both executables are installed in the repository's release folder, using the same core and shared per-installation state outside the source tree. Launch release\\RAMCA.exe for desktop use or release\\LocalIdeBridge.exe for CLI. See [Build RAMCA](BUILD.md) for the shared state location and portable-installation options. Close the existing host before switching shells.

## Public access and pause writes

The header's Public control turns temporary public invitations off or on. Turning it off rejects new public authentication, revokes every existing public key, cancels their access scopes, stops the public listener and tunnel, and saves the preference. Turning it back on permits new invitations; it never restores revoked keys. The private ChatGPT tunnel and local owner clients remain separate. Previously completed work cannot be recalled.

The Invite menu offers a single-project team or solo invitation and a multi-workspace solo option. The latter requires the owner to check the exact projects to authorize; Select all includes only the currently listed projects. Future additions require a fresh invitation. The overflow menu's Manage public invitations action opens the active invitation manager: authorized projects, mode or attached agent, expiry, and last admitted request. Last request includes verification and is not proof that an AI chat is connected. Plaintext keys are never shown or recoverable there. Revoke one key without disrupting other invitations.

Pause writes is independent: it refuses new mutating tool calls across the host, while reads and recovery actions (undo and cancellation) remain available. Work already running may finish. It is not a network disconnect.

## First launch and daily use

On a fresh portable home, the native setup wizard asks for a project folder, workspace name, explicit trust, Git-push preference, appearance and listener port (0 for automatic). The optional Check tools dialog probes installed development tools and connection diagnostics without installing them. Existing configurations are retained. Setup and next-launch changes use the same exclusive portable-state lease as the host.

### Activity-first workspace

RAMCA is a connection, inspection and intervention surface for external agents, not a chat client or project-management dashboard. The default window contains one compact workspace toolbar and a single recorded activity timeline. It opens at 940 × 720 logical pixels and supports a minimum 650 × 440 window. The previous navigation sidebar, KPI cards, duplicate home composer and per-operation avatars are removed.

- **Header:** select the trusted workspace, manage projects, connect, see the listener state, pause/resume writes, and control public invitations. The overflow menu contains settings, the invitation-key manager, endpoint copy, collaboration and diagnostics. Listener online is not proof an external chat is attached.
- **Activity:** file edits, commands, jobs, checkpoints and relevant collaboration events. Work groups consecutive source-inspection receipts only within the same recorded session/workspace and time window; it hides routine polling. Expand a group to inspect its original receipts. Related jobs and calls are deduplicated only when an exact execution log ID matches; no guessed operation membership. Search opens on demand; a single menu selects activity kind and date range. This launch is the default; older retained history is available via the menu or Older. Running jobs, blocked tasks and submitted proposals remain visible outside the date window. Older adds up to four additional 100-record pages per applicable source; retention and the source caps still apply. Latest jumps to the newest activity after scrolling away. Active jobs are included independently of the history window.
- **Inspector:** click a row to inspect its exact edit, command, job or proposal. At wide sizes a resizable inspector sits beside the timeline; narrow windows show it in the work area with a close control. The selected diff or log opens directly without a redundant inner list. The detailed journal and history browsers are available via the activity toolbar and command palette.
- **Import downloaded files:** the overflow menu lets the owner select local files and a workspace-relative destination. Each file is verified and journaled; collisions are refused. See [binary artifact transfer](ARTIFACT_TRANSFER.md).
- **Steering and terminal:** optional actions at the bottom. Direct-session steering saves a note only to the matching local session; delivery is not confirmed, and an unrelated direct session cannot be steered from the viewed project. Named agents receive board instructions on their next supported read. The terminal opens the supervised console in the same inspector. No always-visible composer or terminal is required.
- **Collaboration:** team controls appear when relevant; the overflow menu always permits team/room management. Messages, task board, pins, agent permissions and exact-commit review remain available on demand, including the existing optional split message viewer. No room selector consumes daily toolbar space. Popup menus remain alive through WinForms close/click dispatch and are replaced on the next invocation.
- **Safety:** explicit owner approval and decline remain visible when required. Paused writes and public access state stay in the header. Historical failures remain accessible through filters instead of permanent dashboard warnings. Clearing/filtering a view does not erase evidence, undo snapshots or logs.

The timeline and inspection controls reuse the same underlying database and verified actions as the CLI. Normal refreshes do not fetch session history or message acknowledgments unless their respective inspector is open. The snapshot is bounded and refreshed by events with a slow fallback. Direct and local calls share the default local session; the UI labels them accordingly rather than fabricating an individual chat identity.

### Contextual tools

- **Changes / review:** exact before/after comparison when available, otherwise labeled before-versus-current preview; bounded diff pages, split mode, hash-checked undo with confirmation, private candidate review and integration gates. Artifact imports/uploads show recorded file details and before/after hashes instead of requesting a text diff; other unavailable comparisons also hide diff controls. File undo remains hash-checked.
- **History:** detailed calls, jobs, failures, sessions and checkpoints. Retained logs load on selection. Running jobs can be canceled. Direct-call log locators remain bounded in memory and are not restored on restart; job log references are durable.
- **Console:** supervised commands, history, presets, stop, clear visible output and full retained logs.
- **Team / tasks / messages:** existing durable board state, claim/role controls, private instructions and acknowledgments; reachable without a permanent navigation page.
- **Projects / settings:** trust management, Git status, default project, deferred trust removal, connection settings, autonomy, themes, retention and AI tool efficiency preferences.

### Shell commands for team agents

For team (collaborative) invitations, the Director can use `run_command` by default, subject to the owner's host autonomy (Allow commands, Allow shell scripts). Workers and QA are denied until the Director approves the shell capability for that agent with `agent_policy` (`allowShell: true`). The owner can always block shell but cannot grant it. Reviewers remain read-only. Direct Git mutations on the shared checkout remain owner-only; agents commit inside private candidates.

`create_directory` is not available to collaborative agents because it is not journaled. `create_file` creates any missing parent folders. Command side effects are logged but not journaled, so agents are told to use the journaled edit tools (`create_file`, `replace_range`, `apply_patch`, `delete_file`, `rename_file`) and to run mutating or experimental commands inside their candidate.

### Keyboard shortcuts

- Ctrl+K: command palette (pages, actions, agents, workspaces).
- Ctrl+1 to Ctrl+9 and Ctrl+,: Home, Chat, Tasks, Changes, Candidates, Console, Activity, Team, Workspaces, Settings.
- Ctrl+I or Ctrl+Shift+I (or Ctrl+Alt+I): copy a team or solo invitation.
- Ctrl+Shift+K: all connection options.
- Ctrl+N, Ctrl+`, Ctrl+Shift+P, Ctrl+B: new task, console, pause/resume writes, return to activity. Escape closes an inspector except when the console handles cancellation.
- Ctrl+R or F5: refresh. F1: shortcut list.

### Interaction conventions

- Each view has one primary (blue) action. Green means approve, complete, or integrate. Red means destructive. Amber means high impact.
- Every control has a tooltip. Unavailable actions are never dead: hovering or clicking explains why in a tooltip, balloon, and the status bar.
- Destructive confirmations show a warning icon and never accept on Enter.
- New session and direct steering operate on the local default session, not a named agent's identity; steering checks the session workspace. Read output opens job logs and recent direct-call execution logs. Direct-call locators are bounded in memory and are not restored on restart.
- Port, job/read limits, timeouts, log and request limits are staged in a separate next-launch record and applied under the exclusive portable lease. Changes never restart an active host. If startup fails, the desktop offers a recovery settings dialog.

## Implemented surfaces

- Workspaces: trusted roots, selection and switching.
- Chat: durable rooms, public and private messages, independent split panes, pins and acknowledgements.
- Team: durable identities, Director appointment, worker/reviewer/QA roles, capability restrictions, revocation and resume invitations.
- Tasks: creation, assignment, revision, completion and blocking with evidence; optional enforced file-tool scope to current claimed task leases.
- Changes: recorded edits, hash-bound undo preview, compatible multi-hunk selective reversal, paired rename reversal, bounded diff hunks, line pages and split line numbers.
- Candidates: isolated worktrees, exact-commit proposals, independent review/QA gates, local owner approval, inverse proposals and verified archival of integrated clean worktrees.
- Activity: workspace-filtered jobs, tool calls, sessions and Git checkpoints. List views avoid fetching full job payloads; dirty events refresh the snapshot with a 30-second fallback.
- Settings: connection invitations, public sharing/revocation, persisted autonomy and Graphite Blue, Deep Violet, Slate Mono and Light appearance presets. A theme change applies on next launch; it does not restart active work. Windows reduced-motion preferences are respected.

Owner restrictions are ceilings; Directors can impose additional restrictions but cannot override the owner. Remote identity is checked at invocation and publication boundaries. New calls can be paused; existing commands may finish. File tools enforce trusted roots, but trusted build commands are not an OS sandbox.

Agents may call agent_resume for bounded continuation context and agent_policy to inspect applicable capabilities. Directors can change another agent's restriction layer using its current policy revision. HTTP clients can opt into compact unread-message notices using X-RAMCA-Notifications: 1; named agent_call also supports compact notifications. Acknowledge board events with board_ack. RAMCA cannot wake an inactive external chat.

See [Named collaboration](COLLABORATION.md) for workflows and [Release qualification](RELEASE_QUALIFICATION.md) for current evidence and remaining boundaries.

## Verification

    dotnet test tests/LocalIdeBridge.Tests/LocalIdeBridge.Tests.csproj -c Release
    RAMCA.exe --smoke-test PATH_TO_NEW_DISPOSABLE_DIRECTORY graphite

The smoke test starts an isolated host, exercises activity-first exact edit inspection and inspection groups, renders the compact window and contextual surfaces, exercises authenticated board/edit operations, approval handlers and owner undo, and captures fixture screenshots and a short resource sample. Other theme presets can be checked independently using new disposable directories. It does not attach to the user's active host.

December 8, 2026 validation: Windows desktop build with warnings as errors passed; isolated Graphite desktop smoke passed, including exact timeline edit inspection, expandable inspection receipts, compact 650 × 480 and default 940 × 720 rendering, owner approvals, authenticated message delivery, verified undo, and automatic log inspection. Full core test suite: 182 passed, 0 failed, 2 environment-dependent skips. Both Windows x64 release executables published. Idle sample: 124.6 MiB working set, 45.4 MiB private bytes, 0.00% of one logical core over 5.01 seconds (short sample, not a comparative benchmark). Other theme presets and the actual external ChatGPT connection were not requalified in this pass.

December 8, 2026 desktop hotfix: corrected popup menu ownership, increased status-bar space and removed excessive margins, simplified search/filter controls, defaulted to this launch, and replaced internal tool labels with readable summaries. Windows warning-as-error desktop build and isolated Graphite smoke passed, including menu close/click/reopen and status text bounds at default and compact sizes. Full core suite was not rerun for this desktop-only change. Actual external-chat reconnection and other reported crashes remain unverified.

## Scope

This is a native release candidate for the supported daily engineering workflow. Pixel-perfect artboard reproduction is intentionally not a release gate. Theme changes require relaunch; listener/resource changes exposed in the desktop require relaunch; advanced TLS, custom tunnel and executable-policy settings remain configuration-file options. Arbitrary semantic dependencies and whole-task atomic undo are not supported. Archival is explicit and refuses dirty or unique work. No OS-level sandbox, universal external-editor atomic compare-and-swap or cross-provider cancellation/wake guarantee is provided. Review independence is based on submitting identity, not complete code authorship provenance.
