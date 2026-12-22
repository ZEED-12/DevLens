using System.Text.RegularExpressions;
using DevLens.Core;
using DevLens.Database;
using Microsoft.EntityFrameworkCore;

namespace DevLens.MergeEngine;

/// <summary>يحدد الملفات التي يحتاجها ملف داخل مشروعه. C# بحسب الأنواع المستخدمة فعلاً، لا كل الـ namespace.</summary>
public sealed class DependencyResolver
{
    static readonly Regex Ident = new(@"\b[A-Z]\w+\b", RegexOptions.Compiled);
    readonly string _root; readonly Dictionary<string, ProjectFile> _files; readonly ILookup<string, DependencyRef> _imports; readonly List<DependencyRef> _packages;
    readonly Dictionary<string, List<(string Ns, string File)>> _types = new(); readonly Dictionary<string, List<string>> _nsOf = new(); readonly ILookup<string, string> _byName;
    public IReadOnlyDictionary<string, ProjectFile> Files => _files;
    public IReadOnlyList<DependencyRef> Packages => _packages;
    /// <summary>الاسم الكامل للنوع ← الملفات التي تعرّفه (C#).</summary>
    public Dictionary<string, List<string>> FullTypes { get; } = new();

    DependencyResolver(string root, List<ProjectFile> files, List<DependencyRef> deps, List<Symbol> syms)
    {
        _root = root; _files = files.ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase); _imports = deps.Where(d => d.Kind == DependencyKind.Import).ToLookup(d => d.FilePath);
        _packages = deps.Where(d => d.Kind == DependencyKind.Package && !d.Target.StartsWith("framework:")).ToList(); _byName = files.Select(f => f.RelativePath).ToLookup(p => p[(p.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase);
        foreach (var g in syms.GroupBy(s => s.FilePath))
        {
            var ns = g.Where(s => s.Kind == SymbolKind.Namespace).ToList(); _nsOf[g.Key] = ns.Select(n => n.Name).Distinct().ToList();
            foreach (var t in g.Where(s => s.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct or SymbolKind.Enum && s.Container == null).ToList())
            {
                var n = ns.Where(x => x.StartLine <= t.StartLine && x.EndLine >= t.EndLine).OrderByDescending(x => x.StartLine).FirstOrDefault()?.Name ?? "";
                if (!_types.TryGetValue(t.Name, out var l)) _types[t.Name] = l = new(); l.Add((n, g.Key));
                if (_files.TryGetValue(g.Key, out var pf) && pf.Language == "C#") { var full = n == "" ? t.Name : n + "." + t.Name; if (!FullTypes.TryGetValue(full, out var fl)) FullTypes[full] = fl = new(); if (!fl.Contains(g.Key)) fl.Add(g.Key); }
            }
        }
    }
    public static async Task<DependencyResolver> LoadAsync(IDbFactory f, Project p, CancellationToken ct = default)
    {
        await using var db = f.Create(); var kinds = new[] { SymbolKind.Namespace, SymbolKind.Class, SymbolKind.Interface, SymbolKind.Struct, SymbolKind.Enum };
        return new DependencyResolver(p.RootPath, await db.Files.AsNoTracking().Where(x => x.ProjectId == p.Id).ToListAsync(ct), await db.Dependencies.AsNoTracking().Where(x => x.ProjectId == p.Id).ToListAsync(ct), await db.Symbols.AsNoTracking().Where(x => x.ProjectId == p.Id && kinds.Contains(x.Kind)).ToListAsync(ct));
    }

    /// <summary>الإغلاق الكامل: يرجّع ملف ← سبب، والحزم المطلوبة، وما لم يُعثر عليه.</summary>
    public (Dictionary<string, string> Extra, HashSet<string> Packages, HashSet<string> Unresolved) Close(IEnumerable<string> chosen)
    {
        var have = new HashSet<string>(chosen, StringComparer.OrdinalIgnoreCase); var extra = new Dictionary<string, string>(); var pk = new HashSet<string>(); var un = new HashSet<string>(); var q = new Queue<string>(have);
        while (q.Count > 0)
        {
            var cur = q.Dequeue(); if (!_files.TryGetValue(cur, out var cf) || !LanguageDetector.IsCode(cf.Language)) continue;
            foreach (var h in Direct(cf)) if (have.Add(h)) { extra[h] = cur; q.Enqueue(h); }
            foreach (var imp in _imports[cur])
            {
                var t = imp.Target; var p = _packages.FirstOrDefault(p => t.Equals(p.Target, StringComparison.OrdinalIgnoreCase) || t.StartsWith(p.Target + ".", StringComparison.OrdinalIgnoreCase) || t.StartsWith(p.Target + "/", StringComparison.OrdinalIgnoreCase));
                if (p != null) pk.Add(p.Target); else if (t.StartsWith('.') && cf.Language is ("JavaScript" or "TypeScript") && Js(cf, t) == null) un.Add($"{cur}: {t}");
            }
        }
        return (extra, pk, un);
    }

    public IEnumerable<string> Direct(ProjectFile from)
    {
        var r = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var dir = from.RelativePath.Contains('/') ? from.RelativePath[..from.RelativePath.LastIndexOf('/')] : "";
        if (from.Language is "C#" or "Java" or "Kotlin" or "Go")
        {
            string text; try { text = File.ReadAllText(Path.Combine(_root, from.RelativePath)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return r; }
            var ids = Ident.Matches(text).Select(m => m.Value).ToHashSet();
            if (from.Language == "C#")
            {
                var scope = _imports[from.RelativePath].Select(i => i.Target).ToHashSet(); scope.Add("");
                foreach (var n in _nsOf.GetValueOrDefault(from.RelativePath) ?? new()) for (var s = n; s != ""; s = s.Contains('.') ? s[..s.LastIndexOf('.')] : "") scope.Add(s);
                foreach (var id in ids) if (_types.TryGetValue(id, out var l)) foreach (var (ns, f) in l) if (scope.Contains(ns) || text.Contains(ns + "." + id)) r.Add(f);
            }
            else foreach (var id in ids) if (_types.TryGetValue(id, out var l)) foreach (var (_, f) in l) if (Dir(f) == dir) r.Add(f); // نفس الحزمة
        }
        foreach (var imp in _imports[from.RelativePath])
        {
            string t = imp.Target; string? hit = null;
            switch (from.Language)
            {
                case "JavaScript" or "TypeScript" or "Vue" or "Svelte": hit = Js(from, t); break;
                case "Python":
                    {
                        int up = t.TakeWhile(c => c == '.').Count(); var m = t.TrimStart('.').Replace('.', '/'); var b = dir; for (int i = 1; i < up; i++) b = Dir(b);
                        foreach (var c in up > 0 ? new[] { Norm(b + "/" + m) } : new[] { Norm(dir + "/" + m), m, "src/" + m }) { foreach (var e in new[] { ".py", "/__init__.py" }) if (_files.ContainsKey(c + e)) { hit = c + e; break; } if (hit != null) break; }
                        break;
                    }
                case "Java" or "Kotlin": hit = Suffix(t.Replace('.', '/') + ".java") ?? Suffix(t.Replace('.', '/') + ".kt"); break;
                case "C" or "C++" or "Objective-C":
                    {
                        hit = _files.ContainsKey(Norm(dir + "/" + t)) ? Norm(dir + "/" + t) : Suffix(t); // الترويسة + ملف التنفيذ المقابل
                        if (hit != null) foreach (var e in new[] { ".c", ".cpp", ".cc", ".cxx" }) { var impl = Path.ChangeExtension(hit, e).Replace('\\', '/'); if (_files.ContainsKey(impl)) r.Add(impl); }
                        break;
                    }
                case "Go": { var parts = t.Split('/'); for (int i = 1; i < parts.Length && hit == null; i++) { var d = string.Join('/', parts[i..]); foreach (var f in _files.Keys.Where(k => Dir(k) == d && k.EndsWith(".go") && !k.EndsWith("_test.go"))) { r.Add(f); hit = f; } } break; }
                case "Rust": { var s = t.Replace("crate::", "src/").Replace("::", "/"); for (; s.Contains('/') && hit == null; s = Dir(s)) hit = Suffix(s + ".rs") ?? Suffix(s + "/mod.rs"); break; }
                case "Lua" or "Luau": { var n = Regex.Match(t, @"(\w+)[""'\])]*$").Groups[1].Value; if (n != "") hit = _byName[n + ".luau"].Concat(_byName[n + ".lua"]).FirstOrDefault(); break; }
            }
            if (hit != null) r.Add(hit);
        }
        r.Remove(from.RelativePath); return r;
    }
    string? Js(ProjectFile from, string t)
    {
        if (!t.StartsWith('.')) return null; var b = Norm(Dir(from.RelativePath) + "/" + t);
        foreach (var e in new[] { "", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".vue", ".svelte", ".json", ".css", "/index.ts", "/index.tsx", "/index.js", "/index.jsx" }) if (_files.ContainsKey(b + e)) return b + e;
        return b.EndsWith(".js") && _files.ContainsKey(b[..^3] + ".ts") ? b[..^3] + ".ts" : null;
    }
    string? Suffix(string s) => _byName[s[(s.LastIndexOf('/') + 1)..]].Where(k => k.Equals(s, StringComparison.OrdinalIgnoreCase) || k.EndsWith("/" + s, StringComparison.OrdinalIgnoreCase)).MinBy(k => k.Length);
    static string Dir(string p) => p.Contains('/') ? p[..p.LastIndexOf('/')] : "";
    public static string Norm(string p) { var st = new List<string>(); foreach (var s in p.Split('/')) { if (s is "" or ".") continue; if (s == "..") { if (st.Count > 0) st.RemoveAt(st.Count - 1); } else st.Add(s); } return string.Join('/', st); }
}
