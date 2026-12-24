# Connecting AI Clients

## Universal HTTP: press I, then paste

I invites a named collaborator. Use Alt+I for one-workspace solo mode, or Ctrl+Alt+I to choose specific trusted workspaces (or all currently trusted workspaces) for a solo key. See [Named collaboration](COLLABORATION.md) for identity, private worktrees, board messages and approvals.

1. In the running RAMCA supervisor use W to view the intended trusted workspace.
2. Press I. RAMCA starts a separate loopback HTTP listener and an account-free Cloudflare Quick Tunnel. The first use downloads the official release executable and verifies its published SHA-256; a verified copy is cached under tools/universal-cloudflared.
3. When RAMCA confirms the public endpoint is authenticated and reachable, paste the complete clipboard prompt into the AI chat. The prompt includes the public URL, live tool catalog, HTTP invocation route, OpenAPI schema and a temporary credential. No account, domain, plugin or MCP configuration is needed.
4. The agent requests GET /api/v1/info and GET /api/v1/tools, then POST /api/v1/tools/<name>/invoke with a JSON argument object. Use job_start and job_events for long work, execute_once for replay-safe mutations, and read_log for execution IDs from this connection.
5. Press V to revoke all universal credentials and close the tunnel. Pressing I again issues a fresh key for the viewed workspace; existing valid keys are not replaced. Up to 16 keys are active for 12 hours each. Closing RAMCA also revokes them. Shift+I retains the secret-free local connection prompt.

The public listener accepts only temporary session keys, never the permanent master key, and exposes only tools allowed for the invitation. Team and ordinary solo keys remain pinned to one trusted workspace. A scoped solo invitation snapshots the explicitly selected roots; later trust-list additions do not expand it. Call `workspace_list` to see only authorized aliases and paths. Multi-workspace keys require a `workspace` argument or `X-RAMCA-Workspace` header on each project and receipt call. Conflicting arguments/headers are rejected. Nested jobs, workflows and replay-safe operations inherit the outer request's immutable workspace. The supervisor's selection never changes a key's scope. Receipt lookups must match the request workspace; logs must have been produced by that connection. Shared session administration and workspace addition remain unavailable. Existing MCP and private ChatGPT transport are independent.

`GET /api/v1/tools` returns the compact catalog by default. Call `tool_discover` with an exact name (for instance `unity_script`) for its schema, or search for `unity_` to discover specialist tools. Invoke discovered tools normally at their HTTP paths. Explicit full catalog imports can use `GET /api/v1/tools?profile=full` or `GET /openapi.json`.

Shell-capable agents should bootstrap the portable client from the pasted prompt: `curl -fsS -H "Authorization: Bearer <KEY>" "<ENDPOINT>/api/v1/client/ramca.py" -o ramca.py && RAMCA_KEY="<KEY>" python3 ramca.py configure --endpoint "<ENDPOINT>"`. It provides short subcommands (`read`, `find`, `get`/`put`, `run`, `job`, `logs`) with compact output, `--json` for raw envelopes, raw-byte binary transfer, and CliClient-compatible exit codes (0/2/3/4/5/6).

**Security:** A copied prompt contains a credential. Treat it as a password, do not publish it or paste it into untrusted agents, and revoke when finished. It is never persisted by RAMCA or printed to the terminal, but clipboard history and the recipient chat provider may retain it. Revocation cancels supported in-flight work; already completed effects cannot be undone automatically. Workspace validation constrains RAMCA file tools, not arbitrary approved executables; an agent allowed to run commands must be trusted with that authority.

Quick Tunnels require outbound connectivity from RAMCA and from the AI's HTTP client. Their URL is temporary, they have no uptime guarantee, and they do not support SSE; this feature uses ordinary JSON HTTP requests. Text-only/search-only chatbots cannot execute this prompt. No browser CORS access is exposed. If setup fails, RAMCA does not copy an unverified URL.

## Critical Compatibility Rule

**Pasting connection instructions into a normal AI chat box does not automatically give that website access to your computer.**

