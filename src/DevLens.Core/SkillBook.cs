using System.Text.RegularExpressions;

namespace DevLens.Core;

public record Skill(string Name, string En, string Ar, string Body);

/// <summary>
/// مهارات وقواعد يستلمها أي ذكاء ينربط عبر MCP. القواعد ترسل عند الاتصال، والمهارة تُقرأ عند الحاجة فقط (توفير).
/// ملفات المستخدم في &lt;data&gt;/skills/*.md تضاف، أو تستبدل المهارة المدمجة بنفس الاسم.
/// </summary>
public static class SkillBook
{
    static string Text(string file) { using var s = typeof(SkillBook).Assembly.GetManifestResourceStream("Skills." + file)!; using var r = new StreamReader(s); return r.ReadToEnd().Replace("\r", ""); }
    static readonly Lazy<List<Skill>> Built = new(() => typeof(SkillBook).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("Skills.") && n.EndsWith(".md") && !n.StartsWith("Skills._")).Select(n => Parse(Text(n[7..]))!).OrderBy(s => s.Name, StringComparer.Ordinal).ToList());
    public static readonly IReadOnlyList<string> Rules = Text("_rules.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    /// <summary>السطر الأول: # name | English | عربي</summary>
    public static Skill? Parse(string t)
    {
        t = t.Replace("\r", "").TrimStart('\uFEFF'); int i = t.IndexOf('\n'); if (i < 0 || !t.StartsWith("# ")) return null; var h = t[2..i].Split('|', StringSplitOptions.TrimEntries); if (!Regex.IsMatch(h[0], "^[a-z0-9-]{2,40}$")) return null;
        var en = h.Length > 1 && h[1] != "" ? h[1] : h[0]; var body = t[(i + 1)..].Trim(); return new(h[0], en, h.Length > 2 && h[2] != "" ? h[2] : en, body.Length > 6000 ? body[..6000] : body);
    }
    public static List<Skill> All(string? data = null)
    {
        var d = Built.Value.ToDictionary(s => s.Name); var dir = data == null ? null : Path.Combine(data, "skills");
        if (dir != null && Directory.Exists(dir)) foreach (var f in Directory.GetFiles(dir, "*.md").Take(50)) try { if (new FileInfo(f).Length < 50_000 && Parse(File.ReadAllText(f)) is { } s) d[s.Name] = s; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return d.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }
    /// <summary>تُرفق المهارة بالطلب مباشرة عندما نشغّل Claude من التطبيق.</summary>
    public static string Attach(string name) => $"\n\n<skill name=\"{name}\">\n{Built.Value.First(s => s.Name == name).Body}\n</skill>";
}
