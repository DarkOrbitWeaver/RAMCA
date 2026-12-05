# RAMCA Desktop

Native Windows Forms frontend for the existing portable RAMCA host. CLI, HTTP and MCP remain available. The desktop owns its host for the lifetime of the window; do not run two hosts on the same portable state directory.

## Build and run

From the repository root, with the .NET 10 SDK on Windows:

    .\build.ps1

Double-click Build.cmd or run .\\build.ps1. Both executables are installed in the repository's release folder, using the same core and shared per-installation state outside the source tree. Launch release\\RAMCA.exe for desktop use or release\\LocalIdeBridge.exe for CLI. See [Build RAMCA](BUILD.md) for the shared state location and portable-installation options. Close the existing host before switching shells.

## Public access and pause writes

The header's Public control turns temporary public invitations off or on. Turning it off rejects new public authentication, revokes every existing public key, cancels their access scopes, stops the public listener and tunnel, and saves the preference. Turning it back on permits new invitations; it never restores revoked keys. The private ChatGPT tunnel and local owner clients remain separate. Previously completed work cannot be recalled.

The key button beside Public opens the active invitation manager: project, mode or attached agent, expiry, and last admitted request. Last request includes verification and is not proof that an AI chat is connected. Plaintext keys are never shown or recoverable there. Revoke one key without disrupting other invitations.

Pause writes is independent: it refuses new mutating tool calls across the host, while reads and recovery actions (undo and cancellation) remain available. Work already running may finish. It is not a network disconnect.

## First launch and daily use

On a fresh portable home, the native setup wizard asks for a project folder, workspace name, explicit trust, Git-push preference, appearance and listener port (0 for automatic). The optional Check tools dialog probes installed development tools and connection diagnostics without installing them. Existing configurations are retained. Setup and next-launch changes use the same exclusive portable-state lease as the host.

### Layout at a glance

The window has four main areas:

- Header: project selector and project management button, room selector, listener/write status, active public invitations, search, pause/resume, and Connect. Connect opens the direct and invitation options.
- Sidebar: Overview, Chat, Tasks, Changes, Activity, Agents and Settings. Changes opens proposed changes; Activity opens Console; the header opens Projects. Existing keyboard shortcuts and search still reach all ten surfaces. People appear when registered agents exist; collapse to icons with Ctrl+B.
- Approval banner: shown only while an owner decision is pending. It has a countdown, Review & approve (green), and Decline (red). After a declined or expired request it offers Re-enable requests.
- Status bar: a status message with icon, the listener URL (click to copy the MCP endpoint), and counters. Toasts confirm things like copied invitations.

### Pages

- Overview (Home): attention and activity first. Empty team panels and composer are hidden. When there is active work, KPI tiles show active agents, tasks, changes in the last 24 hours, running jobs, errors, and candidates to review. A needs-your-attention list covers paused writes, waiting reviews, blocked tasks, failed jobs, and first-agent onboarding. One live feed shows messages, edits (+/- lines), commands, jobs, tasks, candidates, checkpoints, and errors, with filter chips (All, Messages, Edits, Commands, Tasks, Errors). Agent cards show presence, role, current task, edits, jobs, errors, and recent work, with Message, Permissions, and Resume actions. A quick composer sits at the bottom. Double-click a feed item (or click the arrow) to open it where it lives.
- Chat: conversation list (Everyone plus one private thread per agent) with presence and unread badges. Messages use per-agent name colours, kind tags (decision, blocker, review request, status, steering), day separators, grouping, delivery and acknowledgement receipts, a draft per conversation, and an independent split view.
- Tasks: board with Open, In progress, Blocked, and Done lanes. Cards show owner avatar, lease, and revision. The detail panel offers Assign, Complete (green), Block (red), and More (Reopen, Edit). The task dialog opens on the chosen action and shows only the fields it needs.
- Changes: select any edit to load its numbered, scrollable diff automatically. The first row opens automatically. The viewer prefers verified recorded before/after bytes (including matching historical backups); otherwise it explicitly labels a before-versus-current comparison that may include later changes. Older journal line counts are not treated as verified; the selected row shows verified diff counts when available. Split mode aligns changed rows and scrolls both panes together; very large previews are paged and output limits are disclosed. Refresh is optional. Undo opens a dedicated reversal preview with a separate confirmation and a revalidated hash.
- Proposed changes (under Changes): selecting a submitted proposal automatically loads the exact commit diff. Integration, review gate, proposal details (including reported evidence), Director instructions and archive remain available.
- Console: owner shell for the selected workspace. Commands go through the same supervised `run_command` tool agents use (executable allow-list, host autonomy, timeouts, Job-Object cleanup, logs). It has presets, history (up and down arrows), Stop (Esc), Clear (Ctrl+L), and Full log.
- Activity: selecting a call or job with retained output loads it automatically; Refresh output reloads it, Next page reads more. Selection is retained across refreshes.  All (one timeline), Jobs, Calls, Errors, Sessions, and Git tabs with count badges, formatted details, log paging, and job cancellation. New local session and steering note are under More.
- Agents: avatars, role pills, presence, and a permissions summary. Actions are Message, Permissions, Resume, and More (Change role, Make Director, Revoke access).
- Projects: trusted folders with state pills (Available, Default, Missing, Removal pending). Actions are Open, Git status, Rename, Set default, and More (re-enable requests, remove trust). Remove trust schedules removal on the next desktop launch, after shutdown; it never deletes project data or history.
- Settings: AI tool efficiency provides explicit compatible, text-only and structured-only response preferences and standard/compact tool catalogs.  cards for Connection, Host autonomy (allowed and blocked pills), Appearance (preset buttons, applied on next launch), Listener and resources (staged for next launch), and Diagnostics and tools.