An external AI client can use LocalIdeBridge **only** if it supports at least one of these three mechanisms:

1. **Standard MCP** — Streamable HTTP (`/mcp`) with custom server URLs, or local `stdio` process launch.
2. **Authenticated HTTP/HTTPS requests** — ability to call `/api/v1/*` (or import `/openapi.json`) with `Authorization: Bearer <KEY>` or `X-LocalIdeBridge-Key: <KEY>`.
3. **Shell execution with a network route** — ability to run `LocalIdeBridge cli ...` or `curl`/`Invoke-RestMethod` against the host.

### Interfaces That Cannot Connect Directly

- Standard consumer webchat sessions offering only built-in web search/file upload with no custom MCP connector or outbound authenticated HTTP action support (e.g., anonymous/free chat tabs, pure benchmark chat arenas without custom MCP/tool support).
- Cloud-hosted AI connectors trying to reach `http://127.0.0.1:43170` (localhost is reachable only from software running on your own PC; cloud connectors require a reachable HTTPS endpoint via `direct_https` or `tunnel`).

## Verification Level Summary

| Interface / Client | Transport | Verification Status | Notes |
| --- | --- | --- | --- |
| Official `@modelcontextprotocol/sdk` client | MCP Streamable HTTP (`POST`/`DELETE` `/mcp`) | **Directly tested end-to-end** (`tests/mcp-client-verify/verify-mcp.mjs`) | Verified full 10-step disposable C# workflow, 52 tools, resources, prompts, session teardown. |
| Custom JSON-RPC MCP clients (2025-03-26 .. 2025-11-25 & stateless 2026-07-28) | MCP Streamable HTTP (JSON + SSE) & `stdio` | **Directly tested in automated suite** | Verified `Mcp-Session-Id`, SSE response frames, `202` notifications, `404` after `DELETE`, stateless mode, and `mcp-stdio`. |
| HTTP/HTTPS JSON clients (`HttpClient`, `curl`, `Invoke-RestMethod`) | HTTP & TLS HTTPS `/api/v1/*` + `/openapi.json` | **Directly tested in automated suite** | Verified Bearer & `X-LocalIdeBridge-Key`, OpenAPI 3.1 schema (61 paths), async jobs, log paging. |
| `LocalIdeBridge cli` | HTTP/HTTPS CLI | **Directly tested in automated suite** | Verified discovery, tool calls, workflows, and exit codes (`0`, `2`, `3`, `4`, `5`, `6`). |
| OpenAI Codex CLI / IDE / Desktop | MCP Streamable HTTP or `stdio` | **Documented config contract** (not live-tested with vendor login in sandbox) | Supports `[mcp_servers.<name>]` with `url` + `bearer_token_env_var`, or local `command` stdio. |
| Claude Code | MCP Streamable HTTP or `stdio` | **Documented config contract** (not live-tested with vendor login in sandbox) | Supports `claude mcp add --transport http` with custom `Authorization: Bearer` header, plus local stdio. |
| Claude Desktop | Local MCP `stdio` (and remote connectors) | **Documented config contract** | Local `claude_desktop_config.json` spawns `LocalIdeBridge.exe mcp-stdio` with zero internet exposure. |
| Gemini CLI | MCP Streamable HTTP or `stdio` | **Documented config contract** | Supports `mcpServers` with `"type": "http"`, `url`, and `Authorization` header, or local `command` stdio. |
| ChatGPT Web / Claude.ai Remote Connectors | Remote MCP over public HTTPS | **Documented limitation — read below** | ChatGPT web Developer Mode MCP connectors require public HTTPS + OAuth (or unauthenticated) rather than static custom Bearer headers; ChatGPT Custom GPT Actions *do* support OpenAPI + Bearer API Key against `/openapi.json`. Claude.ai remote connectors require a publicly reachable HTTPS endpoint and primarily use OAuth. |

## Setup Examples

Generate live templates pre-filled with your current endpoint at any time:

