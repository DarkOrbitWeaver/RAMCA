using System.Diagnostics;
using System.Text;
using LocalIdeBridge.Core;
using LocalIdeBridge.Execution;
using LocalIdeBridge.Tools;

namespace LocalIdeBridge.Protocols;

/// <summary>
/// Generates concise AI-readable connection instructions (excluding secrets by default),
/// verified client configuration templates, and Windows/cross-platform clipboard operations.
/// </summary>
public sealed class ConnectionInstructions
{
    private readonly PortablePaths _paths;
    private readonly AppConfig _config;
    private readonly WorkspaceGuard _guard;
    private readonly ToolRegistry _registry;
    private readonly TunnelManager _tunnel;

    public ConnectionInstructions(
        PortablePaths paths,
        AppConfig config,
        WorkspaceGuard guard,
        ToolRegistry registry,
        TunnelManager tunnel)
    {
        _paths = paths;
        _config = config;
        _guard = guard;
        _registry = registry;
        _tunnel = tunnel;
    }

    public string GetEffectiveBaseUrl()
        => _tunnel.ActiveTunnelEndpoint ?? _config.GetEffectiveBaseUrl();

    public string GetMcpEndpoint()
        => $"{GetEffectiveBaseUrl()}/mcp";

    /// <summary>
    /// Builds concise AI-readable connection instructions. Never embeds the secret credential.
    /// </summary>
    public string BuildAgentInstructions()
    {
        var effective = GetEffectiveBaseUrl();
        var baseUrl = Uri.TryCreate(effective, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" ? effective : _config.GetEffectiveBaseUrl();
        var mcpUrl = $"{baseUrl}/mcp";
        var ws = _guard.ActiveWorkspace ?? "(none)";
 
        var sb = new StringBuilder();
        sb.AppendLine("# LocalIdeBridge — AI Agent Connection Instructions");
        sb.AppendLine();
        sb.AppendLine("## Purpose");
        sb.AppendLine("LocalIdeBridge exposes authenticated software-engineering tools inside a trusted workspace on the user's Windows PC (file search, Roslyn C# semantic intelligence, atomic editing/unified-diff patching, dotnet/MSBuild builds, TRX test execution, local Git operations, async jobs, and DAG workflows).");
        sb.AppendLine();
        sb.AppendLine("## Endpoints & Protocols");
        sb.AppendLine($"- **Primary (MCP Streamable HTTP):** `{mcpUrl}`");
        sb.AppendLine($"- **Secondary (JSON HTTP/HTTPS API):** `{baseUrl}/api/v1`");
        sb.AppendLine($"- **OpenAPI 3.1 Schema:** `{baseUrl}/openapi.json`");
        sb.AppendLine($"- **CLI Client (shell-capable agents):** `LocalIdeBridge cli --endpoint {baseUrl} <command>`");
        sb.AppendLine($"- **Supervisor workspace (not a chat binding):** `{ws}`");
        sb.AppendLine("- Assign this chat one alias from workspace_list. Include workspace on every project tool call when multiple folders are trusted; jobs and workflows inherit the outer workspace.");
        sb.AppendLine();
        sb.AppendLine("## Authentication");
        sb.AppendLine("- Send header `Authorization: Bearer <LOCALIDEBRIDGE_KEY>` (or `X-LocalIdeBridge-Key: <LOCALIDEBRIDGE_KEY>`) on every request.");
        sb.AppendLine("- The secret key is intentionally omitted from these instructions; obtain it via **Copy Key** and store it in your client's secret/env configuration.");
        sb.AppendLine();
        sb.AppendLine("## Tool Discovery & Quick Verification");
        sb.AppendLine("1. **Discover tools:** MCP `tools/list`; use `tool_discover` for specialist schemas, `tool_read` for specialist reads, and `execute_once` for mutations. HTTP and CLI can list the full catalog.");
        sb.AppendLine("2. **Orient once:** Prefer `project_context`; use focused search and `read_context` to batch related source. Reuse known hashes and read only changed or missing ranges.");
        sb.AppendLine("3. **Work in batches:** Use `workflow_run` with selected `returnPointers` for independent reads and dependent actions. Guard edits with versions. Verify proportionately to risk; do not run the full suite after every small edit.");
        sb.AppendLine();
        sb.AppendLine("## Asynchronous Jobs & Logs");
        sb.AppendLine("- For long builds, test suites, or workflows, call `job_start` with `{ \"tool\": \"dotnet_test\", \"arguments\": {} }`.");
        sb.AppendLine("- Wait with `job_events` (`afterEventId`, `waitMs:25000`, `waitForTerminal:true`, `includeResult:true`); avoid repeated status polls. Cancel with `job_cancel`.");
        sb.AppendLine("- Command outputs return concise excerpts plus `executionId`; call `read_log` with `{ \"execId\": \"...\", \"startLine\": 1, \"maxLines\": 150 }` for full paginated output.");
        sb.AppendLine();
        sb.AppendLine($"## Catalog ({_registry.All.Count} registered tools)");
        sb.AppendLine("Use the live catalog; do not paste schemas or repeat discovery unnecessarily.");
        sb.AppendLine();
        sb.AppendLine("## Important Limitations");
        sb.AppendLine("- Pasting these instructions alone does **not** grant tool access to a chat website; your AI client must natively support custom MCP servers, authenticated HTTP calls, or shell access with a network route to the endpoint.");
        sb.AppendLine("- File operations are strictly confined to trusted workspaces (traversal, junctions, and external symlinks are rejected).");
        sb.AppendLine("- Local Git commits and git_push work unattended by default; explicit host or repository push denial is respected.");
        sb.AppendLine("- The listener runs only while LocalIdeBridge is open; closing it stops the server and terminates all owned child processes.");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Contains a temporary secret; copy directly to the clipboard, never persist or log.</summary>
    public static string BuildUniversalInstructions(string endpoint, string workspace, string key, DateTimeOffset expiresUtc, bool collaborative = false, IReadOnlyList<string>? authorizedWorkspaces = null, int teamSeats = 0)
    {
        bool multi = authorizedWorkspaces is { Count: > 1 };
        string scope = multi ? "Authorized workspaces:\n" + string.Join("\n", authorizedWorkspaces!) : "Authorized workspace: " + workspace;
        string routing = multi
            ? "Call workspace_list to discover authorized aliases. Include workspace on every project, job, workflow, operation and log call (or X-RAMCA-Workspace). Nested arguments inherit the outer workspace. Never switch the host default."
            : "Workspace is pinned by the temporary key; omit workspace, or use the exact authorized workspace above.";
        string exampleArgs = multi ? "{\"workspace\":\"<AUTHORIZED_ALIAS>\"}" : "{}";
        string modeInstructions;
        if (collaborative)
        {
            modeInstructions = """
                COLLABORATIVE MODE: first call agent_join with a unique username (e.g. CLAUDE, QWEN, AGENT123).
                If replacing your previous chat, use its agentId and private resumeCredential, or a one-use board invitation.
                Save your new resume credential privately.
                Your bearer key supplies your authenticated board identity.
                BEFORE project_context or engineering work, call board_sync with includeSnapshot=true. Read the actual agent roster, your assigned role, current tasks, pins and messages; continue through relevant event/task pages. On resumption, recover your durable work with agent_resume.
                Introduce yourself using board_post (kind=status, stable requestId): assigned name/role, goal, intended work area or candidate, and what you need from peers. Do not include credentials. Acknowledge processed events with board_ack.
                If peers are already present, contact them, check their claims and agree scope before editing. Refresh the board when redirected, before taking overlapping work and before submitting results. Avoid duplicating an existing task; coordinate via the shared room or targetAgentId for a direct message.
                Director is a coordination role, not proof of superior judgment. Respect valid owner instructions, permissions and task boundaries. Challenge a bad plan or unsafe instruction with concise evidence and a better alternative; you may decline that instruction, report a blocker or request owner review. Never bypass enforced restrictions, impersonate, seize another agent's task, or retaliate. If peers disagree, pause the contested shared edit; continue independent authorized work or compare private candidates. The owner resolves deadlocks and role changes.
                Directors must hear objections, explain decisions, delegate disjoint work, and escalate unresolved conflicts to the owner rather than silencing peers. A director may inspect/set agent_policy restrictions and agent_role within owner ceilings.
                Use X-RAMCA-Notifications: 1 on HTTP calls to receive compact unread-event hints; use board_sync, board_post, board_ack and board_wait (up to 20 seconds).
                Board messages: lead with the actual decision, question, blocker or result. Use short paragraphs/bullets and explicit next actions; put lengthy logs, code and evidence in referenced files or execution IDs. One clear message per topic; post substantial updates, not chatter.
                For proposals use candidate_reviews and candidate_decide with exact commit and evidence.
                Only independent authorized reviewers may approve; local owner approval is mandatory.
                Stay engaged while useful work remains and your client permits it.
                Do not spin on empty polls or pretend to be active after the chat ends.
                All source edits require exact version hashes.
                Use agent_history and revert_edit for your own changes.
                For competing A/B branches or parallel independent experiments, do not edit the shared checkout. Each participant creates its own candidate. Discarding an AI answer does not roll back external changes.
                For isolated experiments call candidate_create, then send X-RAMCA-Candidate with the returned ID on engineering calls (omit that header for board and review calls).
                Commit within the private worktree, then candidate_submit with test evidence.
                Coordinator can review or combine submitted candidates, prepare a private inverse of integrated work with candidate_create undoCandidateId, and request candidate_integrate; only local owner approval can fast-forward clean main.
                Shell: the Director may run run_command (PowerShell script with useShell=true, or an approved executable with arguments).
                Workers and QA need the Director's explicit approval first; reviewers are read-only.
                The owner's host autonomy is a separate ceiling.
                Prefer the journaled edit tools (create_file, replace_range, apply_patch, delete_file, rename_file) so the owner can undo your work; command output is logged, but file changes made by a command are NOT journaled or undoable.
                Run mutating or experimental commands inside your private candidate (X-RAMCA-Candidate).
                Direct Git mutations on the shared checkout remain owner-only; commit inside a candidate.
                Build, test and run only trusted code.
                """;
        }
        else
        {
            modeInstructions = "SOLO MODE: call workspace_list, then project_context for the intended authorized workspace. Coordinate with the owner if other agents are active.";
        }

        if (teamSeats > 0)
        {
            modeInstructions = """
                TEAM ENROLLMENT: this shared invitation is NOT your agent identity. It has a limited number of seats.
                EACH independent chat, A/B branch, and subagent that will act on RAMCA must enroll separately.
                Never reuse a parent or sibling's private key or nonce; use the original team invitation instead.
                Before any project call, generate and privately retain a random 64-hex-character enrollmentNonce
                (for example Python secrets.token_hex(32)). POST agent_join with username and enrollmentNonce.
                Read data.accessKey, data.agent.id, data.agent.name and data.resumeCredential from the successful response.
                RAMCA may assign a unique display name if another agent requested the same name. Use the assigned identity.
                Switch Authorization to YOUR returned accessKey on every subsequent request. Never share it, the nonce, or the resume credential with teammates or the board.
                If enrollment's reply is lost, retry the exact original enrollment request with the SAME nonce.
                In a replacement chat, resume your existing identity using agentId and resumeCredential with a NEW nonce; a name alone never proves identity.
                Save these credentials in private durable client state if available. If unavailable, ask the owner for a one-use resume invitation rather than guessing credentials or impersonating someone.
                """ + "\n" + modeInstructions.Replace("first call agent_join with a unique username", "use your enrolled identity").Replace(" (e.g. CLAUDE, QWEN, AGENT123)", "");
        }
        string keyLabel = teamSeats > 0 ? $"Team enrollment key ({teamSeats} seats)" : "Temporary access key";
        string exampleTool = teamSeats > 0 ? "agent_join" : "project_context";
        if (teamSeats > 0) exampleArgs = "{\"username\":\"YOUR_UNIQUE_NAME\",\"enrollmentNonce\":\"YOUR_PRIVATE_64_HEX_NONCE\"}";

        return $$"""
        # RAMCA — Universal AI Agent Connection

        You have an authorized connection to a trusted coding workspace on the user's PC.
        No MCP, plugins, account, local installation, or special client is required. Use ordinary
        authenticated HTTPS requests from your own HTTP, shell, or Python tool.

        Base URL: {{endpoint}}
        HTTP API: {{endpoint}}/api/v1
        Compact tool catalog: GET {{endpoint}}/api/v1/tools (use tool_discover for specialist schemas)
        OpenAPI: GET {{endpoint}}/openapi.json
        {{scope}}
        {{keyLabel}} (keep secret, never echo or put in a URL): {{key}}
        Expires UTC: {{expiresUtc:O}}

        Send Authorization: Bearer <the temporary access key above> with EVERY request.
        For example, using curl (substitute the exact temporary access key above):
        curl -sS -H "Authorization: Bearer <KEY>" "{{endpoint}}/api/v1/info"
        curl -sS -H "Authorization: Bearer <KEY>" "{{endpoint}}/api/v1/tools"
        curl -sS -X POST -H "Authorization: Bearer <KEY>" -H "Content-Type: application/json" -d '{{exampleArgs}}' "{{endpoint}}/api/v1/tools/{{exampleTool}}/invoke"

        Get the portable CLI (one file, Python 3.8+ stdlib only, no pip installs) — EITHER source works:
        curl -fsS -H "Authorization: Bearer <KEY>" "{{endpoint}}/api/v1/client/ramca.py" -o ramca.py   (served by this RAMCA)
        curl -fsS https://raw.githubusercontent.com/DarkOrbitWeaver/RAMCA/main/scripts/ramca.py -o ramca.py   (public GitHub raw, no key, no searching)
        Then configure it with THIS invitation's key — RAMCA auto-configures the CLI token for the session that requested it:
        RAMCA_KEY="<KEY>" python3 ramca.py configure --endpoint "{{endpoint}}"
        Already downloaded ramca.py from an earlier invitation? Do NOT re-download — run only the configure line above to update its key with the new token.
        python3 ramca.py info
        The client keeps the key in ~/.ramca/config.json (mode 0600, outside the workspace); never echo it again.
        Scripting RAMCA from your own code? Shell out to this client — python3 ramca.py call <tool> --json-args '<JSON>' --json — instead of writing a new HTTP client or pasting the key into source; configure already owns the credential.
        Then prefer its short commands over hand-built HTTP — fewer tokens, fewer path errors:
        tools | help <tool> | <tool> key=value ... | read <path> | find <pattern> |
        get <remote> [file] and put <file> <remote> (raw bytes; Base64 never enters your context) |
        run <tool> ... (job + poll) | job list|status|wait|cancel <jobId> | logs <execId> | workspaces |
        --json prints the raw envelope. Exit codes: 0 ok, 2 usage, 3 auth, 4 tool error, 5 network, 6 timeout.

        To invoke ANY authorized core or discovered tool:
        POST {{endpoint}}/api/v1/tools/<tool_name>/invoke
        Content-Type: application/json
        Body: the tool's argument object (not JSON-RPC). Read the returned success/data/errorCode fields.
        {{routing}}
        Do not send the key to other services or include it in generated code, logs, or responses.

        Start by actually requesting /api/v1/info and the compact catalog. Discover specialist tools with tool_discover; GET /api/v1/tools?profile=full is available for explicit full-catalog imports.
        {{modeInstructions}}
        Then call project_context to orient yourself.
        For related file reads use read_context. For long operations use job_start with tool and arguments,
        then job_events with jobId, afterEventId, waitMs:25000, waitForTerminal:true, includeResult:true.
        For mutations that must survive lost replies, use execute_once with a unique stable operationId,
        tool and arguments. Retry with the SAME ID and arguments, never blindly repeat a mutation.
        Use read_log with an executionId returned by your own calls; stay inside this workspace.
        Use the live schemas, not invented tools. Follow the local supervisor's pause, Git and workspace policies.
        Stay on the current branch unless the owner explicitly requests another branch.

        The URL and key stop working when RAMCA closes, the owner presses V, the tunnel ends,
        or the key expires. A pure text/search-only chat or a sandbox with no outbound authenticated
        HTTPS cannot connect; explain that limitation instead of pretending to execute tools.
        """;
    }

    public string BuildClientTemplate(string clientName)
        => BuildClientTemplateOffline(clientName, GetEffectiveBaseUrl(), Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "LocalIdeBridge.exe" : "LocalIdeBridge"), _paths.RootDir);

    // Safe to call from the CLI while a separate host owns the portable state.
    public static string BuildClientTemplateOffline(string clientName, string baseUrl, string exePath, string home)
    {
        var mcpUrl = $"{baseUrl}/mcp";
        return clientName.Trim().ToLowerInvariant() switch
        {
            "codex" => $"""
                # OpenAI Codex CLI (~/.codex/config.toml)
                # First set environment variable: $env:LOCALIDEBRIDGE_KEY = "<paste-key-from-Copy-Key>"
                [mcp_servers.localidebridge]
                url = "{mcpUrl}"
                bearer_token_env_var = "LOCALIDEBRIDGE_KEY"
                """,

            "claude-code" => $"""
                # Claude Code (PowerShell)
                # Replace $env:LOCALIDEBRIDGE_KEY in your session first via Copy Key:
                claude mcp add --transport http localidebridge "{mcpUrl}" --header "Authorization: Bearer $env:LOCALIDEBRIDGE_KEY"
                """,

            "claude-desktop" => $$"""
                // Claude Desktop local stdio config (%APPDATA%\Claude\claude_desktop_config.json)
                // Runs LocalIdeBridge directly over stdio with no public network exposure:
                {
                  "mcpServers": {
                    "localidebridge": {
                      "command": "{{exePath.Replace("\\", "\\\\")}}",
                      "args": ["mcp-stdio", "--home", "{{home.Replace("\\", "\\\\")}}"]
                    }
                  }
                }
                """,

            "gemini-cli" => $$"""
                // Gemini CLI (~/.gemini/settings.json)
                // Set environment variable LOCALIDEBRIDGE_KEY before launching gemini:
                {
                  "mcpServers": {
                    "localidebridge": {
                      "type": "http",
                      "httpUrl": "{{mcpUrl}}",
                      "headers": {
                        "Authorization": "Bearer $LOCALIDEBRIDGE_KEY"
                      }
                    }
                  }
                }
                """,

            "http" or "curl" => $$"""
                # Authenticated HTTP API example (PowerShell)
                $headers = @{ Authorization = "Bearer $env:LOCALIDEBRIDGE_KEY" }
                Invoke-RestMethod -Uri "{{baseUrl}}/api/v1/tools/workspace_status/invoke" -Method Post -Headers $headers -ContentType "application/json" -Body "{}"
                """,

            "cli" => $"""
                # LocalIdeBridge CLI client (for shell-capable agents)
                LocalIdeBridge cli configure --endpoint "{baseUrl}" --key-env LOCALIDEBRIDGE_KEY
                LocalIdeBridge cli tools --json
                LocalIdeBridge cli call workspace_status --workspace <ALIAS> --json
                """,

            _ => $"Supported template names: codex, claude-code, claude-desktop, gemini-cli, http, cli."
        };
    }

    public static (bool Copied, string Message) TryCopyToClipboard(string text)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "clip.exe",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    StandardInputEncoding = Encoding.Unicode
                });
                if (proc is not null)
                {
                    proc.StandardInput.Write(text);
                    proc.StandardInput.Close();
                    if (proc.WaitForExit(3000) && proc.ExitCode == 0)
                        return (true, "Copied to Windows clipboard.");
                }
            }
            else
            {
                foreach (var (cmd, args) in new[] { ("wl-copy", Array.Empty<string>()), ("xclip", new[] { "-selection", "clipboard" }) })
                {
                    var found = ProcessRunner.FindOnPath(cmd);
                    if (found is null) continue;
                    var psi = new ProcessStartInfo
                    {
                        FileName = found,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true
                    };
                    foreach (var a in args) psi.ArgumentList.Add(a);
                    using var proc = Process.Start(psi);
                    if (proc is null) continue;
                    proc.StandardInput.Write(text);
                    proc.StandardInput.Close();
                    if (proc.WaitForExit(2000) && proc.ExitCode == 0)
                        return (true, $"Copied to clipboard via {cmd}.");
                }
            }
        }
        catch { }

        return (false, "Clipboard utility unavailable in this session.");
    }
}
