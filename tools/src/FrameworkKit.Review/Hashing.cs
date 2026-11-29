using System.Security.Cryptography;
using System.Text;

namespace FrameworkKit.Review;

public static class Hashing
{
    public static string Sha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Content hash of a directory: relative paths (with '/' separators) and file bytes, in ordinal path order.
    /// Line endings are normalized so a checkout on another OS hashes the same.
    /// </summary>
    public static string OfDirectory(string dir)
    {
        if (!System.IO.Directory.Exists(dir)) return "absent";
        var sb = new StringBuilder();
        foreach (var file in System.IO.Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                     .Select(f => (abs: f, rel: Path.GetRelativePath(dir, f).Replace('\\', '/')))
                     .OrderBy(f => f.rel, StringComparer.Ordinal))
        {
            sb.Append(file.rel).Append('\n');
            sb.Append(Sha256(NormalizeNewlines(System.IO.File.ReadAllText(file.abs)))).Append('\n');
        }
        return Sha256(sb.ToString());
    }

    public static string OfFile(string path) =>
        System.IO.File.Exists(path) ? Sha256(NormalizeNewlines(System.IO.File.ReadAllText(path))) : "absent";

    public static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal);
}
