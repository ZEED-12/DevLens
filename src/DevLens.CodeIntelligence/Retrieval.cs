using System.Text;
using System.Text.RegularExpressions;
using DevLens.Core;
using DevLens.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DevLens.CodeIntelligence;

/// <summary>بحث هجين محلي: FTS5 (نص) + فهرس الرموز. لا يرسل شيئاً لأي جهة خارجية.</summary>
public sealed class SearchService
{
    static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
        { "the","a","an","is","are","of","to","in","on","for","and","or","how","what","where","does","do","this","that","with","from","وش","ايش","كيف","which","when","why","are","was","be","by","it","its","using","used","before","after","وين","هذا","هذي","في","من","على","الى","إلى","عن","هل" };
    const double KC = 0.3, KN = 1, KW = 1;
    readonly IDbFactory _f;
    public SearchService(IDbFactory f) { _f = f; }

    public static string[] Terms(string q) =>
        Regex.Matches(q, @"[\p{L}\p{N}_]{2,}").Select(m => m.Value).Where(t => !Stop.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();

    public async Task<List<CodeChunk>> SearchAsync(string query, IReadOnlyCollection<Guid>? projectIds = null, int limit = 40, CancellationToken ct = default)
    {
        var terms = Terms(query);
        if (terms.Length == 0) return new();
        await using var db = _f.Create();
        var projects = await db.Projects.AsNoTracking().Where(p => !p.IsArchived).ToDictionaryAsync(p => p.Id, ct);
        if (projectIds is { Count: > 0 }) projects = projects.Where(kv => projectIds.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (projects.Count == 0) return new();
        var results = new List<CodeChunk>();

        // 1) مرشحون من FTS5: كل كلمة بجذرها ومرادفاتها البرمجية
        var words = terms.Select(t => new Term(t)).ToList();
        await db.Database.OpenConnectionAsync(ct);
        var conn = db.Database.GetDbConnection();
        var ids = string.Join(",", projects.Keys.Select(k => "'" + k + "'"));
        var pool = new List<(Project P, string Path, int S, int E, string Text, string Hay, double Bm)>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT projectId,path,startLine,endLine,content,bm25(chunk_fts2,0,0,0,0,1.0,1.5) AS rank,ident FROM chunk_fts2 WHERE chunk_fts2 MATCH @q AND projectId IN ({ids}) ORDER BY rank LIMIT @n";
            cmd.Parameters.Add(new SqliteParameter("@q", string.Join(" OR ", words.Select(w => w.Fts)))); cmd.Parameters.Add(new SqliteParameter("@n", Math.Max(limit * 3, 200)));
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) { var c = r.GetString(4); pool.Add((projects[Guid.Parse(r.GetString(0))], r.GetString(1), r.GetInt32(2), r.GetInt32(3), c, c + "\n" + r.GetString(6), -r.GetDouble(5))); }
        }
        await using (var cmd = conn.CreateCommand())
        {
            // ندرة الكلمة: الكلمة النادرة في المشروع أهم من الشائعة
            cmd.CommandText = "SELECT COUNT(*) FROM chunk_map"; double n = Convert.ToDouble(await cmd.ExecuteScalarAsync(ct));
            foreach (var w in words) { cmd.CommandText = "SELECT COUNT(*) FROM (SELECT 1 FROM chunk_fts2 WHERE chunk_fts2 MATCH @q LIMIT 20000)"; cmd.Parameters.Clear(); cmd.Parameters.Add(new SqliteParameter("@q", w.OwnFts)); w.Idf = Math.Log(1 + (n + 1) / (1 + Convert.ToDouble(await cmd.ExecuteScalarAsync(ct)))); }
        }
        // 2) ترتيب: ندرة الكلمات المغطاة + هل هي في اسم دالة معرّفة في المقطع + في المسار
        var pf = pool.Select(x => x.Path).Distinct().ToList(); var pk = projects.Keys.ToList();
        var decl = (await db.Symbols.AsNoTracking().Where(s => pk.Contains(s.ProjectId) && s.Kind != SymbolKind.Namespace && pf.Contains(s.FilePath)).Select(s => new { s.ProjectId, s.FilePath, s.StartLine, s.Name }).ToListAsync(ct)).ToLookup(s => (s.ProjectId, s.FilePath));
        double sum = Math.Max(0.1, words.Sum(w => w.Idf)), bmTop = pool.Count > 0 ? Math.Max(0.01, pool.Max(x => x.Bm)) : 1;
        foreach (var x in pool)
        {
            var names = decl[(x.P.Id, x.Path)].Where(d => d.StartLine >= x.S && d.StartLine <= x.E).Select(d => d.Name).Distinct().ToList(); double sc = 0, name = 0, near = 0;
            foreach (var w in words) sc += w.Idf * (KC * w.In(x.Hay) + 0.35 * w.In(x.Path));
            // أفضل اسم واحد يجمع كلمات السؤال (لا مجموع أسماء متفرقة)، وأفضل 3 أسطر متجاورة: المقطع الكبير لا يفوز بحجمه
            foreach (var nm in names) name = Math.Max(name, words.Sum(w => w.Idf * w.In(nm))); var ln = x.Text.Split('\n');
            if (ln.Length > 0) { var hit = ln.Select(l => words.Select(w => w.In(l)).ToArray()).ToArray(); for (int i = 0; i < ln.Length; i++) { double v = 0; for (int k = 0; k < words.Count; k++) v += words[k].Idf * Math.Max(hit[i][k], Math.Max(i > 0 ? hit[i - 1][k] : 0, i + 1 < ln.Length ? hit[i + 1][k] : 0)); near = Math.Max(near, v); } }
            sc += KN * name + KW * near;
            sc = sc / sum + 0.5 * x.Bm / bmTop; if (IsTest(x.Path)) sc *= 0.6; if (!LanguageDetector.IsCode(LanguageDetector.Detect(x.Path))) sc *= 0.7;
            results.Add(new CodeChunk(x.P.Name, x.Path, x.S, x.E, x.Text, sc, "text"));
        }
        double top = results.Count > 0 ? results.Max(x => x.Score) : 5;

        // 3) اسم مكتوب حرفياً في السؤال ← تعريفه أولاً
        foreach (var t in terms.Where(t => t.Length > 2).Take(8))
        {
            var hits = await db.Symbols.AsNoTracking().Where(s => pk.Contains(s.ProjectId) && s.Kind != SymbolKind.Namespace && s.Kind != SymbolKind.Property && EF.Functions.Like(s.Name, t)).Take(12).ToListAsync(ct);
            // كلمة إنجليزية عادية قد تطابق اسماً بالصدفة، فلا تتصدر إلا إن كان السؤال قصيراً أو الاسم مميزاً
            bool distinct = terms.Length <= 2 || t.Skip(1).Any(char.IsUpper) || t.Contains('_');
            foreach (var s in hits)
            {
                var p = projects[s.ProjectId]; int end = Math.Min(Math.Max(s.EndLine, s.StartLine), s.StartLine + 60); if (s.Kind is SymbolKind.Class or SymbolKind.Struct or SymbolKind.Interface) end = Math.Min(end, s.StartLine + 14);
                var text = ReadLines(p.RootPath, s.FilePath, s.StartLine, end); if (text == null) continue; double also = words.Where(w => w.Text != t).Sum(w => w.Idf * w.In(text)) / sum;
                results.Add(new CodeChunk(p.Name, s.FilePath, s.StartLine, end, text, top * ((distinct ? 1.1 : 0.4) + 0.5 * also) * (IsTest(s.FilePath) ? 0.6 : 1), $"{s.Kind} {(s.Container != null ? s.Container + "." : "")}{s.Name}"));
            }
        }

        // دمج وإزالة التداخل
        var accepted = new List<CodeChunk>();
        foreach (var c in results.OrderByDescending(c => c.Score))
        {
            if (accepted.Any(a => a.Project == c.Project && a.FilePath == c.FilePath && a.StartLine <= c.EndLine && c.StartLine <= a.EndLine)) continue;
            accepted.Add(c);
            if (accepted.Count >= limit) break;
        }
        return accepted;
    }

