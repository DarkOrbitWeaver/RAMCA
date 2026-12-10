using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;
using LocalIdeBridge.Storage;

namespace LocalIdeBridge.Tools;

/// <summary>
/// One bounded agent orientation call. Reuses authoritative read-only tools,
/// does not invent a second repository index or retain source in memory.
/// </summary>
public static class ProjectContextTools
{
    public static IEnumerable<ToolDefinition> Create(WorkspaceGuard guard, ToolRegistry registry, StateDatabase db)
    {
        yield return new ToolDefinition(
            Name: "project_context",
            Category: "code_intel",
            Description: "Project orientation: version-control state, manifests, recipes, tree and optional durable handoff. Pass ifVersion to skip unchanged context.",
            IsReadOnly: true, IsIdempotent: true, SideEffects: "None.",
            Parameters:
            [
                new("maxProjects", "integer", "Maximum project/solution/manifests entries per category (1-30).", Default: 12),
                new("maxTreeEntries", "integer", "Maximum shallow repository entries (10-180).", Default: 60),
                new("maxDepth", "integer", "Tree depth (1-5).", Default: 3),
                new("ifVersion", "string", "Previous contextVersion; returns only a marker if unchanged."),
                new("includeHandoff", "boolean", "Read the canonical Docs/TODO.md if present; otherwise .ramca/handoff.md (bounded project data).", Default: false),
                new("handoffPath", "string", "Optional explicit workspace-relative task ledger; requires includeHandoff."),
                new("includeSupervisorNote", "boolean", "Include the shared supervisor note explicitly.", Default: false),
                new("resumeOnly", "boolean", "Skip project discovery/tree; return the task ledger and bounded recovery evidence.", Default: false),
                new("includeRecovery", "boolean", "Include recent workspace edit, execution, error and checkpoint receipts.", Default: false)
            ],
            Handler: async (args, ctx, ct) =>
            {
                var maxProjects = Math.Clamp(args.OptionalInt("maxProjects", 12), 1, 30);
                var maxTree = Math.Clamp(args.OptionalInt("maxTreeEntries", 60), 10, 180);
                var maxDepth = Math.Clamp(args.OptionalInt("maxDepth", 3), 1, 5);
                var workspace = guard.RequireActiveWorkspace();
                var pinned = new ToolExecutionContext(ctx.SessionId, ctx.JobId, WorkspaceRoot: workspace);
                // Independent read-only results can be safely gathered in parallel.
                var resumeOnly = args.OptionalBool("resumeOnly", false);
                var statusTask = registry.InvokeAsync("workspace_status", new JsonObject(), pinned, ct);
                var projectsTask = resumeOnly ? Task.FromResult(ToolResult.Ok("Skipped discovery.", new JsonObject())) :
                    registry.InvokeAsync("project_discover", new JsonObject(), pinned, ct);
                var treeTask = resumeOnly ? Task.FromResult(ToolResult.Ok("Skipped tree.", new JsonObject())) :
                    registry.InvokeAsync("repo_tree", new JsonObject
                    {
                        ["maxDepth"] = maxDepth, ["maxEntries"] = maxTree
                    }, pinned, ct);
                await Task.WhenAll(statusTask, projectsTask, treeTask).ConfigureAwait(false);
                var errors = new JsonArray();

                JsonNode? Data(ToolResult result, string section)
                {
                    if (result.Success)
                        return JsonSerializer.SerializeToNode(result.Data, AppConfig.JsonOptions);
                    errors.Add(new JsonObject { ["section"] = section, ["code"] = result.ErrorCode,
                        ["message"] = result.ErrorMessage });
                    return null;
                }

                var status = Data(await statusTask, "workspace");
                var projectInfo = Data(await projectsTask, "projects");
                var tree = Data(await treeTask, "tree");
                static JsonArray Take(JsonNode? root, string prop, int limit)
                {
                    if (root?[prop] is not JsonArray arr) return new JsonArray();
                    return new JsonArray(arr.Take(limit).Select(node => node?.DeepClone()).ToArray());
                }
                var payload = new JsonObject
                {
                    ["workspace"] = workspace,
                    ["gitBranch"] = status?["gitBranch"]?.DeepClone(),
                    ["dirtyFileCount"] = status?["modifiedOrUntrackedCount"]?.DeepClone(),
                    ["isGitRepository"] = status?["isGitRepository"]?.DeepClone(),
                    ["versionControl"] = status?["versionControl"]?.DeepClone(),
                    ["sessionId"] = ctx.SessionId,
                    ["solutions"] = Take(projectInfo, "solutions", maxProjects),
                    ["projects"] = Take(projectInfo, "projects", maxProjects),
                    ["manifests"] = Take(projectInfo, "manifests", maxProjects),
                    ["projectKinds"] = Take(projectInfo, "kinds", 16),
                    ["recipes"] = Take(projectInfo, "recipes", 24),
                    ["engineEntries"] = Take(projectInfo, "engineEntries", 24),
                    ["engineEntryCount"] = projectInfo?["engineEntryCount"]?.DeepClone(),
                    ["tree"] = Take(tree, "entries", maxTree),
                    ["treeTruncated"] = tree?["truncated"]?.DeepClone(),
                    ["metadataTruncated"] = new[] { "solutions", "projects", "manifests", "recipes" }.Any(field =>
                        (projectInfo?[field] as JsonArray)?.Count > (field == "recipes" ? 24 : maxProjects)) ||
                        (projectInfo?["engineEntryCount"]?.GetValue<int>() ?? 0) > 24,
                    ["errors"] = errors
                };
                if (resumeOnly)
                {
                    foreach (var field in new[] { "solutions", "projects", "manifests", "projectKinds", "recipes", "engineEntries", "engineEntryCount", "tree", "treeTruncated", "metadataTruncated" })
                        payload.Remove(field);
                    payload["resumeOnly"] = true;
                }
                if (args.OptionalBool("includeSupervisorNote", false))
                    payload["supervisorNote"] = status?["supervisorSteeringNote"]?.DeepClone();
                bool VisibleFile(string relative)
                {
                    try { return File.Exists(guard.ResolvePath(relative)); }
                    catch (WorkspaceViolationException) { return false; }
                }
                if (VisibleFile("ProjectSettings/ProjectVersion.txt"))
                    payload["disposableDirectories"] = new JsonArray("Temp/", "Library/", "obj/");
                // The handoff is explicitly requested project data, not an instruction to execute.
                if (resumeOnly || args.OptionalBool("includeHandoff", false))
                {
                    var ledger = args.OptionalString("handoffPath");
                    if (string.IsNullOrWhiteSpace(ledger))
                        ledger = VisibleFile("Docs/TODO.md") ? "Docs/TODO.md" :
                            VisibleFile("docs/TODO.md") ? "docs/TODO.md" : ".ramca/handoff.md";
                    var notebook = await registry.InvokeAsync("read_context", new JsonObject
                    {
                        ["items"] = new JsonArray(new JsonObject { ["path"] = ledger }),
                        ["maxBytes"] = 6000
                    }, pinned, ct).ConfigureAwait(false);
                    payload["handoff"] = Data(notebook, "handoff");
                }
                if (resumeOnly || args.OptionalBool("includeRecovery", false))
                    payload["recovery"] = BuildRecovery(db, workspace);
                // Leave space for the version token and envelope metadata.
                const int maxPayloadBytes = 23800;
                var serialized = JsonSerializer.SerializeToUtf8Bytes(payload, AppConfig.JsonOptions);
                if (serialized.Length > maxPayloadBytes)
                {
                    // Large project metadata is not silently claimed complete.
                    payload["truncated"] = true;
                    foreach (var field in new[] { "tree", "engineEntries", "projects", "solutions", "manifests", "recipes" })
                        if (payload[field] is JsonArray list)
                            while (list.Count > 0 &&
                                JsonSerializer.SerializeToUtf8Bytes(payload, AppConfig.JsonOptions).Length > maxPayloadBytes)
                                list.RemoveAt(list.Count - 1);
                    if (payload["recovery"] is JsonObject recovery)
                    {
                        foreach (var field in new[] { "engineeringCalls", "errors", "checkpoints", "edits", "jobs", "activeJobs", "uncertainOperations" })
                            if (recovery[field] is JsonArray evidence)
                                while (evidence.Count > 0 && JsonSerializer.SerializeToUtf8Bytes(payload, AppConfig.JsonOptions).Length > maxPayloadBytes)
                                {
                                    recovery["truncated"] = true;
                                    evidence.RemoveAt(evidence.Count - 1);
                                }
                    }
                    if (JsonSerializer.SerializeToUtf8Bytes(payload, AppConfig.JsonOptions).Length > maxPayloadBytes)
                        return ToolResult.Fail("context_budget_exceeded", "Project context cannot fit a 24 KiB response budget.");
                }
                var version = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload, AppConfig.JsonOptions)));
                if (string.Equals(args.OptionalString("ifVersion"), version, StringComparison.OrdinalIgnoreCase))
                    return ToolResult.Ok("Project context unchanged.", new { contextVersion = version, unchanged = true });
                payload["contextVersion"] = version;
                payload["unchanged"] = false;
                var versionControl = status?["versionControl"];
                var provider = versionControl?["provider"]?.ToString() ?? "unknown";
                var versionLabel = provider == "git" ? status?["gitBranch"]?.ToString() ?? "git" : provider;
                var pending = versionControl?["pendingCount"]?.ToString() ?? "unknown";
                return ToolResult.Ok(
                    (resumeOnly ? "Project resume: " : "Project context: ") +
                    $"{versionLabel} · {pending} pending · " +
                    (resumeOnly ? "bounded recovery evidence" : $"{(payload["projects"] as JsonArray)?.Count ?? 0} projects") +
                    (errors.Count > 0 ? $" ({errors.Count} partial errors)." : "."),
                    payload);
            });
    }

    private static JsonNode BuildRecovery(StateDatabase db, string workspace)
    {
        // A scoped invitation must not expose other agents' private receipts.
        var access = UniversalAgentAccess.Current;
        if (access is not null && access.AgentId is null)
            return new JsonObject { ["available"] = false, ["reason"] = "Use a named agent or the owner connection for recovery evidence." };
        var sid = access is null ? null : access.AgentId;
        string[] roots = [workspace];
        static string Short(string value) => value.Length <= 220 ? value : value[..220] + "…";
        var edits = db.ListRecentEdits(sid, 9, roots);
        var errors = db.ListToolCalls(sid, 5, errorsOnly: true, workspaces: roots);
        var commands = db.ListToolCalls(sid, 7, workspaces: roots, engineeringOnly: true);
        var jobs = db.ListJobs(sid, limit: 9, includeResult: false, workspaces: roots);
        var checkpoints = db.ListWorkspaceGitCheckpoints(workspace, 7, sid);
        var uncertain = db.ListUncertainOperations(workspace, sid, 7);
        var activeJobs = db.ListJobs(sid, status: "running", limit: 7, includeResult: false, workspaces: roots)
            .Concat(db.ListJobs(sid, status: "queued", limit: 7, includeResult: false, workspaces: roots)).ToArray();
        return JsonSerializer.SerializeToNode(new
        {
            scope = sid is null ? "workspace" : "own-session",
            evidenceOnly = true,
            note = "Recent recorded outcomes, not a task list or proof that current files still match. Reconcile with the project ledger; do not replay interrupted writes.",
            edits = edits.Take(8).Select(e => new { e.EditId, path = Short(e.RelativePath), e.Operation, e.AfterSha256, e.Reverted, e.CreatedAtUtc }),
            jobs = jobs.Take(8).Select(j => new { jobId = j.Id, tool = j.ToolName, j.Status, j.CompletedAtUtc, j.LogExecId }),
            activeJobs = activeJobs.Take(6).Select(j => new { jobId = j.Id, tool = j.ToolName, j.Status }),
            engineeringCalls = commands.Take(6).Select(c => new { callId = c.Id, c.ToolName, c.Success, summary = Short(c.Summary), c.CreatedAtUtc }),
            errors = errors.Take(4).Select(e => new { callId = e.Id, e.ToolName, e.ErrorCode, summary = Short(e.Summary), e.CreatedAtUtc }),
            checkpoints = checkpoints.Take(6).Select(c => new { c.CommitSha, label = Short(c.Label), c.CreatedAtUtc }),
            uncertainOperations = uncertain.Take(6).Select(o => new { o.OperationId, o.ToolName, o.Status, o.UpdatedAtUtc }),
            truncated = edits.Count > 8 || jobs.Count > 8 || errors.Count > 4 || commands.Count > 6 || checkpoints.Count > 6 || uncertain.Count > 6 || activeJobs.Length > 6
        }, AppConfig.JsonOptions)!;
    }
}