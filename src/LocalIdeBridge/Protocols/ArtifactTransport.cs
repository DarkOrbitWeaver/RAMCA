using System.Globalization;
using System.Text.Json.Nodes;
using LocalIdeBridge.Tools;
using Microsoft.AspNetCore.Http;

namespace LocalIdeBridge.Protocols;

// Raw bytes are only an alternate encoding of the existing authenticated tool
// invocation. Both HTTP listeners still enter the same registry, policy and journal.
internal static class ArtifactTransport
{
    internal static bool IsRawUpload(string toolName, HttpRequest request) =>
        toolName.Equals("artifact_upload", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(request.ContentType?.Split(';')[0].Trim(), "application/octet-stream", StringComparison.OrdinalIgnoreCase);

    internal static async Task<(JsonObject Body, string? Error)> ReadChunkAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.Query["uploadId"].Count != 1 || request.Query["path"].Count != 1 ||
            request.Query["offset"].Count != 1 ||
            !long.TryParse(request.Query["offset"], NumberStyles.None, CultureInfo.InvariantCulture, out long offset))
            return (new(), "Raw chunk requires uploadId, path and nonnegative offset query parameters.");
        if (request.ContentLength > EditingTools.TransferChunkBytes)
            return (new(), "Raw chunk exceeds the 1 MiB limit.");
        using var buffer = new MemoryStream();
        var block = new byte[65536];
        while (true)
        {
            int count = await request.Body.ReadAsync(block.AsMemory(), ct);
            if (count == 0) break;
            if (buffer.Length + count > EditingTools.TransferChunkBytes)
                return (new(), "Raw chunk exceeds the 1 MiB limit.");
            buffer.Write(block, 0, count);
        }
        return (new JsonObject
        {
            ["action"] = "chunk", ["uploadId"] = request.Query["uploadId"].ToString(),
            ["path"] = request.Query["path"].ToString(), ["offset"] = offset,
            ["dataBase64"] = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length)
        }, null);
    }

    internal static IResult? RawDownload(string toolName, HttpContext context, ToolResult result)
    {
        if (!toolName.Equals("artifact_read", StringComparison.OrdinalIgnoreCase) || !result.Success) return null;
        var accept = context.Request.Headers.Accept.ToString();
        if (result.Data is EditingTools.ArtifactImage preview &&
            (string.Equals(accept, preview.MimeType, StringComparison.OrdinalIgnoreCase) || string.Equals(accept, "application/octet-stream", StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.Headers["X-RAMCA-File-Sha256"] = preview.Sha256;
            return Results.Bytes(preview.Bytes, preview.MimeType);
        }
        if (!string.Equals(accept, "application/octet-stream", StringComparison.OrdinalIgnoreCase) || result.Data is not EditingTools.ArtifactChunk chunk) return null;
        context.Response.Headers["X-RAMCA-Chunk-Sha256"] = chunk.ChunkSha256;
        context.Response.Headers["X-RAMCA-File-Size"] = chunk.SizeBytes.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-RAMCA-Offset"] = chunk.Offset.ToString(CultureInfo.InvariantCulture);
        return Results.Bytes(Convert.FromBase64String(chunk.DataBase64), "application/octet-stream");
    }
}