    /// <summary>من المقطع الطويل نبقي السطر الأول (التوقيع) والأسطر الأقرب للسؤال مع سياقها؛ "…" مكان المحذوف.</summary>
    public static string Focus(string text, string query, int maxChars)
    {
        if (text.Length <= maxChars) return text; var ws = Terms(query).Select(t => new Term(t)).ToList(); var l = text.Split('\n'); if (l.Length < 4) return text;
        var sc = l.Select(x => ws.Sum(w => w.In(x)) + 0.01).ToArray(); var keep = new bool[l.Length]; keep[0] = true; int used = l[0].Length;
        foreach (var i in Enumerable.Range(0, l.Length).OrderByDescending(i => sc[i] + 0.4 * (i > 0 ? sc[i - 1] : 0) + 0.4 * (i + 1 < l.Length ? sc[i + 1] : 0)).ThenBy(i => i)) for (int k = Math.Max(0, i - 1); k <= Math.Min(l.Length - 1, i + 2); k++) if (!keep[k] && used + l[k].Length <= maxChars) { keep[k] = true; used += l[k].Length + 1; }
        var sb = new StringBuilder(); bool gap = false; for (int i = 0; i < l.Length; i++) if (keep[i]) { if (gap) sb.Append("…\n"); gap = false; sb.Append(l[i]).Append('\n'); } else gap = true; if (gap) sb.Append('…'); return sb.ToString().TrimEnd('\n');
    }