```powershell
.\LocalIdeBridge.exe instructions --client codex
.\LocalIdeBridge.exe instructions --client claude-code
.\LocalIdeBridge.exe instructions --client claude-desktop
.\LocalIdeBridge.exe instructions --client gemini-cli
.\LocalIdeBridge.exe instructions --client http
.\LocalIdeBridge.exe instructions --client cli
```

### 1. OpenAI Codex CLI (`~/.codex/config.toml`)

Set `$env:LOCALIDEBRIDGE_KEY` (via `K` Copy Key in LocalIdeBridge), then add:

```toml
[mcp_servers.localidebridge]
url = "http://127.0.0.1:43170/mcp"
bearer_token_env_var = "LOCALIDEBRIDGE_KEY"
```

Or run over local `stdio` without a running HTTP listener:

```toml
[mcp_servers.localidebridge]
command = "C:\\Tools\\LocalIdeBridge\\LocalIdeBridge.exe"
args = ["mcp-stdio", "--home", "C:\\Tools\\LocalIdeBridge"]
```

### 2. Claude Code

```powershell
$env:LOCALIDEBRIDGE_KEY = "<paste-key>"
claude mcp add --transport http localidebridge "http://127.0.0.1:43170/mcp" --header "Authorization: Bearer $env:LOCALIDEBRIDGE_KEY"
```

For remote access, replace `http://127.0.0.1:43170/mcp` with your `https://<host>/mcp` endpoint.

### 3. Claude Desktop (Windows Local Stdio)

Edit `%APPDATA%\Claude\claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "localidebridge": {
      "command": "C:\\Tools\\LocalIdeBridge\\LocalIdeBridge.exe",
      "args": ["mcp-stdio", "--home", "C:\\Tools\\LocalIdeBridge"]
    }
  }
}
```

### 4. Gemini CLI (`~/.gemini/settings.json`)

```json
{
  "mcpServers": {
    "localidebridge": {
      "type": "http",
      "url": "http://127.0.0.1:43170/mcp",
      "headers": {
        "Authorization": "Bearer $LOCALIDEBRIDGE_KEY"
      }
    }
  }
}
```

### 5. ChatGPT Options and Honest Caveats

- **ChatGPT Desktop + Codex / Codex CLI:** Compatible via Streamable HTTP + `bearer_token_env_var` or local `stdio` as shown above.
- **ChatGPT Custom GPT Actions (HTTPS API):** Compatible when LocalIdeBridge is exposed over valid public HTTPS (`direct_https` with a CA-trusted cert or `tunnel`). Fetch `/openapi.json`, import it as the Action schema, choose **Authentication -> API Key -> Auth Type: Bearer**, and paste your LocalIdeBridge key.
- **ChatGPT Web Developer Mode Custom MCP:** Per current OpenAI documentation, ChatGPT web MCP connectors expect OAuth 2.1 (CIMD/DCR) or no-auth and do not accept a static Bearer token header directly. LocalIdeBridge intentionally refuses unauthenticated remote execution and does not bundle a multi-tenant OAuth authorization server. Use Codex, an MCP bridge, or OpenAPI Bearer Actions instead.

### 6. Direct HTTP/HTTPS API (Any Programmable Agent)

```powershell
$h = @{ Authorization = "Bearer $env:LOCALIDEBRIDGE_KEY" }
Invoke-RestMethod -Uri "http://127.0.0.1:43170/api/v1/tools" -Headers $h
Invoke-RestMethod -Uri "http://127.0.0.1:43170/api/v1/tools/workspace_status/invoke" -Method Post -Headers $h -ContentType "application/json" -Body "{}"
```

### 7. Shell-Capable Agents (`LocalIdeBridge cli`)

```powershell
$env:LOCALIDEBRIDGE_KEY = "<paste-key>"
.\LocalIdeBridge.exe cli configure --endpoint "https://your-host.example" --key-env LOCALIDEBRIDGE_KEY
.\LocalIdeBridge.exe cli tools --json
.\LocalIdeBridge.exe cli call dotnet_test --async --json
.\LocalIdeBridge.exe cli job <jobId> --events --json
```
