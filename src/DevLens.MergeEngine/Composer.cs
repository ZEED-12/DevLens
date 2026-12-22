using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DevLens.Core;
using DevLens.Database;
using DevLens.Infrastructure;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.EntityFrameworkCore;
using Project = DevLens.Core.Project;

namespace DevLens.MergeEngine;

/// <summary>جزء من مشروع. "" في Paths = المشروع كامل. الجزء الأول هو الأساس.</summary>
public record BuildPart(Guid ProjectId, List<string> Paths);
/// <summary>تعديل يقترحه الذكاء الاصطناعي على الشجرة: add | modify | skip | note.</summary>
public record AiChange(string Path, string Action, string Note);
public record QOption(string Value, string Ar, string En);
public record BuildQuestion(string Id, string Ar, string En, List<QOption> Options, string Answer, string Source);

/// <summary>Action: base | add | dep | merged | rewrite | skip | ai-add | ai-modify</summary>
public record ComposeItem(string Path, string Action, string Project, string SrcFull, string SrcRel, string Why, string? NewText = null);

public class ComposeOptions
{
    public string Layout = "folder", Conflict = "base", Types = "base", Versions = "newer", Entry = "base"; public bool Deps = true, Tests = false, Licenses = true;
    public static ComposeOptions From(IEnumerable<BuildQuestion> qs)
    {
        var o = new ComposeOptions();
        foreach (var q in qs) switch (q.Id)
            {
                case "layout": o.Layout = q.Answer; break; case "conflict": o.Conflict = q.Answer; break; case "types": o.Types = q.Answer; break; case "versions": o.Versions = q.Answer; break;
                case "entry": o.Entry = q.Answer; break; case "deps": o.Deps = q.Answer != "no"; break; case "tests": o.Tests = q.Answer == "yes"; break; case "licenses": o.Licenses = q.Answer != "no"; break;
            }
        return o;
    }
}

public class ComposePlan
{
    public List<ComposeItem> Items = new(); public List<string> Risks = new(), Packages = new(), Unresolved = new(); public string? Blocker;
    public List<(string Name, string License)> Licenses = new(); public List<(string Path, string Note)> AiEdits = new();
    public bool HasConflicts, HasTypeClash, HasVersionClash, HasTests; public List<(string Id, string Name)> Entries = new();
    public IEnumerable<ComposeItem> Written => Items.Where(i => i.Action is "base" or "add" or "dep" or "merged" or "rewrite");
    public int Count(params string[] a) => Items.Count(i => a.Contains(i.Action));
}

