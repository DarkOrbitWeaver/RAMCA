# RAMCA Desktop

Native Windows Forms frontend for the existing portable RAMCA host. The CLI and HTTP/MCP protocols remain available. The desktop owns its host for the lifetime of its window; do not run two hosts on the same portable state directory.

## Build and run

From the repository root, with the .NET 10 SDK:

    dotnet publish src/Ramca.Desktop/Ramca.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/ramca-desktop

Run dist/ramca-desktop/RAMCA.exe. For a separate portable home, use --home PATH. Close the existing host before migrating or sharing its state. Keep a backup before upgrading.

## Implemented surfaces

- Workspaces: trusted roots, selection and switching.
- Chat: durable rooms, public and private messages, independent split panes, pins and acknowledgements.
- Team: durable agent identities, Director appointment, capability restrictions, revocation and resume invitations.
- Tasks: creation, assignments, revision, completion and blocking with evidence.
- Changes: recorded edits, diff inspection, hash-bound undo preview, paired rename reversal.
- Candidates: isolated worktrees, proposals, immutable commit review and owner-approved integration.
- Activity: jobs, tool calls, sessions and Git checkpoints.
- Settings: connection invitations, public sharing/revocation and persisted host autonomy controls.

Owner restrictions are ceilings; Directors can impose additional capability restrictions but cannot override the owner. Remote collaborator identity is checked at invocation and publication boundaries. New calls can be paused; existing commands may finish. File tools enforce trusted roots, but trusted build commands are not an OS sandbox.

Agents may call agent_resume for bounded continuation context and agent_policy to inspect applicable capabilities. Directors can change another agent's restriction layer using its current policy revision. HTTP clients can opt in to compact unread-message notices using X-RAMCA-Notifications: 1 and acknowledge events with board_ack. An inactive external chat cannot be forced to resume by RAMCA.

## Verification

    dotnet test tests/LocalIdeBridge.Tests/LocalIdeBridge.Tests.csproj -c Release
    RAMCA.exe --smoke-test PATH_TO_NEW_DISPOSABLE_DIRECTORY

The smoke test starts an isolated host, renders all eight surfaces and exercises authenticated board and edit operations, approval handlers and owner undo. The directory must not already exist.

Release verification: 156 passed, 0 failed, 2 skipped (optional real tunnel and symlink creation requiring unavailable Windows privilege). Windows junction confinement was tested separately. Native Release build: zero compiler warnings/errors. Published executable smoke: exit 0.

## Remaining qualification

The desktop is a working implementation, not a claim of pixel-perfect parity with every design artboard. Theme presets, advanced diff UX, path/task-specific delegation, reviewer hierarchies, candidate cleanup and full dependency-aware undo are not complete. Listener/resource changes still require config/restart. No production-wide OS sandbox, external-editor atomic compare-and-swap, or cross-provider cancellation guarantee is provided. Real provider sessions and resource consumption require broader qualification.
