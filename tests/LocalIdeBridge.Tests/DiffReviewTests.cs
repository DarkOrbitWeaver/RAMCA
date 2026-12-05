using System.Text.Json;
using System.Text.Json.Nodes;
using LocalIdeBridge.Core;
using LocalIdeBridge.Tools;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class DiffReviewTests
{
    private static JsonElement Data(ToolResult result)
    {
        Assert.True(result.Success, result.ErrorMessage);
        return JsonSerializer.SerializeToElement(result.Data, AppConfig.JsonOptions);
    }

    [Fact]
    public async Task WholeFileOverwriteCountsOnlyChangedLinesAndHistoricalPreviewUsesRecordedBytes()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var path = Path.Combine(sb.WorkspaceDir, "source.txt");
        await File.WriteAllTextAsync(path, "head\nsame\nold\nsame\ntail\n");
        var first = Data(await sb.Host.Registry.InvokeAsync("create_file", new JsonObject
        {
            ["path"] = "source.txt", ["overwrite"] = true,
            ["content"] = "head\nsame\nnew\nsame\ntail\n"
        }));
        Assert.Equal(1, first.GetProperty("linesAdded").GetInt32());
        Assert.Equal(1, first.GetProperty("linesRemoved").GetInt32());
        var editId = first.GetProperty("editId").GetString()!;
        Assert.Equal(1, sb.Host.Database.GetEdit(editId)!.LinesAdded);

        Data(await sb.Host.Registry.InvokeAsync("create_file", new JsonObject
        {
            ["path"] = "source.txt", ["overwrite"] = true,
            ["content"] = "head\nsame\nnew\nsame\nlater\n"
        }));
        var preview = Data(await sb.Host.Registry.InvokeAsync("inspect_diff", new JsonObject { ["editId"] = editId }));
        Assert.True(preview.GetProperty("exact").GetBoolean());
        Assert.False(preview.GetProperty("currentMatchesRecordedAfter").GetBoolean());
        Assert.Equal("recorded_edit", preview.GetProperty("comparison").GetString());
        Assert.Equal(1, preview.GetProperty("linesAdded").GetInt32());
        var diff = preview.GetProperty("diff").GetString()!;
        Assert.Contains("-old", diff);
        Assert.Contains("+new", diff);
        Assert.DoesNotContain("+later", diff);
    }

    [Fact]
    public async Task ExternalChangesAreNeverPresentedAsAnExactRecordedEdit()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        var path = Path.Combine(sb.WorkspaceDir, "external.txt");
        await File.WriteAllTextAsync(path, "before\n");
        var first = Data(await sb.Host.Registry.InvokeAsync("create_file", new JsonObject
        {
            ["path"] = "external.txt", ["overwrite"] = true, ["content"] = "after\n"
        }));
        await File.WriteAllTextAsync(path, "external\n");
        var preview = Data(await sb.Host.Registry.InvokeAsync("inspect_diff",
            new JsonObject { ["editId"] = first.GetProperty("editId").GetString() }));
        Assert.False(preview.GetProperty("exact").GetBoolean());
        Assert.Equal("before_vs_current", preview.GetProperty("comparison").GetString());
        Assert.Contains("not attributable", preview.GetProperty("note").GetString());
        Assert.Contains("+external", preview.GetProperty("diff").GetString());
    }

    [Fact]
    public async Task ReplacingAnUnchangedRangeDoesNotInventLineChanges()
    {
        await using var sb = await TestSandbox.CreateAsync(startListener: false);
        await File.WriteAllTextAsync(Path.Combine(sb.WorkspaceDir, "same.txt"), "head\nmiddle\ntail\n");
        var result = Data(await sb.Host.Registry.InvokeAsync("replace_range", new JsonObject
        {
            ["path"] = "same.txt", ["startLine"] = 1, ["endLine"] = 3, ["newText"] = "head\nmiddle\ntail"
        }));
        Assert.Equal(0, result.GetProperty("linesAdded").GetInt32());
        Assert.Equal(0, result.GetProperty("linesRemoved").GetInt32());
    }

    [Fact]
    public void RepeatedContextIsRetainedAndTrailingWhitespaceIsNotSilentlyTrimmed()
    {
        var diff = EditingTools.BuildCompactUnifiedDiff("a.txt",
            ["x", "same", "old", "same", "old2", "same", "z"],
            ["x", "same", "new", "same", "new2", "same", "z"]);
        Assert.Contains(" same", diff);
        Assert.DoesNotContain("-same", diff);
        Assert.DoesNotContain("+same", diff);
        var trailing = EditingTools.BuildCompactUnifiedDiff("a.txt", [], ["a  "]);
        Assert.EndsWith("+a  ", trailing);
    }
}