    /// <summary>كلمة بحث: نفسها، جذرها (encrypted ← encrypt)، ومرادفاتها الشائعة في الكود.</summary>
    sealed class Term
    {
        static readonly string[][] Syn =
        {
            new[] { "hide", "hidden", "redact", "mask", "censor" }, new[] { "encrypt", "protect", "cipher", "crypt" }, new[] { "decrypt", "unprotect" }, new[] { "delete", "remove", "erase", "drop" }, new[] { "create", "add", "new", "make" }, new[] { "store", "save", "persist", "write" }, new[] { "load", "read", "open", "fetch" },
            new[] { "error", "exception", "fail", "throw" }, new[] { "login", "signin", "auth", "authenticate" }, new[] { "circular", "cycle", "cyclic" }, new[] { "secret", "password", "credential", "token" }, new[] { "language", "locale", "lang", "translate", "i18n" }, new[] { "config", "setting", "option", "preference" }, new[] { "verify", "validate", "check" },
            new[] { "start", "launch", "run", "begin" }, new[] { "stop", "cancel", "abort", "kill" }, new[] { "undo", "rollback", "revert", "restore" }, new[] { "compare", "diff" }, new[] { "draw", "render", "paint" }, new[] { "folder", "directory", "dir" }, new[] { "detect", "identify", "recognize" }, new[] { "executable", "binary" }, new[] { "database", "sqlite", "sql" },
            new[] { "request", "http", "api" }, new[] { "sort", "order", "rank" }, new[] { "switch", "toggle", "change" }, new[] { "duplicate", "dedupe", "unique" }, new[] { "image", "picture", "bitmap", "png" }, new[] { "sign", "signature", "signed" }, new[] { "parse", "tokenize" },
        };
        public readonly string Text; readonly string _stem; readonly List<string> _syn = new(); public double Idf = 1;
        public Term(string t)
        {
            Text = t; _stem = Stem(t); foreach (var g in Syn) if (g.Any(x => Stem(x) == _stem)) _syn.AddRange(g.Select(Stem).Where(x => x != _stem)); 
        }
        static string Stem(string t)
        {
            t = t.ToLowerInvariant(); if (t.Any(c => c > 127 || c == '_')) return t; foreach (var (e, r) in new[] { ("ations", "at"), ("ation", "at"), ("ies", "y"), ("ied", "y"), ("ings", ""), ("ing", ""), ("ers", ""), ("ed", ""), ("es", ""), ("s", ""), ("e", "") }) if (t.EndsWith(e) && t.Length - e.Length >= 4 && !t.EndsWith("ss")) { t = t[..^e.Length] + r; break; }
            return t.Length > 5 && t[^1] == t[^2] ? t[..^1] : t;
        }
        static string F(string x) => "\"" + x + "\"" + (x.Length > 3 ? "*" : "");
        public string OwnFts => F(_stem); public string Fts => string.Join(" OR ", _syn.Prepend(_stem).Select(F));
        static bool Has(string hay, string w) { for (int i = 0; (i = hay.IndexOf(w, i, StringComparison.OrdinalIgnoreCase)) >= 0; i++) if (i == 0 || !char.IsLetter(hay[i - 1]) || char.IsUpper(hay[i]) && char.IsLower(hay[i - 1])) return true; return false; }
        public double In(string hay) => hay.Length == 0 ? 0 : Has(hay, _stem) ? 1 : _syn.Any(x => Has(hay, x)) ? 0.6 : 0;
    }

