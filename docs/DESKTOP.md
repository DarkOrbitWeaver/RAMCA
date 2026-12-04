# RAMCA Desktop

Native Windows Forms frontend for the existing portable RAMCA host. CLI, HTTP and MCP remain available. The desktop owns its host for the lifetime of the window; do not run two hosts on the same portable state directory.

## Build and run

From the repository root, with the .NET 10 SDK on Windows:

    dotnet publish src/Ramca.Desktop/Ramca.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/ramca-desktop

Run dist/ramca-desktop/RAMCA.exe. For a separate portable home, use --home PATH. Close the existing host before migrating or sharing its state. Back up the portable directory before upgrading. The desktop project is built explicitly rather than adding a Windows-only project to the cross-platform host solution.

## First launch and daily use

On a fresh portable home, the native setup wizard asks for a project folder, workspace name, explicit trust, Git-push preference, appearance and listener port (0 for automatic). The optional Check tools dialog probes installed development tools and connection diagnostics without installing them. Existing configurations are retained. Setup and next-launch changes use the same exclusive portable-state lease as the host.

### Layout at a glance

| Area | Purpose |
|---|---|
| Header | Context bar **Workspace › Room** (+ new room), live status pills (Online / Writes paused, Git branch, active public keys), **Search** (Ctrl+K command palette), Pause/Resume writes, and the primary **Invite ▾** (team invitation, solo invitation, all connection options). |
| Sidebar | Grouped navigation — *Work*: Home, Chat, Tasks, Changes, Candidates · *Run*: Console, Activity · *Manage*: Team, Workspaces, Settings — with live badges (unread messages, blocked/open tasks, candidates to review, errors or running jobs, active agents) and a **People** list with presence dots. Collapses to icons (Ctrl+B). |
| Approval banner | Appears only when an owner decision is pending, with a countdown, **Review & approve** (green) and **Decline** (red). After a declined/expired request it offers **Re-enable requests**. |
| Status bar | Toned status message with icon, listener URL (click to copy the MCP endpoint) and counters. Toasts confirm important results such as copied invitations. |

### Pages

- **Home** — mission control. KPI tiles (agents active, tasks, changes in 24 h, running jobs, errors, candidates to review), a *needs your attention* list (paused writes, reviews waiting, blocked tasks, failed jobs, first-agent onboarding), one **unified live feed** of messages, edits (+/− lines), commands, jobs, tasks, candidates, checkpoints and errors with filter chips (All · Messages · Edits · Commands · Tasks · Errors), collapsible real-time **agent cards** (presence, role, current task, edits, jobs, errors, recent work, Message / Permissions / Resume), and a quick composer. Double-click (or click ›) any feed item to open it where it lives.
- **Chat** — conversation list (Everyone + one private thread per agent) with presence and unread badges; consistent per-agent name colours, kind tags (decision, blocker, review request, status, steering), day separators, grouped messages, delivery/acknowledgement receipts, draft per conversation, independent split view.
- **Tasks** — board with Open / In progress / Blocked / Done lanes and task cards (owner avatar, lease, revision). The detail panel offers Assign…, Complete… (green), Block… (red) and More (Reopen, Edit). The task dialog opens on the chosen action and shows only the fields it needs.
- **Changes** — journal filter (All / Live / Reverted) and search, file-operation icons, coloured +/− counts, unified or split diff with hunk navigation, and hash-verified undo with an exact preview.
- **Candidates** — state pills, exact submitted diff, Integrate… (owner approval), Ask Director, Review gate…, and archive under More.
- **Console** — owner shell for the selected workspace. Commands run through the same supervised `run_command` tool agents use (executable allow-list, host autonomy, timeouts, Job-Object cleanup, logs). Presets, history (↑/↓), Stop (Esc), Clear (Ctrl+L) and Full log.
- **Activity** — **All** (one unified timeline), Jobs, Calls, Errors, Sessions and Git tabs with count badges, formatted details, log paging and job cancellation. New local session and steering note live under More.
- **Team** — avatars, role pills, presence, permissions summary; Message, Permissions, Resume, and More (Change role…, Make Director, Revoke access…).
- **Workspaces** — trusted folders with state pills (Available, Default, Missing, Removal pending); Open, Git status, Rename, Set default, and More (re-enable requests, remove trust). Remove trust schedules removal on the next desktop launch, after shutdown; it never deletes project data or history.
- **Settings** — cards for Connection, Host autonomy (allowed/blocked pills), Appearance (preset buttons, applied on next launch), Listener & resources (staged for next launch) and Diagnostics & tools.

### Shell commands for team agents

Team (collaborative) invitations: the Director can use `run_command` by default, subject to the owner's host autonomy (*Allow commands*, *Allow shell scripts*). Workers and QA are denied until the Director approves the shell capability for that agent with `agent_policy` (`allowShell: true`); the owner can always block shell but cannot grant it. Reviewers remain read-only. Direct Git mutations on the shared checkout remain owner-only; agents commit inside private candidates. `create_directory` is not available to collaborative agents because it is not journaled; `create_file` creates any missing parent folders. Command side effects are logged but not journaled, so agents are instructed to use the journaled edit tools (`create_file`, `replace_range`, `apply_patch`, `delete_file`, `rename_file`) and to run mutating or experimental commands inside their candidate.

### Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+K | Command palette (pages, actions, agents, workspaces) |
| Ctrl+1 … Ctrl+9, Ctrl+, | Home, Chat, Tasks, Changes, Candidates, Console, Activity, Team, Workspaces, Settings |
| Ctrl+I / Ctrl+Shift+I (or Ctrl+Alt+I) | Copy a team / solo invitation |
| Ctrl+Shift+K | All connection options |
| Ctrl+N · Ctrl+` · Ctrl+Shift+P · Ctrl+B | New task · Console · Pause/resume writes · Toggle sidebar |
| Ctrl+R / F5 · F1 | Refresh · Shortcut list |

### Interaction conventions

- One primary (blue) action per view; green = approve/complete/integrate; red = destructive; amber = high impact.
- Every control has a tooltip. Unavailable actions are never dead: hovering or clicking explains why (tooltip, balloon and status bar).
- Destructive confirmations show a warning icon and never accept on Enter.
- New session and Steering note operate on the local default session, not a named agent's identity. Read output opens job logs and recent direct-call execution logs; direct-call locators are bounded in memory and are not restored on restart.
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
