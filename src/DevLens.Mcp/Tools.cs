using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevLens.CodeIntelligence;
using DevLens.Core;
using DevLens.Database;
using DevLens.MergeEngine;
using DevLens.ProjectGraph;
using DevLens.ReverseEngineering;
using Microsoft.EntityFrameworkCore;

namespace DevLens.Mcp;

/// <summary>أدوات MCP. لا تكتب على ملفات المستخدم أبداً: التعديل اقتراح ينتظر الموافقة في التطبيق.</summary>
public sealed class McpTools
{
    readonly IDbFactory _f; readonly string _data; readonly SearchService _search; readonly ContextBuilder _ctx; readonly Indexer _idx;
    readonly bool _remember; readonly HashSet<string> _seen = new();
    /// <param name="remember">عميل واحد لكل عملية (stdio): لا نعيد إرسال مقطع أُرسل ولم يتغير.</param>
    public McpTools(string data, bool remember = true)
    {
        _remember = remember;
        _data = data; _f = new DbFactory(Path.Combine(data, "devlens.db"));
        _search = new SearchService(_f); _ctx = new ContextBuilder(_search); _idx = new Indexer(_f);
    }

    public static readonly string Instructions = "Local code index, project memory, reverse engineering and project merging. Rules:\n" + string.Join("\n", SkillBook.Rules.Select((r, i) => $"{i + 1}. {r}"));