    static bool IsTest(string p) => Regex.IsMatch(p, @"(^|/)(tests?|__tests__|specs?|testdata|fixtures)/|\.(test|spec)\.|Tests?\.\w+$", RegexOptions.IgnoreCase);

    static string? ReadLines(string root, string rel, int from, int to)
    {
        try
        {
            var full = SafePaths.Inside(root, rel);
            from = Math.Max(1, from); var l = File.ReadLines(full).Skip(from - 1).Take(to - from + 1).ToList(); // لا يحمّل الملف كله
            return l.Count == 0 ? null : string.Join('\n', l);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }
}

public sealed class ContextBuilder
{
    public const int DefaultBudget = 6000;
    readonly SearchService _search;
    public ContextBuilder(SearchService s) { _search = s; }

    /// <param name="alreadySent">مفاتيح مقاطع أُرسلت سابقاً (project|path|start) فلا تتكرر.</param>
    public async Task<ContextPackage> BuildAsync(string query, IReadOnlyCollection<Guid>? projectIds = null, int budgetTokens = DefaultBudget,
        ISet<string>? alreadySent = null, CancellationToken ct = default, bool compact = false)
    {
        var found = await _search.SearchAsync(query, projectIds, 60, ct);
        var picked = new List<CodeChunk>(); int used = 0; bool truncated = false;
        double cut = found.Count > 0 ? found[0].Score * 0.42 : 0; // ما دونه غالباً لا علاقة له بالسؤال
        var more = new List<CodeChunk>();
        foreach (var c in found)
        {
            if (compact && c.Score < cut) break;
            var key = Key(c);
            if (alreadySent?.Contains(key) == true) continue;
            var text = compact ? Dedent(Compress(SearchService.Focus(c.Text, query, picked.Count == 0 ? 1800 : picked.Count < 3 ? 1400 : 700))) : Compress(c.Text);
            int cost = TokenEstimator.Estimate(text) + 20;
            if (used + cost > budgetTokens) { truncated = true; more.Add(c); continue; }
            picked.Add(c with { Text = text }); used += cost;
        }
        var sb = new StringBuilder();
        if (compact) foreach (var c in picked) sb.Append(c.Project).Append('/').Append(c.FilePath).Append(':').Append(c.StartLine).Append('-').Append(c.EndLine).Append('\n').Append(c.Text).Append("\n\n");
        else {
        sb.AppendLine($"# Locally retrieved context for: {query}");
        sb.AppendLine("> Note: these are selected snippets only, not the whole project. If insufficient, request more retrieval.");
        foreach (var c in picked)
        {
            sb.AppendLine().AppendLine($"## [{c.Project}] {c.FilePath}:{c.StartLine}-{c.EndLine} ({c.Reason})").AppendLine("```").AppendLine(c.Text).AppendLine("```");
        } }
        var rendered = sb.ToString();
        return new ContextPackage(query, picked, picked.Select(p => p.Project).Distinct().ToList(),
            picked.Select(p => (p.Project, p.FilePath)).Distinct().Count(), TokenEstimator.Estimate(rendered), budgetTokens, truncated, rendered) { More = more };
    }

    public static string Key(CodeChunk c) => $"{c.Project}|{c.FilePath}|{c.StartLine}";

    /// <summary>يحذف المسافة البادئة المشتركة (لا يغيّر المعنى).</summary>
    public static string Dedent(string t)
    {
        var l = t.Split('\n'); int m = l.Where(x => x.Trim().Length > 0).Select(x => x.Length - x.TrimStart(' ', '\t').Length).DefaultIfEmpty(0).Min();
        return string.Join('\n', l.Select(x => { x = x.TrimEnd('\r', ' ', '\t'); if (x.Length < m) return ""; x = x[m..]; int i = 0; while (i < x.Length && x[i] == ' ') i++; return i >= 4 ? new string(' ', i / 2) + x[i..] : x; }));
    }

    /// <summary>ضغط خفيف: إزالة الأسطر الفارغة المتتالية ومسافات نهاية السطر.</summary>
    public static string Compress(string t)
    {
        var sb = new StringBuilder(); bool blank = false;
        foreach (var raw in t.Split('\n'))
        {
            var l = raw.TrimEnd('\r', ' ', '\t');
            if (l.Length == 0) { if (blank) continue; blank = true; } else blank = false;
            sb.AppendLine(l);
        }
        return sb.ToString().TrimEnd();
    }
}
