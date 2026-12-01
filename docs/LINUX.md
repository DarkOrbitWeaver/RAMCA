# RAMCA on Bazzite KDE (port candidate)

**Not a qualified release yet.** Only use the archive after Linux and Windows qualification succeeds. Do not expose an unqualified development build to the internet.

## Portable setup

1. Open the linux-port GitHub Actions qualification run and download the RAMCA-linux-x64 artifact after a successful run.
2. Verify the included SHA-256 checksum, extract the tar.gz into a user-owned directory (for example ~/Applications/RAMCA), and keep the entire folder together.
3. Run ./launch.sh in Konsole. If necessary: chmod +x LocalIdeBridge ramca-supervise launch.sh.
4. Select the workspace and connection mode in the existing wizard. Press E for endpoint, K for credential, I for connection instructions, Q to quit.

Optional KDE menu shortcut: run ./install-desktop.sh from the extracted folder. It installs only a user-local desktop entry.

No SDK, package layering, system service, root account, SELinux changes or Secure Boot changes are needed to launch the published host. Development tools are optional and detected by doctor. Bazzite's /home alias is checked against canonical protected paths.

## Connection

For the existing custom MCP connection use the same authenticated /mcp endpoint contract. Cloudflare quick tunnels use the official executable in tools/ or on PATH. If missing on Linux x64, selecting Cloudflare tunnel mode downloads the pinned official 2026.11.2 Linux amd64 binary into tools/ and verifies SHA-256 before launch. Quick tunnel URLs are ephemeral; an existing custom connector may need its endpoint updated after restarting. The private OpenAI tunnel is preferable when a stable existing ChatGPT connection is available. Do not expose an unprotected listener. For the private OpenAI tunnel, use C or connect-chatgpt. The x64 Linux client is downloaded on demand from the same pinned official v0.0.21 release as Windows and verified against the published SHA-256 before extraction. If download is unavailable, put the official executable in tools/tunnel-client/tunnel-client and make it executable. Reconnect using the existing tunnel ID; do not copy runtime API keys into chat.

Clipboard uses wl-copy under Wayland or xclip under X11 when installed. If unavailable, I saves instructions under data/ and E shows the endpoint; K identifies the local secret file. Keep credentials private.

## Windows settings migration

On Windows, use LocalIdeBridge.exe config export to create an export JSON. On Linux, before first setup, run ./launch.sh config import-settings /path/to/export.json. Only non-path preferences (retention, resources, TUI and MCP integration preferences) are imported. Select a new trusted Linux workspace and configure connectivity again. Authorization, executable lists, endpoints, TLS and all credentials remain fresh defaults. Do not copy data/state.db, old sessions, private keys, TLS certificates, Windows workspace paths or portable executables into the Linux release. The secret can be copied locally and updated in your existing client connection.

## Linux administration

Ordinary trusted shell commands run under your desktop user. Diagnose Bazzite via rpm-ostree status, bootc status where available, flatpak list, distrobox list, toolbox list, journalctl --user, systemctl --user, lsusb, udevadm info, wpctl status, pactl info and nvidia-smi, as appropriate. Wine and Bottles configuration is user-level. Tools report missing executables rather than installing anything automatically.

Native agent commands inherit Linux no_new_privs: setuid, setgid and file-capability elevation is blocked even when a command invokes another executable. Direct elevation commands are also denied. For a narrow local administrative action, run ./launch.sh admin reload-udev in a normal terminal, review the exact fixed operation and authenticate through polkit. This only reloads existing udev rules; it does not create rules or write to hardware. There is no general privileged command endpoint. Other privileged changes require separately reviewed owner action using the distribution's sudo/polkit workflow. Arbitrary trusted code remains capable of interacting with already-authorized user services and devices; this is not an OS sandbox. Do not grant broad hidraw access, flash firmware, disable SELinux or use passwordless sudo for RAMCA.

## Known limits

The Linux child launcher uses a kernel pidfd and process group, not a privileged service. A Linux subreaper also adopts and terminates ordinary descendants that detach into another session/process group. Programs delegated to independent system services, privileged processes, hostile code and uninterruptible kernel waits are outside the process-lifetime guarantee. Linux child memory limits are not equivalent to Windows Job Object limits. Linux rollback exchange requires a filesystem supporting renameat2(RENAME_EXCHANGE); failure retains recovery evidence. Bazzite KDE, real client reconnection and hardware remain unverified.

Full tool coverage: [LINUX_TOOL_COMPATIBILITY.md](LINUX_TOOL_COMPATIBILITY.md).

## Native evidence

Standalone generic x86-64 Linux test: cc with -O2 -Wall -Wextra -Werror succeeded. Normal exit, SIGTERM cancellation and SIGKILL of the host each reaped a child launched with setsid. Across 100 launches of /bin/true for each case, median elapsed time was 0.678 ms direct versus 1.325 ms supervised (Python subprocess timing, one container, not MCP latency). Managed compilation, real Bazzite and Windows qualification are not established by this measurement.

## Build fallback

If GitHub Actions is unavailable, a developer may run bash scripts/build-linux.sh from a source checkout in a Linux development environment with the .NET 10 SDK, a C compiler, Git and Python 3. On Bazzite, use a development container (such as Toolbox or Distrobox) rather than layering SDK packages onto the host. The script runs Linux tests, publishes the self-contained application, checks the complete registry and published MCP smoke test, then archives the result. It is not required for running a successful release archive. It does not qualify Windows or real Bazzite desktop/hardware behavior.

### Files and privilege boundary

The Linux file tools reject special files (named pipes, sockets and device nodes), all symlinks inside the workspace and multiply-linked regular files. Use ordinary source files for tool-managed editing. Trusted ancestor aliases are pinned when the owner adds a workspace, so an alias retarget requires local re-trust. Ordinary shell access remains owner-trusted rather than sandboxed; it can still read or modify user-owned resources and contact user-authorized services. Some container or sandbox utilities that require setuid helpers may refuse to run under no_new_privs; use the normal local launcher for those cases rather than disabling the privilege boundary.

### Locally authorized USB rule workflow

For a future explicitly approved USB permission change, use ./launch.sh admin edit-usb-rule <vendor> <product> with exactly four hexadecimal digits each. The command displays the fixed per-device filename, requires typed local confirmation and invokes sudoedit through the distribution's authorization policy. The owner reviews the actual rule in their editor; RAMCA does not grant permissions automatically. Reload existing rules separately using ./launch.sh admin reload-udev. Neither action is registered over MCP. No peripheral configuration or firmware writes are performed during this port. Once the owner grants device permissions to their account, ordinary same-user code may be able to access those devices; RAMCA is not a HID sandbox.

### Live workspace selection

Press W in the interactive supervisor. Select an existing trusted workspace by number, paste a folder path, or use S to scan one directory for up to 60 visible subfolders. New folders are validated and saved locally without restarting the listener. Unpinned chats follow the supervisor selection on their next call; explicitly selected chat workspaces and in-flight operations keep their own workspace. New installations allow Git pushes unless local or repository policy denies them. Existing configurations retain their explicit policy.
