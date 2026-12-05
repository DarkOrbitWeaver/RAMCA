using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Protocols;

namespace LocalIdeBridge.Tools;

// Recipes are explicit workflow requests, never automatic repository hooks.
internal static class WorkflowRecipes
{
    private const int MaxBytes = 64 * 1024;

    internal static JsonObject Expand(WorkspaceGuard guard, JsonObject args)
    {
        if (args["recipe"] is null)
        {
            if (args.ContainsKey("inputs") || args.ContainsKey("expectedRecipeSha256"))
                throw new ArgumentException("Recipe inputs and version require a recipe name.");
            return args;
        }

        if (args["steps"] is not null)
            throw new ArgumentException("Use either recipe or steps, not both.");
        var name = args.RequireString("recipe");
        if (name.Length is < 1 or > 80 || !char.IsAsciiLetterOrDigit(name[0]) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) ||
            name.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Invalid recipe name.");

        if (UniversalAgentAccess.Current is { Collaborative: true } access && !access.AllowsCapability("source_read"))
            throw new UnauthorizedAccessException("Source reads are not allowed for this agent.");
        var path = guard.ResolvePath(".ramca/recipes/" + name + ".json");
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes)
            throw new ArgumentException("Recipe exceeds 64 KiB.");
        var bytes = new byte[MaxBytes + 1];
        var count = stream.ReadAtLeast(bytes, bytes.Length, false);
        if (count > MaxBytes)
            throw new ArgumentException("Recipe exceeds 64 KiB.");
        var content = bytes.AsSpan(0, count);
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        if (args.OptionalString("expectedRecipeSha256") is { } expected &&
            !string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Recipe changed. Read it again before running.");

        if (JsonNode.Parse(content) is not JsonObject recipe || recipe["steps"] is not JsonArray steps)
            throw new ArgumentException("Recipe must contain a steps array.");
        if (recipe["parameters"] is not null and not JsonObject ||
            args["inputs"] is not null and not JsonObject)
            throw new ArgumentException("Recipe parameters and inputs must be objects.");
        var parameters = recipe["parameters"] as JsonObject ?? new JsonObject();
        var supplied = args["inputs"] as JsonObject ?? new JsonObject();
        foreach (var input in supplied)
            if (!parameters.ContainsKey(input.Key))
                throw new ArgumentException("Unknown recipe input: " + input.Key);

        var values = (JsonObject)parameters.DeepClone();
        foreach (var input in supplied)
            values[input.Key] = input.Value?.DeepClone();
        foreach (var input in values)
            if (input.Value is null)
                throw new ArgumentException("Missing recipe input: " + input.Key);

        var expandedSteps = (JsonArray)steps.DeepClone();
        foreach (var node in expandedSteps)
        {
            if (node is not JsonObject step)
                throw new ArgumentException("Recipe steps must be objects.");
            if (step["arguments"] is JsonObject arguments)
                step["arguments"] = Substitute(arguments, values);
        }
        var expanded = (JsonObject)args.DeepClone();
        expanded.Remove("recipe");
        expanded.Remove("inputs");
        expanded.Remove("expectedRecipeSha256");
        expanded["name"] = args.OptionalString("name") ?? name;
        expanded["steps"] = expandedSteps;
        if (!expanded.ContainsKey("maxParallelism") && recipe["maxParallelism"] is { } parallelism)
            expanded["maxParallelism"] = parallelism.DeepClone();
        if (System.Text.Encoding.UTF8.GetByteCount(expanded.ToJsonString()) > MaxBytes)
            throw new ArgumentException("Expanded recipe exceeds 64 KiB.");
        return expanded;
    }

    private static JsonNode? Substitute(JsonNode? node, JsonObject values)
    {
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("$param"))
            {
                if (obj.Count != 1 || obj["$param"] is not JsonValue value ||
                    !value.TryGetValue<string>(out var key) || !values.TryGetPropertyValue(key, out var input))
                    throw new ArgumentException("Invalid or unknown recipe parameter.");
                return input?.DeepClone();
            }
            var result = new JsonObject();
            foreach (var property in obj)
                result[property.Key] = Substitute(property.Value, values);
            return result;
        }

        if (node is JsonArray array)
            return new JsonArray(array.Select(item => Substitute(item, values)).ToArray());
        return node?.DeepClone();
    }
}
