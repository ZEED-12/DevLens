using System.Text.RegularExpressions;

namespace DevLens.Core;

/// <summary>حماية الأسرار: ملفات لا تُفهرس، وإخفاء المفاتيح من أي نص يخرج للذكاء الاصطناعي، وفحص المسارات.</summary>
public static class Secrets
{
    static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
        { "secrets.json", "credentials.json", "credentials", "id_rsa", "id_ed25519", ".npmrc", ".pypirc", ".netrc", "mcp-token.txt", "serviceaccount.json" };
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase) { ".pem", ".key", ".pfx", ".p12", ".jks", ".keystore", ".ppk" };

    public static bool IsSecretFile(string path)
    {
        var n = Path.GetFileName(path);
        return Names.Contains(n) || Exts.Contains(Path.GetExtension(n)) || n.StartsWith(".env", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("client_secret", StringComparison.OrdinalIgnoreCase);
    }

    static readonly Regex Block = new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(-----END [A-Z ]*PRIVATE KEY-----|\z)", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex Known = new(@"\b(sk-[A-Za-z0-9_\-]{16,}|ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_\-]{30,}|xox[abprs]-[A-Za-z0-9\-]{10,}|eyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,})", RegexOptions.Compiled);
    static readonly Regex Assigned = new(@"(?<k>(api[_\-]?key|secret|token|passwo?r?d|pwd|connection[_\-]?string)[\w\-]*[""']?\s*[:=]\s*)(?<q>[""'])(?<v>[^""'\r\n]{6,})\k<q>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = Block.Replace(text, "[REDACTED PRIVATE KEY]");
        text = Known.Replace(text, "[REDACTED]");
        return Assigned.Replace(text, m => m.Groups["k"].Value + m.Groups["q"].Value + "[REDACTED]" + m.Groups["q"].Value);
    }
}

public static class SafePaths
{
    /// <summary>يرجّع المسار الكامل فقط إذا كان داخل الجذر وبدون روابط رمزية في الطريق.</summary>
    public static string Inside(string root, string rel)
    {
        var r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (string.IsNullOrWhiteSpace(rel) || Path.IsPathRooted(rel) || rel.Contains(':')) throw new InvalidOperationException("Path must be relative to the project.");
        var full = Path.GetFullPath(Path.Combine(r, rel));
        if (!full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Path escapes the project folder.");
        for (var p = full; p != null && p.Length >= r.Length; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Path goes through a link.");
        return full;
    }
}
