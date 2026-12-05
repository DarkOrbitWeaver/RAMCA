using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class WorkflowRecipeTests
{
    private const string Recipe = """
        {
          "parameters": {"path":null,"message":"hello"},
          "steps":[
            {"id":"write","tool":"create_file","arguments":{"path":{"$param":"path"},"content":{"$param":"message"}}},
            {"id":"read","tool":"read_file","dependsOn":["write"],"arguments":{"path":{"$param":"path"}},"returnPointers":["/data/content"]}
          ]
        }
        """;

    private static string SaveRecipe(string workspace)
    {
        var folder = Path.Combine(workspace, ".ramca", "recipes");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "example.json");
        File.WriteAllText(path, Recipe);
        return path;
    }

    [Fact]
    public async Task RecipeExpandsInputsAndReturnsSelectedOutput()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var path = SaveRecipe(sb.WorkspaceDir);
        var result = await sb.Host.Registry.InvokeAsync("workflow_run", new JsonObject
        {
            ["recipe"] = "example",
            ["expectedRecipeSha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))),
            ["inputs"] = new JsonObject { ["path"] = "result.txt" }
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(sb.WorkspaceDir, "result.txt")).Trim());
    }

    [Fact]
    public async Task InvalidRecipeInputsCannotStartAnyStep()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        SaveRecipe(sb.WorkspaceDir);
        foreach (var args in new[]
        {
            new JsonObject { ["recipe"] = "../example" },
            new JsonObject { ["recipe"] = "example" },
            new JsonObject { ["recipe"] = "example", ["inputs"] = new JsonObject { ["path"] = "bad.txt", ["unknown"] = true } },
            new JsonObject { ["recipe"] = "example", ["inputs"] = new JsonObject { ["path"] = "bad.txt" }, ["expectedRecipeSha256"] = new string('0',64) },
            new JsonObject { ["recipe"] = "example", ["steps"] = new JsonArray() }
        })
        {
            var result = await sb.Host.Registry.InvokeAsync("workflow_run", args);
            Assert.False(result.Success);
        }
        Assert.False(File.Exists(Path.Combine(sb.WorkspaceDir, "bad.txt")));
    }
}