/// <summary>يبني مشروعاً جديداً من أجزاء عدة مشاريع. لا يلمس المصادر أبداً، ويكتب فقط في مجلد جديد.</summary>
public sealed class Composer
{
    readonly IDbFactory _f; public Composer(IDbFactory f) { _f = f; }
    static readonly Regex TestRx = new(@"(^|/)(tests?|__tests__|specs?|testdata|fixtures)/|\.(test|spec)\.\w+$|_test\.go$|(^|/)test_\w+\.py$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly JsonSerializerOptions Js = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string Ident(string s) { s = Regex.Replace(s, @"[^\p{L}\p{N}_]", "_"); return s.Length == 0 || char.IsDigit(s[0]) ? "_" + s : s; }

    /// <summary>كل ملفات المشروع كما هي على القرص (مع الصور والأصول)، بدون الأسرار.</summary>
    public static List<string> ListFiles(string root) => ProjectImporter.Enumerate(root).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Where(f => !Secrets.IsSecretFile(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    static bool In(string f, List<string> sel) => sel.Any(s => s == "" || f.Equals(s, StringComparison.OrdinalIgnoreCase) || f.StartsWith(s + "/", StringComparison.OrdinalIgnoreCase));

    public async Task<ComposePlan> PlanAsync(IReadOnlyList<BuildPart> parts, ComposeOptions o, IReadOnlyList<AiChange>? ai = null, CancellationToken ct = default)
    {
        var plan = new ComposePlan(); if (parts.Count == 0) { plan.Blocker = "Pick a first project."; return plan; }
        List<Project> projects; await using (var db = _f.Create()) { var ids = parts.Select(p => p.ProjectId).ToList(); var all = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct); projects = parts.Select(p => all.FirstOrDefault(a => a.Id == p.ProjectId)!).ToList(); }
        if (projects.Any(p => p == null)) { plan.Blocker = "A chosen project no longer exists."; return plan; }
        if (parts.Select(p => p.ProjectId).Distinct().Count() != parts.Count) { plan.Blocker = "The same project was added twice."; return plan; }
        var items = new Dictionary<string, ComposeItem>(StringComparer.OrdinalIgnoreCase); var baseTypes = new Dictionary<string, string>(); // نوع كامل ← مشروع
        string? csEntry = null, baseCsproj = null; var usedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new Dictionary<string, Dictionary<string, (string? V, string From)>>(); // نوع الملف ← حزمة
        for (int pi = 0; pi < parts.Count; pi++)
        {
            ct.ThrowIfCancellationRequested(); var p = projects[pi]; var part = parts[pi]; bool isBase = pi == 0;
            if (!Directory.Exists(p.RootPath)) { plan.Blocker = "Folder not found: " + p.RootPath; return plan; }
            var res = await DependencyResolver.LoadAsync(_f, p, ct); var disk = await Task.Run(() => ListFiles(p.RootPath), ct); var diskSet = disk.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var chosen = disk.Where(f => In(f, part.Paths)).ToList(); if (chosen.Count == 0) { if (isBase) { plan.Blocker = "Nothing is selected from " + p.Name; return plan; } continue; }
            var why = chosen.ToDictionary(c => c, _ => "", StringComparer.OrdinalIgnoreCase); bool whole = part.Paths.Contains("");
            var (extra, needPk, un) = await Task.Run(() => res.Close(chosen), ct);
            if (!whole) { if (o.Deps) foreach (var (f, by) in extra) if (diskSet.Contains(f)) why.TryAdd(f, by); if (!o.Deps && extra.Count > 0) plan.Risks.Add($"{p.Name}: {extra.Count} needed file(s) were left out: {string.Join(", ", extra.Keys.Take(5))}"); }
            foreach (var u in un.Take(10)) plan.Unresolved.Add($"{p.Name}/{u}");
            var lic = MergePlanner.DetectLicense(p.RootPath); plan.Licenses.Add((p.Name, lic));
            var sub = Ident(p.Name); while (!isBase && !usedDirs.Add(sub)) sub += "_2"; var pre = isBase || o.Layout == "same" ? "" : sub + "/";

            // أنواع C# مكررة
            var selCs = why.Keys.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var mine = res.FullTypes.Where(t => t.Value.Any(selCs.Contains)).Select(t => t.Key).ToHashSet(); var clash = isBase ? new HashSet<string>() : mine.Where(t => baseTypes.ContainsKey(t) && !(t == "Program")).ToHashSet();
            if (clash.Count > 0) plan.HasTypeClash = true;
            var clashFiles = clash.SelectMany(t => res.FullTypes[t]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var isoNs = new HashSet<string>(); if (clash.Count > 0 && o.Types == "isolate") foreach (var t in mine) if (t.Contains('.')) isoNs.Add(t[..t.LastIndexOf('.')]);
            // وحدات بايثون العليا، لتصحيح الاستيراد إذا انتقلت إلى مجلد فرعي
            var pyTop = pre == "" ? new HashSet<string>() : why.Keys.Where(f => f.EndsWith(".py", StringComparison.OrdinalIgnoreCase)).Select(f => f.Split('/')[0]).Select(t => t.EndsWith(".py") ? t[..^3] : t).ToHashSet();

            foreach (var rel in why.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                var full = Path.Combine(p.RootPath, rel); var dst = pre + rel; var name = rel[(rel.LastIndexOf('/') + 1)..]; var by = why[rel];
                void Add(string action, string w, string? text = null) => items[dst] = new ComposeItem(dst, action, p.Name, full, rel, w, text);
                bool ep = res.Files.TryGetValue(rel, out var pf) && pf.IsEntryPoint; bool cs = rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
                if (ep && !TestRx.IsMatch(rel) && !plan.Entries.Any(e => e.Id == p.Id.ToString())) plan.Entries.Add((p.Id.ToString(), $"{p.Name} ({rel})"));
                var kind = name.Equals("package.json", StringComparison.OrdinalIgnoreCase) && !rel.Contains('/') ? "package.json" : name.Equals("requirements.txt", StringComparison.OrdinalIgnoreCase) && !rel.Contains('/') ? "requirements.txt" : name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? "csproj" : "";
                if (kind == "csproj" && isBase && baseCsproj == null) baseCsproj = dst;
                if (isBase)
                {
                    if (cs && ep && o.Entry != "base" && o.Entry != p.Id.ToString() && name.Equals("Program.cs", StringComparison.OrdinalIgnoreCase)) { Add("skip", "another project's start file was chosen"); continue; }
                    if (cs && ep) csEntry ??= dst; Add(by == "" ? "base" : "dep", by == "" ? "" : "needed by " + by); continue;
                }
                if (TestRx.IsMatch(rel)) { plan.HasTests = true; if (!o.Tests) { Add("skip", "test file"); continue; } }
                if (kind is ("package.json" or "requirements.txt") && items.ContainsKey(name)) { Add("skip", "its packages are merged into " + name); continue; }
                if (kind == "csproj" && baseCsproj != null) { Add("skip", "its packages are merged into " + baseCsproj); continue; }
                if (rel.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || (name.Equals("package-lock.json", StringComparison.OrdinalIgnoreCase) || name is "yarn.lock" or "pnpm-lock.yaml" or "poetry.lock" or "Cargo.lock")) { Add("skip", "solution/lock file of the source project"); continue; }
                if (cs && ep && csEntry != null && o.Entry != p.Id.ToString()) { Add("skip", "start file: the project keeps " + csEntry); continue; }
                if (cs && ep && csEntry == null) csEntry = dst;
                if (clashFiles.Contains(rel) && o.Types == "base")
                {
                    var here = res.FullTypes.Where(t => t.Value.Contains(rel, StringComparer.OrdinalIgnoreCase)).Select(t => t.Key).ToList(); var left = here.Where(t => !clash.Contains(t)).ToList();
                    if (left.Count == 0) { Add("skip", $"same type already comes from {baseTypes[here[0]]}: {string.Join(", ", here.Take(3))}"); continue; }
                    plan.Risks.Add($"{dst} repeats {string.Join(", ", here.Where(clash.Contains).Take(3))} but also adds {string.Join(", ", left.Take(3))}; it needs a manual edit or the 'isolate' choice.");
                }
                if (items.TryGetValue(dst, out var ex) && ex.Action != "skip")
                {
                    if (Same(ex.SrcFull, full)) continue; // متطابق: نبقي الموجود
                    plan.HasConflicts = true;
                    if (o.Conflict == "added") { Add("add", $"replaces the copy from {ex.Project}"); continue; }
                    if (o.Conflict == "both") { int d = dst.LastIndexOf('.'), s = dst.LastIndexOf('/'); dst = d > s ? dst[..d] + "." + sub + dst[d..] : dst + "." + sub; Add("add", $"renamed; {ex.Path} exists in {ex.Project}"); continue; }
                    items[ex.Path] = ex with { Why = $"kept; {p.Name} has a different copy" }; continue;
                }
                string? nt = null; var note = by == "" ? "" : "needed by " + by;
                if (cs && isoNs.Count > 0) { nt = IsolateNamespaces(File.ReadAllText(full), isoNs, sub); if (nt != null) note = $"namespace moved under {sub}"; }
                else if (pyTop.Count > 0 && rel.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) { nt = PrefixPython(File.ReadAllText(full), pyTop, sub, out var bad); if (nt != null) note = "imports updated to " + sub; if (bad) plan.Risks.Add($"{dst}: 'import a.b' style imports need a manual check after moving."); }
                Add(nt != null ? "rewrite" : by == "" ? "add" : "dep", note, nt);
            }
            foreach (var t in mine) baseTypes.TryAdd(t, p.Name);
            // الحزم: كل حزم الأساس، والمستخدمة فقط من الأجزاء المضافة
            foreach (var d in res.Packages.Where(d => why.ContainsKey(d.FilePath) || needPk.Contains(d.Target)))
            {
                var k = d.FilePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? "csproj" : d.FilePath[(d.FilePath.LastIndexOf('/') + 1)..].ToLowerInvariant(); if (!packages.TryGetValue(k, out var m)) packages[k] = m = new(StringComparer.OrdinalIgnoreCase);
                if (!m.TryGetValue(d.Target, out var cur)) m[d.Target] = (d.Version, p.Name);
                else if (cur.V != d.Version && d.Version != null && cur.From != p.Name) { plan.HasVersionClash = true; var newer = Newer(d.Version, cur.V) ? d.Version : cur.V; var pick = o.Versions == "newer" ? newer : cur.V; plan.Risks.Add($"{d.Target}: {cur.V} ({cur.From}) / {d.Version} ({p.Name}) → {pick}"); m[d.Target] = (pick, cur.From); }
            }
            if (!isBase && o.Licenses) foreach (var l in disk.Where(f => !f.Contains('/') && Regex.IsMatch(f, @"^(LICEN[SC]E|COPYING|NOTICE)", RegexOptions.IgnoreCase))) { var dst = $"THIRD_PARTY/{sub}/{l}"; items[dst] = new ComposeItem(dst, "add", p.Name, Path.Combine(p.RootPath, l), l, "license notice"); }
            if (!isBase && lic is ("GPL" or "AGPL")) plan.Risks.Add($"{p.Name} is {lic}: the whole new project must then be published under {lic} if you distribute it.");
            else if (!isBase && lic == "unknown" && p.Source == ProjectSource.GitHub) plan.Risks.Add($"{p.Name} has no license file: by default you have no right to reuse its code. Ask its author.");
        }
        MergeManifests(items, packages, baseCsproj, plan);
        foreach (var c in ai ?? Array.Empty<AiChange>())
        {
            var path = c.Path.Replace('\\', '/').Trim('/'); items.TryGetValue(path, out var it);
            switch (c.Action)
            {
                case "skip" when it != null: items[path] = it with { Action = "skip", Why = "AI: " + c.Note }; break;
                case "modify" when it != null: items[path] = it with { Why = "✎ AI: " + c.Note }; plan.AiEdits.Add((path, c.Note)); break;
                case "add" when it == null: items[path] = new ComposeItem(path, "ai-add", "AI", "", "", c.Note); break;
                case "note" when it != null: items[path] = it with { Why = "AI: " + c.Note }; break;
            }
        }
        plan.Items = items.Values.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return plan;
    }

    static bool Same(string a, string b) { var (x, y) = (new FileInfo(a), new FileInfo(b)); return x.Exists && y.Exists && x.Length == y.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)); }
    static bool Newer(string? a, string? b)
    {
        static int[] V(string? s) => Regex.Matches(s ?? "", @"\d+").Take(4).Select(m => int.TryParse(m.Value, out var n) ? n : 0).ToArray(); var (x, y) = (V(a), V(b));
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++) { int d = (i < x.Length ? x[i] : 0) - (i < y.Length ? y[i] : 0); if (d != 0) return d > 0; } return false;
    }

