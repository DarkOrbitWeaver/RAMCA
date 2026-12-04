# RAMCA Desktop

Native Windows Forms frontend for the existing portable RAMCA host. CLI, HTTP and MCP remain available. The desktop owns its host for the lifetime of the window; do not run two hosts on the same portable state directory.

## Build and run

From the repository root, with the .NET 10 SDK on Windows:

    dotnet publish src/Ramca.Desktop/Ramca.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/ramca-desktop

Run dist/ramca-desktop/RAMCA.exe. For a separate portable home, use --home PATH. Close the existing host before migrating or sharing its state. Back up the portable directory before upgrading. The desktop project is built explicitly rather than adding a Windows-only project to the cross-platform host solution.

## First launch and daily use

On a fresh portable home, the native setup wizard asks for a project folder, workspace name, explicit trust, Git-push preference, appearance and listener port (0 for automatic). The optional Check tools dialog probes installed development tools and connection diagnostics without installing them. Existing configurations are retained. Setup and next-launch changes use the same exclusive portable-state lease as the host.

- **Copy invite** or Ctrl+I creates and verifies an account-free collaborative HTTPS invitation for the selected workspace and room. Ctrl+Alt+I creates a solo invitation. Connect opens the additional connection controls.
- Connect also configures the optional existing OpenAI private tunnel using its ID and masked runtime-key input, copies the actual bound MCP endpoint, rotates owner credentials, and disables the private profile. Public invitations need no OpenAI account.
- Workspaces can be added, renamed, selected and made the next default. Remove trust schedules removal on the next desktop launch, after shutdown; it never deletes project data or history. Active candidates or pending edit recovery defer removal. Trust through another registered parent remains effective.
- After a declined or expired workspace approval, use Re-enable requests. Every subsequent request still needs explicit approval.
- Activity includes Jobs, Calls, Sessions, Git and Errors. New session and Steering note operate on the local default session, not a named agent's identity. Read output opens job logs and recent direct-call execution logs; direct-call locators are bounded in memory and are not restored on restart.
- Settings includes host autonomy, appearance, diagnostics, and Listener and resources. Port, job/read limits, timeouts, log and request limits are staged in a separate next-launch record and applied under the exclusive portable lease. Changes never restart an active host. If startup fails, the desktop offers a recovery settings dialog.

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

Repeat the smoke test with violet, mono and light, using a new directory each time. Each starts an isolated host, renders eight surfaces, exercises authenticated board/edit operations, approval handlers and owner undo, and captures fixture screenshots and a short resource sample. It does not attach to the user's active host.

## Scope

This is a native release candidate for the supported daily engineering workflow. Pixel-perfect artboard reproduction is intentionally not a release gate. Theme changes require relaunch; listener/resource changes exposed in the desktop require relaunch; advanced TLS, custom tunnel and executable-policy settings remain configuration-file options. Arbitrary semantic dependencies and whole-task atomic undo are not supported. Archival is explicit and refuses dirty or unique work. No OS-level sandbox, universal external-editor atomic compare-and-swap or cross-provider cancellation/wake guarantee is provided. Review independence is based on submitting identity, not complete code authorship provenance.