    static JsonObject S(string? d = null) => d == null ? new() { ["type"] = "string" } : new() { ["type"] = "string", ["description"] = d };
    static JsonObject N() => new() { ["type"] = "integer" };
    static JsonObject T(string name, string desc, string req, params (string Name, JsonObject Schema)[] props)
    {
        var p = new JsonObject(); foreach (var (n, s) in props) p[n] = s;
        return new() { ["name"] = name, ["description"] = desc, ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = p, ["required"] = new JsonArray(req.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(r => (JsonNode)r!).ToArray()) } };
    }

    static JsonObject Arr(params string[] p) { var o = new JsonObject(); foreach (var x in p) o[x] = S(); return new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object", ["properties"] = o } }; }
    public JsonArray List() => new()
    {
        T("devlens_skill", "Load a short playbook before a task: " + string.Join(", ", SkillBook.All(_data).Select(k => k.Name)), "name", ("name", S())),
        T("devlens_projects", "List projects, or summarise one.", "", ("project", S())),
        T("devlens_context", "Best code for a question. Start here.", "query", ("query", S()), ("project", S()), ("budget_tokens", N()), ("fresh", B())),
        T("devlens_outline", "Symbols of a file, or contents of a folder.", "project", ("project", S()), ("path", S())),
        T("devlens_read", "Read symbols (a,b,c) or a line range.", "project path", ("project", S()), ("path", S()), ("symbol", S()), ("from", N()), ("to", N()), ("fresh", B())),
        T("devlens_search", "Locations matching text or a symbol name.", "query", ("query", S()), ("project", S()), ("limit", N())),
        T("devlens_changes", "Re-index; list files changed since last time.", "project", ("project", S())),
        T("devlens_memory", "Read notes; with topic+text, save one (max 2000 chars; empty text deletes).", "project", ("project", S()), ("topic", S()), ("text", S()), ("query", S())),
        T("devlens_cache_put", "Store code from elsewhere so it can be queried here.", "project files", ("project", S()), ("files", Arr("path", "content"))),
        T("devlens_propose_edit", "Propose a file change for approval; with only id, its status.", "", ("project", S()), ("path", S()), ("old_text", S()), ("new_text", S()), ("new_content", S()), ("reason", S()), ("id", N())),
        T("devlens_map", "Module dependencies of a project, or comparison with project_b.", "project", ("project", S()), ("path", S()), ("project_b", S()), ("path_b", S())),
        T("devlens_binary", "Reverse engineer a program without running it. view: overview | functions | code | asm | strings | uses | diff. name = function/Type.Method/filter. Empty path = last file opened in the app.", "", ("path", S()), ("view", S()), ("name", S()), ("path_b", S())),
        T("devlens_build", "New project made from parts of others. No arguments: current one. To suggest: changes (action add|modify|skip|note) and up to 8 short questions in the user's language. The user approves and builds in the app.", "", ("id", N()), ("changes", Arr("path", "action", "note")), ("questions", new JsonObject { ["type"] = "array", ["items"] = S() }), ("note", S())),
    };
    /// <summary>نفس المهارات كـ prompts: تظهر كأوامر جاهزة في البرامج التي تدعمها.</summary>
    public JsonArray Prompts() => new(SkillBook.All(_data).Select(k => (JsonNode)new JsonObject { ["name"] = k.Name, ["description"] = k.En, ["arguments"] = new JsonArray(new JsonObject { ["name"] = "request", ["description"] = "What you want", ["required"] = false }) }).ToArray());
    public JsonObject? Prompt(string? name, string? request) => SkillBook.All(_data).FirstOrDefault(k => k.Name == name) is not { } k ? null : new() { ["description"] = k.En, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = new JsonObject { ["type"] = "text", ["text"] = (string.IsNullOrWhiteSpace(request) ? k.En : request) + $"\n\nFollow this DevLens skill:\n{k.Body}" } }) };
    static JsonObject B() => new() { ["type"] = "boolean" };

    async Task<Project?> Proj(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        await using var db = _f.Create(); var all = await db.Projects.AsNoTracking().Where(p => !p.IsArchived).ToListAsync();
        var hit = all.Where(p => p.RootPath.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList(); // names can repeat: a full folder path also works
        if (hit.Count == 0) hit = all.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hit.Count == 0) hit = all.Where(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return hit.Count == 1 ? hit[0] : hit.Count == 0 ? null : throw new InvalidOperationException("Several projects match; pass the folder path instead: " + string.Join(" | ", hit.Select(p => p.RootPath)));
    }
    async Task<Project> Need(string? name)
    {
        var p = await Proj(name) ?? throw new InvalidOperationException("Project not found (see devlens_projects).");
        if (p.Status is IndexStatus.NotIndexed or IndexStatus.Failed) { if (!Directory.Exists(p.RootPath)) throw new InvalidOperationException($"Folder not reachable (drive disconnected?): {p.RootPath}"); await _idx.IndexAsync(p.Id); p = (await Proj(p.RootPath))!; } return p;
    }
    async Task<Project?> Opt(string? name) => string.IsNullOrWhiteSpace(name) ? null : await Need(name);
    static long FileTokens(string root, string rel) { try { return new FileInfo(SafePaths.Inside(root, rel)).Length * 10 / 38; } catch (Exception e) when (e is IOException or InvalidOperationException) { return 0; } }
    long _full; // حجم الملفات الكاملة التي أُخذ منها الجواب الحالي
    bool Sent(string key, string text) { if (!_remember) return false; var k = key + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16]; return !_seen.Add(k); }
    static string Cap(string s, int n = 8000) => s.Length > n ? s[..n] + "\n…(truncated; narrow your request)" : s;
    static string Norm(string? p) => (p ?? "").Replace('\\', '/').Trim('/');
    static bool Allowed(string rel) => LanguageDetector.Detect(rel) != "" && !Secrets.IsSecretFile(rel) && !rel.Split('/').Any(x => x.Equals(".git", StringComparison.OrdinalIgnoreCase));

    /// <summary>كل المخرجات تمر على إخفاء الأسرار.</summary>
    public async Task<string> CallAsync(string name, JsonObject a)
    {
        _full = 0; var r = Secrets.Redact(await Run(Alias(name, a), a)); long sent = TokenEstimator.Estimate(r);
        if (_full > 0)
            try
            {
                await using var db = _f.Create(); var day = DateTime.UtcNow.ToString("yyyy-MM-dd");
                await db.Database.ExecuteSqlRawAsync("INSERT INTO TokenStats(Day,Tool,Calls,Sent,Full) VALUES({0},{1},1,{2},{3}) ON CONFLICT(Day,Tool) DO UPDATE SET Calls=Calls+1, Sent=Sent+excluded.Sent, Full=Full+excluded.Full", day, name, sent, Math.Max(_full, sent));
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException) { }
        return r;
    }
    /// <summary>أسماء الأدوات القديمة تبقى تعمل، لكنها لا تُعرض (توفير في كل محادثة).</summary>
    static string Alias(string n, JsonObject a)
    {
        switch (n)
        {
            case "devlens_projects": return a["project"] == null ? "devlens_list_projects" : "devlens_project_summary";
            case "devlens_memory": return a["topic"] != null && a["text"] != null ? "devlens_memory_save" : "devlens_memory_get";
            case "devlens_propose_edit": return a["path"] == null ? "devlens_proposal_status" : n;
            case "devlens_map": if (a["project_b"] == null) return "devlens_graph"; a["project_a"] = a["project"]?.DeepClone(); a["path_a"] = a["path"]?.DeepClone(); return "devlens_compare";
            case "devlens_analyze_binary": case "devlens_last_binary_report": return "devlens_binary";
            default: return n;
        }
    }

    async Task<string> Run(string name, JsonObject a)
    {
        string? G(string k) => a[k]?.GetValue<object>()?.ToString();
        int I(string k, int d, int min, int max) => int.TryParse(G(k), out var v) ? Math.Clamp(v, min, max) : d;
        switch (name)
        {
            case "devlens_skill": { var all = SkillBook.All(_data); var k = all.FirstOrDefault(x => x.Name == (G("name") ?? "").Trim().ToLowerInvariant()); return k == null ? "Skills:\n" + string.Join("\n", all.Select(x => $"- {x.Name}: {x.En}")) : $"# {k.Name}: {k.En}\n{k.Body}"; }
            case "devlens_list_projects":
                {
                    await using var db = _f.Create(); var ps = await db.Projects.AsNoTracking().Where(p => !p.IsArchived).OrderBy(p => p.Name).ToListAsync();
                    return ps.Count == 0 ? "No projects yet." : string.Join("\n", ps.Select(p => $"- {p.Name}{(ps.Count(x => x.Name == p.Name) > 1 ? $" (path: {p.RootPath})" : "")} [{p.Status}] {string.Join(",", p.LanguagesJson == null ? Array.Empty<string>() : JsonSerializer.Deserialize<Dictionary<string, int>>(p.LanguagesJson)!.Select(l => $"{l.Key}:{l.Value}"))}"));
                }
            case "devlens_project_summary":
                {
                    var p = await Need(G("project")); if (p.SummaryJson == null) return "Not indexed yet (use devlens_changes).";
                    var s = JsonSerializer.Deserialize<ProjectSummary>(p.SummaryJson)!; var sb = new StringBuilder();
                    sb.AppendLine($"{p.Name}: {s.FileCount} files, {s.SymbolCount} symbols. {string.Join(", ", s.Languages.Select(l => $"{l.Key} {l.Value}f/{s.LinesByLanguage[l.Key]}L"))}");
                    if (s.Frameworks.Length > 0) sb.AppendLine("Frameworks: " + string.Join(", ", s.Frameworks));
                    if (s.EntryPoints.Length > 0) sb.AppendLine("Entry: " + string.Join(", ", s.EntryPoints.Take(8)));
                    await using (var db = _f.Create())
                    {
                        // لمشروع مفتوح المصدر: الترخيص، وصفه، كيف يُبنى، وأكبر ملفاته
                        sb.AppendLine("License: " + MergePlanner.DetectLicense(p.RootPath)); var rd = Directory.EnumerateFiles(p.RootPath, "README*").FirstOrDefault(); if (rd != null) { var line = File.ReadLines(rd).Take(60).Select(x => x.Trim()).FirstOrDefault(x => x.Length > 40 && char.IsLetter(x[0])); if (line != null) sb.AppendLine("About: " + (line.Length > 250 ? line[..250] + "…" : line)); }
                        var bf = new[] { "package.json", "Makefile", "CMakeLists.txt", "Cargo.toml", "go.mod", "pyproject.toml", "pom.xml", "build.gradle", "Dockerfile" }.Where(x => File.Exists(Path.Combine(p.RootPath, x))).ToList(); if (bf.Count > 0) sb.AppendLine("Build files: " + string.Join(", ", bf));
                        var big = await db.Files.AsNoTracking().Where(x => x.ProjectId == p.Id && x.LineCount > 300).OrderByDescending(x => x.LineCount).Take(6).Select(x => x.RelativePath + " " + x.LineCount + "L").ToListAsync(); if (big.Count > 0) sb.AppendLine("Largest: " + string.Join(", ", big));
                    }
                    foreach (var m in s.Modules.Take(20)) sb.AppendLine($"  {m.Name}/ {m.Files}f: {string.Join(", ", m.TopSymbols.Take(5))}");
                    if (s.TopExternalDeps.Length > 0) sb.AppendLine("Deps: " + string.Join(", ", s.TopExternalDeps.Take(10)));
                    return sb.ToString();
                }
            case "devlens_outline":
                {
                    var p = await Need(G("project")); var path = Norm(G("path")); await using var db = _f.Create();
                    var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.ProjectId == p.Id && x.RelativePath == path);
                    if (file != null)
                    {
                        _full = FileTokens(p.RootPath, path);
                        var syms = await db.Symbols.AsNoTracking().Where(s => s.ProjectId == p.Id && s.FilePath == path && s.Kind != SymbolKind.Namespace).OrderBy(s => s.StartLine).Take(300).ToListAsync();
                        return $"{path} ({file.LineCount} lines)\n" + string.Join("\n", syms.Select(s => $"{s.StartLine}{(s.Container != null ? "  " : " ")}{(s.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct or SymbolKind.Enum && !(s.Signature ?? "").Contains(s.Kind.ToString(), StringComparison.OrdinalIgnoreCase) ? s.Kind.ToString().ToLowerInvariant() + " " : "")}{Slim(s.Signature ?? s.Name)}")) + (syms.Count == 300 ? "\n…(first 300; use devlens_search)" : "");
                    }
                    var pre = path == "" ? "" : path + "/";
                    var files = (await db.Files.AsNoTracking().Where(x => x.ProjectId == p.Id).Select(x => new { x.RelativePath, x.LineCount }).ToListAsync()).Where(x => x.RelativePath.StartsWith(pre, StringComparison.Ordinal)).ToList();
                    if (files.Count == 0) return "Nothing indexed at that path.";
                    var dirs = files.Where(x => x.RelativePath[pre.Length..].Contains('/')).GroupBy(x => x.RelativePath[pre.Length..].Split('/')[0]).Select(g => $"{g.Key}/ ({g.Count()} files)");
                    var direct = files.Where(x => !x.RelativePath[pre.Length..].Contains('/')).OrderBy(x => x.RelativePath).Select(x => $"{x.RelativePath[pre.Length..]} {x.LineCount}L");
                    return Cap(string.Join("\n", dirs.Concat(direct).Take(200)), 5000);
                }
            case "devlens_read":
                {
                    var p = await Need(G("project")); var path = Norm(G("path")); await using var db = _f.Create();
                    if (!await db.Files.AnyAsync(x => x.ProjectId == p.Id && x.RelativePath == path)) return "File is not in the index.";
                    var full = SafePaths.Inside(p.RootPath, path); _full = FileTokens(p.RootPath, path); var ranges = new List<(int F, int T)>(); var sb = new StringBuilder(); bool fresh = G("fresh")?.ToLowerInvariant() == "true";
                    var names = (G("symbol") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (names.Length > 0)
                    {
                        var all = await db.Symbols.AsNoTracking().Where(s => s.ProjectId == p.Id && s.FilePath == path && s.Kind != SymbolKind.Namespace).OrderBy(s => s.StartLine).ToListAsync();
                        foreach (var n in names.Take(20))
                        {
                            var hit = all.Where(s => s.Name == n || s.Container + "." + s.Name == n).ToList(); if (hit.Count == 0) { sb.AppendLine($"{n}: not found; see devlens_outline."); continue; }
                            foreach (var h in hit.Take(6)) ranges.Add((h.StartLine, h.EndLine > h.StartLine || h.Origin == "parser" ? h.EndLine : (all.FirstOrDefault(s => s.StartLine > h.StartLine)?.StartLine - 1) ?? h.StartLine + 59));
                        }
                    }
                    else { int f = I("from", 1, 1, int.MaxValue); ranges.Add((f, I("to", f + 79, 1, int.MaxValue))); }
                    foreach (var (f, t0) in ranges)
                    {
                        int t = Math.Min(t0, f + 299); var l = File.ReadLines(full).Skip(f - 1).Take(t - f + 1).Select(x => x.Length > 2000 ? x[..2000] + " …" : x).ToList(); if (l.Count == 0) { sb.AppendLine("Empty range."); continue; }
                        var text = string.Join("\n", l); if (Sent(p.Id + path + ":" + f, text) && !fresh) { sb.AppendLine($"{path}:{f}-{f + l.Count - 1} unchanged, already sent above."); continue; }
                        sb.Append($"{path}:{f}-{f + l.Count - 1}\n{text}\n"); if (t < t0) sb.AppendLine($"…(continues to line {t0})");
                    }
                    return Cap(sb.ToString().TrimEnd(), 24000);
                }
            case "devlens_search":
                {
                    var p = await Opt(G("project")); var terms = SearchService.Terms(G("query") ?? ""); var r = await _search.SearchAsync(G("query") ?? "", p != null ? new[] { p.Id } : null, I("limit", 8, 1, 30)); if (r.Count == 0) return "No matches.";
                    foreach (var f in r.Select(c => (c.Project, c.FilePath)).Distinct()) if ((p?.RootPath ?? await Root(f.Project)) is { } root) _full += FileTokens(root, f.FilePath);
                    // سطر لكل نتيجة: المكان والسطر المطابق
                    return Cap(string.Join("\n", r.Select(c => { var ls = c.Text.Split('\n'); int at = Array.FindIndex(ls, x => terms.Any(t => x.Contains(t, StringComparison.OrdinalIgnoreCase))); if (at < 0) at = 0; var line = ls[at].Trim(); return $"{(p == null ? c.Project + "/" : "")}{c.FilePath}:{c.StartLine + at} {(c.Reason == "text" ? "" : "[" + c.Reason + "] ")}{(line.Length > 140 ? line[..140] + "…" : line)}"; })), 5000);
                }
            case "devlens_context":
                {
                    var p = await Opt(G("project")); var pk = await _ctx.BuildAsync(G("query") ?? "", p != null ? new[] { p.Id } : null, I("budget_tokens", 1500, 300, 12000), compact: true); if (pk.Chunks.Count == 0) return "No relevant code found.";
                    bool fresh = G("fresh")?.ToLowerInvariant() == "true"; var sb = new StringBuilder(); foreach (var f in pk.Chunks.Select(c => (c.Project, c.FilePath)).Distinct()) if ((p?.RootPath ?? await Root(f.Project)) is { } root) _full += FileTokens(root, f.FilePath);
                    foreach (var c in pk.Chunks) { var head = $"{(p == null ? c.Project + "/" : "")}{c.FilePath}:{c.StartLine}-{c.EndLine}"; if (Sent("ctx" + c.Project + head, c.Text) && !fresh) sb.Append(head).Append(" already sent above.\n"); else sb.Append(head).Append('\n').Append(c.Text).Append("\n\n"); }
                    if (pk.More.Count > 0) sb.Append("Also: ").AppendJoin(", ", pk.More.Take(12).Select(c => $"{(p == null ? c.Project + "/" : "")}{c.FilePath}:{c.StartLine}-{c.EndLine}"));
                    return sb.ToString().TrimEnd();
                }
            case "devlens_find_symbol":
                {
                    var p = await Opt(G("project")); var n = G("name") ?? ""; await using var db = _f.Create();
                    var q = db.Symbols.AsNoTracking().Where(s => EF.Functions.Like(s.Name, "%" + n + "%") && s.Kind != SymbolKind.Namespace); if (p != null) q = q.Where(s => s.ProjectId == p.Id);
                    var res = await q.Take(30).ToListAsync(); var names = await db.Projects.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name);
                    return res.Count == 0 ? "No symbols." : string.Join("\n", res.Select(s => $"[{names[s.ProjectId]}] {s.Kind} {(s.Container != null ? s.Container + "." : "")}{s.Name} {s.FilePath}:{s.StartLine}"));
                }
            case "devlens_changes":
                {
                    var p = await Need(G("project")); Dictionary<string, string> before;
                    await using (var db = _f.Create()) before = await db.Files.AsNoTracking().Where(x => x.ProjectId == p.Id).ToDictionaryAsync(x => x.RelativePath, x => x.Hash);
                    var run = await _idx.IndexAsync(p.Id); if (run.Error != null) return "Index failed: " + run.Error;
                    await using var db2 = _f.Create(); var after = await db2.Files.AsNoTracking().Where(x => x.ProjectId == p.Id).ToDictionaryAsync(x => x.RelativePath, x => x.Hash);
                    if (before.Count == 0) return $"First index: {after.Count} files.";
                    var lines = after.Where(x => !before.ContainsKey(x.Key)).Select(x => "A " + x.Key).Concat(after.Where(x => before.TryGetValue(x.Key, out var h) && h != x.Value).Select(x => "M " + x.Key)).Concat(before.Keys.Where(k => !after.ContainsKey(k)).Select(k => "D " + k)).ToList();
                    return lines.Count == 0 ? "No changes." : Cap(string.Join("\n", lines), 4000);
                }
            case "devlens_memory_save":
                {
                    var p = await Need(G("project")); var topic = (G("topic") ?? "").Trim(); var text = Secrets.Redact(G("text") ?? "");
                    if (topic.Length is 0 or > 80 || text.Length > 2000) return "topic: 1-80 chars, text: up to 2000 chars.";
                    await using var db = _f.Create(); var m = await db.Memory.FirstOrDefaultAsync(x => x.ProjectId == p.Id && x.Topic == topic);
                    if (text.Length == 0) { if (m != null) db.Memory.Remove(m); await db.SaveChangesAsync(); return "Deleted."; }
                    if (m == null) { if (await db.Memory.CountAsync(x => x.ProjectId == p.Id) >= 100) return "Memory is full (100 notes); merge or delete some."; db.Memory.Add(m = new MemoryNote { ProjectId = p.Id, Topic = topic }); }
                    m.Text = text; m.UpdatedUtc = DateTime.UtcNow; await db.SaveChangesAsync(); return "Saved.";
                }
            case "devlens_memory_get":
                {
                    var p = await Need(G("project")); var q = G("query"); await using var db = _f.Create();
                    var all = await db.Memory.AsNoTracking().Where(x => x.ProjectId == p.Id).OrderByDescending(x => x.UpdatedUtc).ToListAsync(); if (all.Count == 0) return "No notes yet.";
                    var sel = string.IsNullOrWhiteSpace(q) ? all : all.Where(x => (x.Topic + " " + x.Text).Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
                    var sb = new StringBuilder("Topics: " + string.Join(", ", all.Select(x => x.Topic)) + "\n");
                    foreach (var m in sel) { if (sb.Length + m.Text.Length > 4000) { sb.AppendLine("…(use query to see more)"); break; } sb.AppendLine($"## {m.Topic} ({m.UpdatedUtc:yyyy-MM-dd})\n{m.Text}"); }
                    return sb.ToString();
                }
            case "devlens_cache_put": return await CachePut(G("project"), a["files"] as JsonArray);
            case "devlens_propose_edit": return await Propose(await Need(G("project")), Norm(G("path")), G("old_text"), G("new_text"), G("new_content"), G("reason"));
            case "devlens_proposal_status":
                {
                    await using var db = _f.Create(); var id = I("id", 0, 0, int.MaxValue);
                    var l = await db.PendingEdits.AsNoTracking().Where(x => id == 0 || x.Id == id).OrderByDescending(x => x.Id).Take(10).Select(x => new { x.Id, x.Path, x.Status }).ToListAsync();
                    return l.Count == 0 ? "No proposals." : string.Join("\n", l.Select(x => $"#{x.Id} {x.Path}: {x.Status}"));
                }
            case "devlens_compare":
                {
                    var pa = await Need(G("project_a")); var pb = await Need(G("project_b"));
                    var r = await RelationAnalyzer.AnalyzeAsync(_f, pa.Id, Norm(G("path_a")), pb.Id, Norm(G("path_b"))); return r.Text + $"Suggested relation: {r.Suggested}";
                }
            case "devlens_graph":
                {
                    var p = await Need(G("project")); var g = await ModuleGraph.BuildAsync(_f, p.Id);
                    return Cap($"Modules: {string.Join(", ", g.Modules.Take(60))}\n" + string.Join("\n", g.Edges.Take(80).Select(e => $"{e.From} -> {e.To} ({e.Count})")) + "\nCycles: " + (g.Cycles.Count == 0 ? "none" : string.Join(" | ", g.Cycles.Select(c => string.Join(",", c)))), 5000);
                }
            case "devlens_binary":
                {
                    var path = G("path") ?? ""; if (path == "") { var lf = Path.Combine(_data, "last-binary.txt"); if (!File.Exists(lf)) return "No binary opened in the app yet; give a path."; path = File.ReadAllText(lf).Trim(); }
                    if (BadBinary(path) is { } bad) return bad; if (!File.Exists(path)) return "File not found."; var q = G("name") ?? "";
                    var b = BinarySession.Open(path); _full = b.Report.Size * 10 / 38 / 4; // تقدير متحفظ جداً لحجم الملف كنص
                    switch (G("view")?.ToLowerInvariant() ?? "overview")
                    {
                        case "functions": return Cap(b.Functions(q), 5000); case "code": return Cap(b.Code(q), 9000); case "asm": return Cap(b.Code(q, true), 14000); case "strings": return Cap(b.FindStrings(q), 5000); case "uses": return Cap(b.Uses(q), 4000);
                        case "diff": { var o = G("path_b") ?? ""; return BadBinary(o) ?? (File.Exists(o) ? Cap(BinarySession.Compare(path, o), 7000) : "path_b not found."); }
                        default: return Cap(b.Overview(), 5000);
                    }
                }
            case "devlens_build": return await Build(I("id", 0, 0, int.MaxValue), a["changes"] as JsonArray, a["questions"] as JsonArray, G("note"));
        }
        throw new InvalidOperationException("Unknown tool.");
    }

    /// <summary>توقيع مختصر: بلا public/async وبلا مسافات زائدة (الأنواع والمعاملات تبقى).</summary>
    static string Slim(string s) => System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(s, @"\b(public|private|internal|protected|async|sealed|partial|readonly|export|default)\s+|CancellationToken \w+( = default)?(, )?", ""), @"\s+|, (?=\))", m => m.Value[0] == ',' ? "" : " ").Trim();
    readonly Dictionary<string, string> _roots = new();
    async Task<string?> Root(string project) { if (_roots.TryGetValue(project, out var r)) return r; await using var db = _f.Create(); var p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Name == project && !x.IsArchived); return p == null ? null : _roots[project] = p.RootPath; }
    static string? BadBinary(string path)
    {
        if (path.StartsWith(@"\\") || path.StartsWith("//") || !Path.IsPathFullyQualified(path)) return "Give an absolute local path (network paths are not allowed).";
        return new[] { ".exe", ".dll", ".sys", ".ocx", ".cpl", ".scr", ".efi", ".so", ".elf", ".dylib", ".node", ".pyd", ".asar" }.Contains(Path.GetExtension(path).ToLowerInvariant()) ? null : "Only executable/library files can be analysed.";
    }

    /// <summary>الذكاء الاصطناعي يقترح فقط. الموافقة والبناء من التطبيق.</summary>
    async Task<string> Build(int id, JsonArray? changes, JsonArray? questions, string? note)
    {
        await using var db = _f.Create(); var s = await db.Builds.Where(b => id == 0 || b.Id == id).OrderByDescending(b => b.UpdatedUtc).FirstOrDefaultAsync(); if (s == null) return "The user has not started a new project in DevLens yet.";
        var parts = JsonSerializer.Deserialize<List<BuildPart>>(s.PartsJson)!; if (parts.Count == 0) return "No parts chosen yet.";
        if (changes != null || questions != null || note != null)
        {
            if (s.Status is not ("picking" or "review")) return $"The user already moved on (status: {s.Status}); suggestions are closed. " + (s.Status == "built" ? "Use devlens_propose_edit on the new project." : "");
            var ch = (changes ?? new()).Take(200).Select(c => new AiChange(Norm(c?["path"]?.GetValue<string>()), (c?["action"]?.GetValue<string>() ?? "note").ToLowerInvariant(), Clip(c?["note"]?.GetValue<string>(), 700))).Where(c => c.Path != "" && !c.Path.Contains("..") && !c.Path.Contains(':') && c.Action is "add" or "modify" or "skip" or "note").ToList();
            if (changes != null) s.ChangesJson = JsonSerializer.Serialize(ch); if (questions != null) s.AiQuestionsJson = JsonSerializer.Serialize(questions.Take(8).Select(q => Clip(q?.GetValue<string>(), 200)).Where(q => q != "")); if (note != null) s.AiNote = Clip(note, 1500);
            s.UpdatedUtc = DateTime.UtcNow; await db.SaveChangesAsync(); return $"Shown to the user in build #{s.Id}: {ch.Count} change(s) on the tree. They decide in the app.";
        }
        var names = await db.Projects.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name); var qs = JsonSerializer.Deserialize<List<BuildQuestion>>(s.QuestionsJson)!; var sb = new StringBuilder($"Build #{s.Id} \"{s.Name}\" [{s.Status}] {s.Idea}\nParts: {string.Join(" + ", parts.Select(p => $"{names.GetValueOrDefault(p.ProjectId)} ({(p.Paths.Contains("") ? "all" : string.Join(", ", p.Paths.Take(12)))})"))}\n");
        foreach (var q in qs.Where(q => q.Answer != "")) sb.AppendLine($"- {q.En}: {q.Options.FirstOrDefault(o => o.Value == q.Answer)?.En ?? q.Answer}"); if (s.Status == "built") return sb.Append($"Built at {s.Output} as project \"{s.Name}\". Read DEVLENS_BUILD.md there for what is left; write code with devlens_propose_edit.").ToString();
        var plan = await new Composer(_f).PlanAsync(parts, ComposeOptions.From(qs), JsonSerializer.Deserialize<List<AiChange>>(s.ChangesJson)); if (plan.Blocker != null) return sb + plan.Blocker;
        sb.AppendLine($"Result: {plan.Count("base")} base, {plan.Count("add", "dep")} added, {plan.Count("merged", "rewrite")} adjusted, {plan.Count("skip")} left out"); foreach (var g in plan.Items.Where(i => i.Action != "base").GroupBy(i => (i.Action, D: i.Path.Contains('/') ? i.Path[..i.Path.LastIndexOf('/')] : ".")).Take(60)) sb.AppendLine($"{g.Key.Action} {g.Key.D}/: {string.Join(", ", g.Take(8).Select(i => i.Path[(i.Path.LastIndexOf('/') + 1)..]))}{(g.Count() > 8 ? $" +{g.Count() - 8}" : "")}");
        foreach (var r in plan.Risks.Take(12)) sb.AppendLine("! " + r); return Cap(sb.ToString(), 6000);
        static string Clip(string? t, int n) => t == null ? "" : (t = t.Trim()).Length > n ? t[..n].TrimEnd() + " …" : t;
    }

    async Task<string> CachePut(string? name, JsonArray? files)
    {
        if (string.IsNullOrWhiteSpace(name) || !Regex.IsMatch(name, @"^[\w\- ]{1,60}$") || files == null || files.Count is 0 or > 300) return "project: letters/digits/space/-/_; files: 1-300 items.";
        var root = Path.GetFullPath(Path.Combine(_data, "cache", name.Trim()));
        Project? p; await using (var db = _f.Create()) p = (await db.Projects.ToListAsync()).FirstOrDefault(x => x.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (p != null && !p.RootPath.Equals(root, StringComparison.OrdinalIgnoreCase)) return "That name belongs to a real project; choose another cache name.";
        Directory.CreateDirectory(root); long total = 0; var batch = new List<(string, string)>();
        foreach (var f in files)
        {
            var rel = Norm(f?["path"]?.GetValue<string>()); var text = f?["content"]?.GetValue<string>() ?? "";
            total += text.Length; if (!Allowed(rel) || text.Length > 500_000 || total > 5_000_000) return $"Rejected '{rel}' (unsupported type, secret file or too large). Nothing written.";
            batch.Add((SafePaths.Inside(root, rel), text));
        }
        foreach (var (full, text) in batch) { Directory.CreateDirectory(Path.GetDirectoryName(full)!); await File.WriteAllTextAsync(full, text); }
        if (p == null) { await using var db = _f.Create(); p = new Project { Name = name.Trim(), RootPath = root, SourceLocation = "mcp-cache", Source = ProjectSource.LocalFolder, Description = "Cache filled by AI through MCP" }; db.Projects.Add(p); await db.SaveChangesAsync(); }
        var run = await _idx.IndexAsync(p.Id);
        return run.Error ?? $"Stored {batch.Count} file(s) in '{p.Name}'. Query it with outline/search/read.";
    }

    async Task<string> Propose(Project p, string path, string? oldText, string? newText, string? content, string? reason)
    {
        if (!Allowed(path)) return "That file type cannot be edited through MCP.";
        var full = SafePaths.Inside(p.RootPath, path); var exists = File.Exists(full); await using var db = _f.Create(); var hash = PendingEdit.HashOf(full);
        // تعديل ثانٍ على ملف له اقتراح ينتظر: نبني عليه وندمجهما، وإلا أبطل تطبيقُ الأول الثاني
        var prev = await db.PendingEdits.Where(x => x.ProjectId == p.Id && x.Path == path && x.Status == "pending" && x.BaseHash == hash).OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        if (content == null)
        {
            if (!exists && prev == null || string.IsNullOrEmpty(oldText) || newText == null) return "Give new_content, or old_text + new_text for an existing file.";
            var cur = prev?.NewContent ?? await File.ReadAllTextAsync(full); var crlf = cur.Contains("\r\n");
            string Fit(string s) => crlf ? s.Replace("\r\n", "\n").Replace("\n", "\r\n") : s.Replace("\r\n", "\n");
            var o = Fit(oldText); int at = cur.IndexOf(o, StringComparison.Ordinal);
            if (at < 0 || cur.IndexOf(o, at + 1, StringComparison.Ordinal) >= 0) return "old_text must appear exactly once.";
            content = cur[..at] + Fit(newText) + cur[(at + o.Length)..];
        }
        if (content.Length > 1_000_000) return "Too large.";
        if (prev != null) { prev.NewContent = content; if (!string.IsNullOrWhiteSpace(reason)) { var j = prev.Reason + " + " + reason; prev.Reason = j.Length > 300 ? j[..300] : j; } await db.SaveChangesAsync(); return $"Added to proposal #{prev.Id} for the same file; it waits for the user's approval in DevLens → Approvals. Nothing was written."; }
        if (await db.PendingEdits.CountAsync(x => x.Status == "pending") >= 50) return "Too many pending proposals; ask the user to review them.";
        var e = new PendingEdit { ProjectId = p.Id, Path = path, NewContent = content, BaseHash = hash, Reason = (reason ?? "").Length > 300 ? reason![..300] : reason ?? "" };
        db.PendingEdits.Add(e); await db.SaveChangesAsync();
        return $"Proposal #{e.Id} waiting for the user's approval in DevLens → Approvals. Nothing was written.";
    }
}
