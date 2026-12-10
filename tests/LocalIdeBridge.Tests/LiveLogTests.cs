using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace LocalIdeBridge.Tests;

public sealed class LiveLogTests
{
    [Fact]
    public async Task TailReadsSharedUtf16LogAndReportsBoundedSnapshot()
    {
        await using var sb = await TestSandbox.CreateAsync();
        var path = Path.Combine(sb.WorkspaceDir, "editor.log");
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(file, Encoding.Unicode);
        await writer.WriteLineAsync(new string('x', 2048));
        await writer.WriteLineAsync("earlier warning");
        await writer.WriteLineAsync("current WARNING");
        await writer.WriteAsync("still writing");
        await writer.FlushAsync();

        var result = await sb.Host.Registry.InvokeAsync("tail_log", new JsonObject
        {
            ["path"] = "editor.log", ["maxBytes"] = 1024, ["maxLines"] = 1, ["contains"] = "warning"
        });
        Assert.True(result.Success, result.Summary);
        var data = JsonSerializer.SerializeToElement(result.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("current WARNING", data.GetProperty("content").GetString());
        Assert.Equal("utf-16", data.GetProperty("encoding").GetString());
        Assert.True(data.GetProperty("olderBytesOmitted").GetBoolean());
        Assert.True(data.GetProperty("outputClipped").GetBoolean());
        Assert.False(data.GetProperty("lastLineTerminated").GetBoolean());
        Assert.Equal(1024, data.GetProperty("scannedBytes").GetInt32());
    }

    [Fact]
    public async Task InvalidEncodingAndMissingFileAreNotEmptySuccesses()
    {
        await using var sb = await TestSandbox.CreateAsync();
        await File.WriteAllBytesAsync(Path.Combine(sb.WorkspaceDir, "invalid.log"), [0x61, 0xFF, 0x0A]);

        var invalid = await sb.Host.Registry.InvokeAsync("tail_log", new JsonObject { ["path"] = "invalid.log" });
        Assert.False(invalid.Success);
        Assert.Equal("log_encoding", invalid.ErrorCode);
        var missing = await sb.Host.Registry.InvokeAsync("tail_log", new JsonObject { ["path"] = "missing.log" });
        Assert.False(missing.Success);
        Assert.Equal("not_found", missing.ErrorCode);
    }

    [Fact]
    public async Task TimeoutDoesNotClaimExternalWorkStopped()
    {
        await using var sb = await TestSandbox.CreateAsync();
        var result = await sb.Host.Registry.InvokeAsync("run_command", new JsonObject
        {
            ["command"] = OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 30" : "sleep 30",
            ["useShell"] = true, ["timeoutSeconds"] = 1, ["label"] = "Wait on editor\nstatus"
        });

        Assert.False(result.Success, result.Summary);
        Assert.Equal("timeout", result.ErrorCode);
        Assert.StartsWith("Wait on editor status timed out", result.Summary);
        Assert.Contains("Check any external application before retrying.", result.Summary);
        var data = JsonSerializer.SerializeToElement(result.Data);
        Assert.True(data.GetProperty("processExitObserved").GetBoolean());
        Assert.True(data.GetProperty("timedOut").GetBoolean());
    }
}