    static void MergeManifests(Dictionary<string, ComposeItem> items, Dictionary<string, Dictionary<string, (string? V, string From)>> packages, string? csproj, ComposePlan plan)
    {
        void Set(string path, Func<string, string> edit) { var it = items[path]; try { var old = File.ReadAllText(it.SrcFull); var n = edit(old); if (n != old) items[path] = it with { Action = "merged", NewText = n, Why = "packages of all parts merged" }; } catch (Exception e) when (e is JsonException or System.Xml.XmlException or InvalidOperationException) { plan.Risks.Add($"{path} could not be merged automatically: {e.Message}"); } }
        foreach (var (k, m) in packages)
        {
            plan.Packages.AddRange(m.Select(x => $"{x.Key} {x.Value.V}".Trim()));
            if (k == "csproj" && csproj != null && items.ContainsKey(csproj)) Set(csproj, t =>
            {
                var d = XDocument.Parse(t, LoadOptions.PreserveWhitespace); var have = d.Descendants("PackageReference").Where(e => e.Attribute("Include") != null).GroupBy(e => e.Attribute("Include")!.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase); bool ch = false; XElement? grp = null;
                foreach (var (n, v) in m) if (have.TryGetValue(n, out var e)) { if (v.V != null && e.Attribute("Version") is { } a && a.Value != v.V) { a.Value = v.V; ch = true; } } else { grp ??= new XElement("ItemGroup"); grp.Add("\n    ", new XElement("PackageReference", new XAttribute("Include", n), v.V != null ? new XAttribute("Version", v.V) : null)); ch = true; }
                if (grp != null) { grp.Add("\n  "); d.Root!.Add("  ", grp, "\n"); } return ch ? d.ToString(SaveOptions.DisableFormatting) : t;
            });
            if (k == "package.json" && items.TryGetValue("package.json", out _)) Set("package.json", t =>
            {
                var o = JsonNode.Parse(t)!.AsObject(); var deps = o["dependencies"] as JsonObject ?? new JsonObject(); var dev = o["devDependencies"] as JsonObject; bool ch = false;
                foreach (var (n, v) in m) { var at = deps.ContainsKey(n) ? deps : dev?.ContainsKey(n) == true ? dev : null; if (at != null) { if (v.V != null && at[n]?.ToString() != v.V) { at[n] = v.V; ch = true; } } else { deps[n] = v.V ?? "*"; ch = true; } }
                if (!ch) return t; if (o["dependencies"] == null) o["dependencies"] = deps; return o.ToJsonString(Js) + "\n";
            });
            if (k == "requirements.txt" && items.TryGetValue("requirements.txt", out _)) Set("requirements.txt", t =>
            {
                var lines = t.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList(); bool ch = false; static string N(string l) => Regex.Match(l.Trim(), @"^[\w.\-]+").Value;
                foreach (var (n, v) in m) { int at = lines.FindIndex(l => N(l).Equals(n, StringComparison.OrdinalIgnoreCase)); var spec = v.V is { Length: > 0 } s ? n + (char.IsDigit(s[0]) ? "==" : "") + s : n; if (at < 0) { lines.Add(spec); ch = true; } else if (v.V != null && !lines[at].Contains(v.V)) { lines[at] = spec; ch = true; } }
                return ch ? string.Join('\n', lines) + "\n" : t;
            });
        }
    }