### Shell commands for team agents

For team (collaborative) invitations, the Director can use `run_command` by default, subject to the owner's host autonomy (Allow commands, Allow shell scripts). Workers and QA are denied until the Director approves the shell capability for that agent with `agent_policy` (`allowShell: true`). The owner can always block shell but cannot grant it. Reviewers remain read-only. Direct Git mutations on the shared checkout remain owner-only; agents commit inside private candidates.

`create_directory` is not available to collaborative agents because it is not journaled. `create_file` creates any missing parent folders. Command side effects are logged but not journaled, so agents are told to use the journaled edit tools (`create_file`, `replace_range`, `apply_patch`, `delete_file`, `rename_file`) and to run mutating or experimental commands inside their candidate.

### Keyboard shortcuts

- Ctrl+K: command palette (pages, actions, agents, workspaces).
- Ctrl+1 to Ctrl+9 and Ctrl+,: Home, Chat, Tasks, Changes, Candidates, Console, Activity, Team, Workspaces, Settings.
- Ctrl+I or Ctrl+Shift+I (or Ctrl+Alt+I): copy a team or solo invitation.
- Ctrl+Shift+K: all connection options.
- Ctrl+N, Ctrl+`, Ctrl+Shift+P, Ctrl+B: new task, console, pause/resume writes, toggle sidebar.
- Ctrl+R or F5: refresh. F1: shortcut list.

### Interaction conventions

- Each view has one primary (blue) action. Green means approve, complete, or integrate. Red means destructive. Amber means high impact.
- Every control has a tooltip. Unavailable actions are never dead: hovering or clicking explains why in a tooltip, balloon, and the status bar.
- Destructive confirmations show a warning icon and never accept on Enter.
- New session and Steering note operate on the local default session, not a named agent's identity. Read output opens job logs and recent direct-call execution logs. Direct-call locators are bounded in memory and are not restored on restart.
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

Repeat the smoke test with violet, mono and light, using a new directory each time. Each starts an isolated host, renders ten surfaces (including Home and Console), exercises authenticated board/edit operations, approval handlers and owner undo, and captures fixture screenshots and a short resource sample. It does not attach to the user's active host.

## Scope

This is a native release candidate for the supported daily engineering workflow. Pixel-perfect artboard reproduction is intentionally not a release gate. Theme changes require relaunch; listener/resource changes exposed in the desktop require relaunch; advanced TLS, custom tunnel and executable-policy settings remain configuration-file options. Arbitrary semantic dependencies and whole-task atomic undo are not supported. Archival is explicit and refuses dirty or unique work. No OS-level sandbox, universal external-editor atomic compare-and-swap or cross-provider cancellation/wake guarantee is provided. Review independence is based on submitting identity, not complete code authorship provenance.
