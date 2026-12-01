# Linux tool compatibility inventory

Source inventory of all 71 ToolDefinition names registered by WorkbenchHost at the port baseline. This is an implementation audit, not a passing runtime test. The qualification workflow regenerates the live registry and checks every name against this inventory. No tool was removed from the registry or added to the advertised MCP schema.

| Tool | Linux implementation path / qualification requirement |
| --- | --- |
| `apply_patch` | Shared editing; filesystem, atomic replace, recovery |
| `board_ack` | Shared SQLite / board state |
| `board_handoff` | Shared SQLite / board state |
| `board_invite` | Shared SQLite / board state |
| `board_join` | Shared SQLite / board state |
| `board_pin` | Shared SQLite / board state |
| `board_post` | Shared SQLite / board state |
| `board_sync` | Shared SQLite / board state |
| `board_task` | Shared SQLite / board state |
| `board_wait` | Shared SQLite / board state |
| `board_work` | Shared SQLite / board state |
| `compiler_diagnostics` | Roslyn shared; external compiler via Linux supervisor |
| `create_directory` | Workspace guard / Linux filesystem |
| `create_file` | Workspace guard / atomic file writes |
| `delete_file` | Workspace guard / journal |
| `dependency_inspect` | Shared manifest parsing |
| `dotnet_build` | Linux .NET SDK required for project builds |
| `dotnet_test` | Linux .NET SDK and compatible project tests required |
| `execute_once` | Shared durable operation ledger |
| `filename_search` | Shared bounded search / Linux paths |
| `find_implementations` | Shared Roslyn |
| `find_references` | Shared Roslyn |
| `git_branch` | Native Git; existing owner policy |
| `git_checkpoint` | Native Git |
| `git_commit` | Native Git |
| `git_diff` | Native Git |
| `git_push` | Native Git; existing owner policy |
| `git_stage` | Native Git |
| `git_status` | Native Git |
| `git_worktree` | Native Git; existing owner policy |
| `go_to_definition` | Shared Roslyn |
| `inspect_diff` | Shared journal and diff |
| `inspect_type` | Shared Roslyn |
| `job_cancel` | Shared job ledger; Linux cancellation |
| `job_events` | Shared bounded events |
| `job_list` | Shared job ledger |
| `job_result_slice` | Shared bounded results |
| `job_start` | Shared scheduling; supervised processes |
| `job_status` | Shared job ledger |
| `msbuild_run` | Native dotnet msbuild fallback; Visual Studio MSBuild is Windows-specific |
| `operation_status` | Shared durable operation ledger |
| `preview_edit` | Shared editing and workspace guard |
| `process_diagnostics` | Shared process snapshot; Windows Job Object flag false on Linux |
| `project_context` | Shared manifests/tree plus native Git |
| `project_discover` | Shared manifest discovery |
| `read_context` | Shared conditional reads; Linux path comparisons |
| `read_file` | Workspace guard / Linux paths |
| `read_log` | Shared disk-backed log storage |
| `read_range` | Shared bounded reads |
| `regex_search` | Shared bounded search |
| `rename_file` | Workspace guard / Linux filesystem |
| `replace_range` | Shared edit journal / atomic replace |
| `repo_tree` | Shared bounded traversal / Linux symlink checks |
| `revert_edit` | Linux atomic exchange for tracked recovery |
| `revert_rename` | Shared rename journal |
| `run_command` | Native Bash/sh or approved executable; pidfd group cleanup |
| `session_inspect` | Shared SQLite |
| `session_list` | Shared SQLite |
| `session_switch` | Shared SQLite / invocation workspace |
| `symbol_search` | Shared Roslyn / text fallback |
| `text_search` | Shared bounded search |
| `tool_discover` | Shared live registry |
| `tool_doctor` | Linux executable detection plus network diagnostics |
| `tool_performance` | Shared per-tool timing |
| `tool_read` | Shared live registry |
| `workflow_cancel` | Shared scheduler and Linux process cancellation |
| `workflow_run` | Shared scheduler, bindings, durable checkpoints |
| `workflow_status` | Shared workflow ledger |
| `workspace_list` | Shared trust list / Linux paths |
| `workspace_select` | Shared trust list / Linux paths |
| `workspace_status` | Shared workspace and native Git |

Windows-only project targets, Visual Studio-only build tasks and Windows executables cannot be made Linux-native by RAMCA. Use Linux-compatible tools or run the Windows build on Windows. The existing arbitrary shell is an owner-trusted execution interface, not an OS sandbox. No remote privileged administration or firmware-writing tool is introduced.

Verification status: native process supervisor compiled and tested standalone on generic x86-64 Linux. Full managed compilation, live MCP registry parity, Windows regressions, package smoke test and Bazzite desktop/hardware verification remain pending.
