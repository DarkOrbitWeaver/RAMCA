using System.Security.Cryptography;
using System.Text;

namespace LocalIdeBridge.Protocols;

/// <summary>
/// The single-file portable Python client (scripts/ramca.py) embedded in the assembly and
/// served by both listeners so invitation text can hand shell-capable agents a bootstrap
/// one-liner instead of hand-built HTTP.
/// </summary>
public static class PortableClientScript
{
    private const string ResourceName = "LocalIdeBridge.ramca.py";

    private static readonly Lazy<(string Text, string Sha256)> Cache = new(Load);

    /// <summary>Full script text (UTF-8, LF endings as committed).</summary>
    public static string Text => Cache.Value.Text;

    /// <summary>Lowercase hex SHA-256 of <see cref="Text"/>, published as X-RAMCA-Client-Sha256.</summary>
    public static string Sha256 => Cache.Value.Sha256;

    private static (string, string) Load()
    {
        using var stream = typeof(PortableClientScript).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = reader.ReadToEnd();
        return (text, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
}