    /// <summary>ينقل namespaces إلى Prefix.X ويحدّث using والأسماء الكاملة (عبر Roslyn، لا بحث واستبدال نصي).</summary>
    public static string? IsolateNamespaces(string text, HashSet<string> ns, string prefix)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetRoot(); var at = new SortedSet<int>();
        bool Mine(string n) => ns.Contains(n) || ns.Any(x => x.StartsWith(n + ".", StringComparison.Ordinal)); bool Starts(string n) => ns.Any(x => n.StartsWith(x + ".", StringComparison.Ordinal));
        foreach (var n in root.DescendantNodes())
        {
            if (n is BaseNamespaceDeclarationSyntax d && d.Parent is not BaseNamespaceDeclarationSyntax && Mine(d.Name.ToString())) at.Add(d.Name.SpanStart);
            else if (n is UsingDirectiveSyntax u && u.Name != null && (ns.Contains(u.Name.ToString()) || Starts(u.Name.ToString()))) at.Add(u.Name.SpanStart);
            else if (n is QualifiedNameSyntax q && q.Parent is not (QualifiedNameSyntax or BaseNamespaceDeclarationSyntax or UsingDirectiveSyntax) && Starts(q.ToString())) at.Add(q.SpanStart);
            else if (n is MemberAccessExpressionSyntax a && a.Parent is not MemberAccessExpressionSyntax && Starts(a.ToString())) at.Add(a.SpanStart);
        }
        if (at.Count == 0) return null; var sb = new StringBuilder(text); foreach (var p in at.Reverse()) sb.Insert(p, prefix + "."); return sb.ToString();
    }
    static string? PrefixPython(string t, HashSet<string> top, string pre, out bool manual)
    {
        bool bad = false; var r = Regex.Replace(t, @"^(?<i>[ \t]*)(?:from[ \t]+(?<m>\w[\w.]*)[ \t]+import\b|import[ \t]+(?<n>\w[\w.]*)(?<as>[ \t]+as[ \t]+\w+)?[ \t]*(?=\r?$))", m =>
        {
            if (m.Groups["m"].Success) { var x = m.Groups["m"].Value; return top.Contains(x.Split('.')[0]) ? $"{m.Groups["i"].Value}from {pre}.{x} import" : m.Value; }
            var n = m.Groups["n"].Value; if (!top.Contains(n.Split('.')[0])) return m.Value;
            if (m.Groups["as"].Success) return $"{m.Groups["i"].Value}import {pre}.{n}{m.Groups["as"].Value}"; if (n.Contains('.')) { bad = true; return m.Value; }
            return $"{m.Groups["i"].Value}from {pre} import {n}";
        }, RegexOptions.Multiline);
        manual = bad; return r == t ? null : r;
    }

    // ---------------- الأسئلة العشرة ----------------
    /// <summary>10 بالضبط: ما يؤثر على هذا الدمج فعلاً أولاً، ثم أسئلة الذكاء الاصطناعي، ثم أسئلة عن الفكرة.</summary>
    public static List<BuildQuestion> Questions(ComposePlan p, IReadOnlyList<string>? ai = null, IReadOnlyList<BuildQuestion>? old = null)
    {
        QOption O(string v, string ar, string en) => new(v, ar, en); var yes = O("yes", "نعم", "Yes"); var no = O("no", "لا", "No"); var q = new List<BuildQuestion>();
        void Add(string id, string ar, string en, string def, params QOption[] o) { if (q.Count < 10) q.Add(new(id, ar, en, o.ToList(), old?.FirstOrDefault(x => x.Id == id && x.Ar == ar)?.Answer ?? def, id.StartsWith("ai") ? "ai" : o.Length > 0 ? "engine" : "idea")); }
        Add("idea", "وش فكرة المشروع الجديد؟ وش تبيه يسوي بالضبط؟", "What should the new project do?", "");
        Add("layout", "وين نحط الأجزاء المضافة؟", "Where should the added parts go?", "folder", O("folder", "مجلد مستقل لكل مشروع (أأمن)", "A folder per project (safer)"), O("same", "بنفس أماكنها الأصلية", "Same paths as the source"));
        if (p.HasConflicts) Add("conflict", "فيه ملفات بنفس الاسم ومحتوى مختلف، أي نسخة نعتمد؟", "Some files exist in both with different content. Which wins?", "base", O("base", "نسخة المشروع الأول", "First project"), O("added", "النسخة المضافة", "Added part"), O("both", "نبقي الثنتين باسمين", "Keep both"));
        if (p.HasTypeClash) Add("types", "فيه أصناف مكررة بين المشروعين، وش نسوي؟", "Some classes exist in both. What should happen?", "base", O("base", "نستخدم صنف المشروع الأول", "Use the first project's"), O("isolate", "نعزل المضاف في namespace خاص", "Isolate the added ones"));
        if (p.HasVersionClash) Add("versions", "إصدارات الحزم مختلفة، أي إصدار؟", "Package versions differ. Which one?", "newer", O("newer", "الأحدث", "Newest"), O("base", "إصدار المشروع الأول", "First project's"));
        if (p.Entries.Count > 1) Add("entry", "من وين يبدأ تشغيل المشروع؟", "Which start file is used?", "base", p.Entries.Take(4).Select((e, i) => O(i == 0 ? "base" : e.Id, e.Name, e.Name)).ToArray());
        Add("deps", "نضيف تلقائياً الملفات اللي تحتاجها الأجزاء المختارة؟", "Automatically include files your parts depend on?", "yes", yes, no);
        if (p.HasTests) Add("tests", "ننقل ملفات الاختبارات مع الأجزاء؟", "Bring the test files too?", "no", yes, no);
        foreach (var (t, i) in (ai ?? Array.Empty<string>()).Take(8).Select((t, i) => (t, i))) Add("ai" + i, t, t, "");
        Add("glue", "كيف تبي الأجزاء تتكلم مع بعض؟ (مثال: الدخول من الأول يفتح شاشة الثاني)", "How should the parts work together?", "");
        Add("first", "وش أول شيء لازم يشتغل؟", "What must work first?", "");
        Add("drop", "فيه شيء تبي نشيله أو ما نلمسه؟", "Anything to remove or leave untouched?", "");
        Add("users", "من بيستخدمه؟ ووين يشتغل (ويندوز، ويب، جوال)؟", "Who uses it, and where does it run?", "");
        Add("prio", "وش الأهم لك؟", "What matters most?", "simple", O("simple", "البساطة", "Simplicity"), O("speed", "السرعة", "Speed"), O("safe", "الأمان", "Security"));
        if (p.Licenses.Skip(1).Any()) Add("licenses", "ننسخ تراخيص المشاريع المضافة مع المشروع؟", "Copy the added projects' license notices?", "yes", yes, no);
        Add("style", "فيه أسلوب أو تصميم معيّن نمشي عليه؟", "Any code or design style to follow?", ""); Add("name", "تبي نغيّر أسماء ظاهرة للمستخدم؟", "Any visible names to change?", ""); Add("data", "وين تنحفظ البيانات؟", "Where is data stored?", ""); Add("later", "وش ناوي تضيف بعدين؟", "What will you add later?", "");
        return q;
    }

    // ---------------- البناء ----------------
    public static string? CheckOutput(string dir, IEnumerable<string> sources)
    {
        if (!Path.IsPathFullyQualified(dir) || dir.StartsWith(@"\\")) return "Choose a full local folder path.";
        var d = Path.GetFullPath(dir).TrimEnd('\\') + "\\"; foreach (var s in sources) { var r = Path.GetFullPath(s).TrimEnd('\\') + "\\"; if (d.StartsWith(r, StringComparison.OrdinalIgnoreCase) || r.StartsWith(d, StringComparison.OrdinalIgnoreCase)) return "The new folder must be outside the source projects."; }
        return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any() ? "That folder already has files. Choose another name." : null;
    }
    public async Task<(int Files, long OpId)> BuildAsync(ComposePlan plan, string outDir, string name, string idea, IReadOnlyList<BuildQuestion> qs, IProgress<(int, int)>? prog = null, CancellationToken ct = default)
    {
        if (plan.Blocker != null) throw new InvalidOperationException(plan.Blocker);
        var roots = plan.Written.Select(i => i.SrcFull[..^i.SrcRel.Length].TrimEnd('\\', '/')).Distinct().ToList(); if (CheckOutput(outDir, roots) is { } bad) throw new InvalidOperationException(bad);
        var tmp = outDir.TrimEnd('\\', '/') + ".building-" + Guid.NewGuid().ToString("N")[..6]; var list = plan.Written.ToList(); int n = 0;
        try
        {
            Directory.CreateDirectory(tmp);
            await Task.Run(() =>
            {
                foreach (var i in list)
                {
                    ct.ThrowIfCancellationRequested(); var to = SafePaths.Inside(tmp, i.Path); Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    if (i.NewText != null) File.WriteAllText(to, i.NewText); else { File.Copy(i.SrcFull, to); File.SetAttributes(to, FileAttributes.Normal); }
                    if (++n % 50 == 0) prog?.Report((n, list.Count));
                }
                File.WriteAllText(SafePaths.Inside(tmp, "DEVLENS_BUILD.md"), Brief(plan, name, idea, qs));
            }, ct);
            if (Directory.Exists(outDir)) Directory.Delete(outDir); Directory.Move(tmp, outDir);
        }
        catch { if (Directory.Exists(tmp)) MergeExecutor.DeleteDir(tmp); throw; }
        await using var db = _f.Create(); var op = new OperationLog { Kind = "build", Title = $"New project: {name}", Status = "applied", DetailJson = JsonSerializer.Serialize(new { files = n, outDir }) }; db.Operations.Add(op); await db.SaveChangesAsync(CancellationToken.None);
        return (n, op.Id);
    }
    /// <summary>ملخص يقرأه الذكاء الاصطناعي بدل قراءة المشروعين من جديد.</summary>
    public static string Brief(ComposePlan p, string name, string idea, IReadOnlyList<BuildQuestion> qs)
    {
        var s = new StringBuilder($"# {name}\n\n{idea}\n\n## Answers\n"); foreach (var q in qs.Where(q => q.Answer.Length > 0)) s.AppendLine($"- {q.En} → {q.Options.FirstOrDefault(o => o.Value == q.Answer)?.En ?? q.Answer}");
        s.AppendLine("\n## Parts"); foreach (var g in p.Written.GroupBy(i => i.Project)) s.AppendLine($"- {g.Key}: {g.Count()} files ({p.Licenses.FirstOrDefault(l => l.Name == g.Key).License ?? "?"})");
        void L(string t, IEnumerable<string> x) { var l = x.Distinct().ToList(); if (l.Count == 0) return; s.AppendLine($"\n## {t}"); foreach (var i in l.Take(60)) s.AppendLine("- " + i); if (l.Count > 60) s.AppendLine($"- … +{l.Count - 60}"); }
        L("Changed while merging", p.Items.Where(i => i.Action is "merged" or "rewrite").Select(i => $"{i.Path}: {i.Why}")); L("Left out", p.Items.Where(i => i.Action == "skip").Select(i => $"{i.Path}: {i.Why}"));
        L("Still to write", p.AiEdits.Select(e => $"edit {e.Path}: {e.Note}").Concat(p.Items.Where(i => i.Action == "ai-add").Select(i => $"new {i.Path}: {i.Why}"))); L("Check", p.Risks.Concat(p.Unresolved)); return s.ToString();
    }
}
