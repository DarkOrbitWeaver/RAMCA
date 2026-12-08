using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;

namespace LocalIdeBridge.Tools;

/// <summary>
/// One bounded agent orientation call. Reuses authoritative read-only tools,
/// does not invent a second repository index or retain source in memory.
/// </summary>
public static class ProjectContextTools
{
    public static IEnumerable<ToolDefinition> Create(WorkspaceGuard guard, ToolRegistry registry)
    {
        yield return new ToolDefinition(
            Name: "project_context",
            Category: "code_intel",
            Description: "Project orientation: Git state, manifests, recipes, tree and optional durable handoff. Pass ifVersion to skip unchanged context.",
            IsReadOnly: true, IsIdempotent: true, SideEffects: "None.",
            Parameters:
            [
                new("maxProjects", "integer", "Maximum project/solution/manifests entries per category (1-30).", Default: 12),
                new("maxTreeEntries", "integer", "Maximum shallow repository entries (10-180).", Default: 60),
                new("maxDepth", "integer", "Tree depth (1-5).", Default: 3),
                new("ifVersion", "string", "Previous contextVersion; returns only a marker if unchanged."),
                new("includeHandoff", "boolean", "Read the canonical Docs/TODO.md if present; otherwise .ramca/handoff.md (bounded project data).", Default: false),
                new("handoffPath", "string", "Optional explicit workspace-relative task ledger; requires includeHandoff."),
                new("includeSupervisorNote", "boolean", "Include the shared supervisor note explicitly.", Default: false)
            ],
            Handler: async (args, ctx, ct) =>
            {
                var maxProjects = Math.Clamp(args.OptionalInt("maxProjects", 12), 1, 30);
                var maxTree = Math.Clamp(args.OptionalInt("maxTreeEntries", 60), 10, 180);
                var maxDepth = Math.Clamp(args.OptionalInt("maxDepth", 3), 1, 5);
                var workspace = guard.RequireActiveWorkspace();
                var pinned = new ToolExecutionContext(ctx.SessionId, ctx.JobId, WorkspaceRoot: workspace);
                // Independent read-only results can be safely gathered in parallel.
                var statusTask = registry.InvokeAsync("workspace_status", new JsonObject(), pinned, ct);
                var projectsTask = registry.InvokeAsync("project_discover", new JsonObject(), pinned, ct);
                var treeTask = registry.InvokeAsync("repo_tree", new JsonObject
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
                if (args.OptionalBool("includeSupervisorNote", false))
                    payload["supervisorNote"] = status?["supervisorSteeringNote"]?.DeepClone();
                if ((payload["projectKinds"] as JsonArray)?.Any(k => k?.ToString() == "Unity") == true)
                    payload["disposableDirectories"] = new JsonArray("Temp/", "Library/", "obj/");
                // The handoff is explicitly requested project data, not an instruction to execute.
                if (args.OptionalBool("includeHandoff", false))
                {
                    var ledger = args.OptionalString("handoffPath");
                    if (string.IsNullOrWhiteSpace(ledger))
                        ledger = File.Exists(guard.ResolvePath("Docs/TODO.md", forWrite: false))
                            ? "Docs/TODO.md" : ".ramca/handoff.md";
                    var notebook = await registry.InvokeAsync("read_context", new JsonObject
                    {
                        ["items"] = new JsonArray(new JsonObject { ["path"] = ledger }),
                        ["maxBytes"] = 6000
                    }, pinned, ct).ConfigureAwait(false);
                    payload["handoff"] = Data(notebook, "handoff");
                }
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
                    if (JsonSerializer.SerializeToUtf8Bytes(payload, AppConfig.JsonOptions).Length > maxPayloadBytes)
                        return ToolResult.Fail("context_budget_exceeded", "Project context cannot fit a 24 KiB response budget.");
                }
                var version = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload, AppConfig.JsonOptions)));
                if (string.Equals(args.OptionalString("ifVersion"), version, StringComparison.OrdinalIgnoreCase))
                    return ToolResult.Ok("Project context unchanged.", new { contextVersion = version, unchanged = true });
                payload["contextVersion"] = version;
                payload["unchanged"] = false;
                return ToolResult.Ok(
                    $"Project context: {(status?["gitBranch"]?.ToString() ?? "unknown")} · " +
                    $"{payload["dirtyFileCount"]?.ToString() ?? "unknown"} changed · " +
                    $"{(payload["projects"] as JsonArray)?.Count ?? 0} projects" +
                    (errors.Count > 0 ? $" ({errors.Count} partial errors)." : "."),
                    payload);
            });
    }
}