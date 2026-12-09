using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using LocalIdeBridge.Core;
using System.Text.Json.Nodes;

namespace LocalIdeBridge.Tools;

public static partial class EditingTools
{
    // Do not decode untrusted image data in the host or invent a thumbnail.
    // Send a bounded PNG/JPEG as native MCP image content, with metadata separate.
    internal const int VisualMaxBytes = 4 * 1024 * 1024;
    internal sealed record ArtifactImage(string Path, string MimeType, int Width, int Height,
        long SizeBytes, string Sha256, [property: JsonIgnore] byte[] Bytes);

    private static ToolResult ReadImage(JsonObject args, WorkspaceGuard guard, CancellationToken ct)
    {
        var path = guard.ResolvePath(args.RequireString("path"));
        var relative = guard.GetRelativePathUnix(guard.RequireActiveWorkspace(), path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 24 || stream.Length > VisualMaxBytes)
            return ToolResult.Fail("image_size", "Native preview requires a PNG/JPEG between 24 bytes and 4 MiB. Export a smaller preview; original artifact remains unchanged.");
        var length = (int)stream.Length;
        var stamp = File.GetLastWriteTimeUtc(path);
        var bytes = new byte[length];
        ct.ThrowIfCancellationRequested();
        stream.ReadExactly(bytes);
        if (stream.Length != length || File.GetLastWriteTimeUtc(path) != stamp)
            return ToolResult.Fail("stale_file", "Image changed during inspection.");
        if (!TryImageHeader(bytes, out var mime, out int width, out int height))
            return ToolResult.Fail("unsupported_image", "Preview accepts PNG and JPEG with a recognized image header. Convert other formats to a preview first.");
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || (long)width * height > 12_000_000)
            return ToolResult.Fail("image_dimensions", "Preview exceeds 4096 pixels per side or 12 megapixels. Export a smaller preview.");
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return ToolResult.Ok($"Image {relative} ({width} × {height}, {length} bytes).",
            new ArtifactImage(relative, mime, width, height, length, hash, bytes));
    }

    private static bool TryImageHeader(ReadOnlySpan<byte> data, out string mime, out int width, out int height)
    {
        mime = ""; width = height = 0;
        ReadOnlySpan<byte> png = [137, 80, 78, 71, 13, 10, 26, 10];
        if (data.Length >= 33 && data[..8].SequenceEqual(png) &&
            BinaryPrimitives.ReadUInt32BigEndian(data[8..12]) == 13 && data[12..16].SequenceEqual("IHDR"u8))
        {
            width = BinaryPrimitives.ReadInt32BigEndian(data[16..20]);
            height = BinaryPrimitives.ReadInt32BigEndian(data[20..24]);
            mime = "image/png";
            return true;
        }
        if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8) return false;
        int offset = 2;
        while (offset < data.Length)
        {
            if (data[offset++] != 0xff) return false;
            while (offset < data.Length && data[offset] == 0xff) offset++;
            if (offset >= data.Length) return false;
            byte marker = data[offset++];
            if (marker == 0xda || marker == 0xd9 || marker == 0) return false;
            if (marker == 1 || marker is >= 0xd0 and <= 0xd7) continue;
            if (offset > data.Length - 2) return false;
            int segment = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
            if (segment < 2 || segment > data.Length - offset) return false;
            if (marker is 0xc0 or 0xc1 or 0xc2)
            {
                if (segment < 8) return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 5, 2));
                mime = "image/jpeg";
                return true;
            }
            offset += segment;
        }
        return false;
    }
}
