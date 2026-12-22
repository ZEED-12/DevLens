using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DevLens.Core;
using DevLens.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Storage;

namespace DevLens.CodeIntelligence;

public record ModuleInfo(string Name, int Files, int Symbols, string[] Languages, string[] TopSymbols);
public record ProjectSummary(
    Dictionary<string, int> Languages, Dictionary<string, int> LinesByLanguage, string[] Frameworks, string[] EntryPoints,
    string[] ConfigFiles, ModuleInfo[] Modules, string[] TopExternalDeps, string[] ImportantFiles,
    string[][] DuplicateGroups, int FileCount, int SymbolCount, int HeuristicSymbols, int ParserSymbols);

public sealed class Indexer
{
    public const long MaxFileBytes = 25_000_000;
    const int MaxChunk = 60, MinChunk = 10, MaxChunksPerFile = 8000, MaxDataChunks = 40, Batch = 256;
    static readonly Regex EntryRx = new(@"static\s+(?:async\s+)?(?:void|int|Task(?:<int>)?)\s+Main\s*\(|__name__\s*==\s*['""]__main__['""]|^func\s+main\s*\(\s*\)|^\s*fn\s+main\s*\(\s*\)", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly HashSet<string> EntryNames = new(StringComparer.OrdinalIgnoreCase)
        { "Program.cs","main.py","__main__.py","manage.py","index.js","app.js","server.js","main.go","main.rs","main.cpp","main.c","Main.java","App.xaml" };

    readonly IDbFactory _f;
    public Indexer(IDbFactory f) { _f = f; }

    public async Task<AnalysisRun> IndexAsync(Guid projectId, IProgress<IndexProgress>? progress = null, CancellationToken ct = default, bool force = false)
    {
        var run = new AnalysisRun { ProjectId = projectId, StartedUtc = DateTime.UtcNow };
        try
        {
            await using var db = _f.Create();
            var project = await db.Projects.FindAsync(new object[] { projectId }, ct) ?? throw new InvalidOperationException("Project not found.");
            if (!Directory.Exists(project.RootPath)) throw new DirectoryNotFoundException($"Project folder not found: {project.RootPath}");
            project.Status = IndexStatus.Indexing; project.StatusMessage = null;
            await db.SaveChangesAsync(ct);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var dbtx = tx.GetDbTransaction();
            var conn = db.Database.GetDbConnection();
            var pid = projectId.ToString();

            progress?.Report(new("Scanning files", 0, 0));
            var root = project.RootPath;
            var current = new List<(string Rel, string Full, string Lang, FileInfo Info)>();
            foreach (var full in DevLens.Infrastructure.ProjectImporterAccess.Enumerate(root))
            {
                ct.ThrowIfCancellationRequested();
                var lang = LanguageDetector.Detect(full);
                if (lang == "" || Secrets.IsSecretFile(full)) continue;
                var fi = new FileInfo(full);
                if (fi.Length > MaxFileBytes || fi.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                current.Add((Path.GetRelativePath(root, full).Replace('\\', '/'), full, lang, fi));
            }

            var existing = await db.Files.AsNoTracking().Where(x => x.ProjectId == projectId).ToDictionaryAsync(x => x.RelativePath, ct);
            var currentSet = current.Select(c => c.Rel).ToHashSet();
            if (force || existing.Count == 0)
            {
                await PurgeAll(db, conn, dbtx, projectId, pid, ct); run.FilesRemoved = existing.Keys.Count(k => !currentSet.Contains(k)); existing.Clear();
            }
            foreach (var gone in existing.Keys.Where(k => !currentSet.Contains(k)).ToList()) // محذوف من القرص
            {
                await Purge(db, conn, dbtx, projectId, pid, gone, ct); await db.Files.Where(x => x.ProjectId == projectId && x.RelativePath == gone).ExecuteDeleteAsync(ct); run.FilesRemoved++;
            }

            using var w = new Writer(conn, dbtx, projectId);
            run.FilesScanned = current.Count;
            var todo = current.Where(c => !existing.TryGetValue(c.Rel, out var r) || r.SizeBytes != c.Info.Length || r.LastWriteTicks != c.Info.LastWriteTimeUtc.Ticks).ToList();
            int done = current.Count - todo.Count;
            // القراءة والتحليل بالتوازي على دفعات (الذاكرة محدودة مهما كبر المشروع)، والكتابة متسلسلة
            foreach (var batch in todo.Chunk(Batch))
            {
                ct.ThrowIfCancellationRequested();
                var res = new Parsed?[batch.Length];
                await Task.Run(() => Parallel.For(0, batch.Length, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
                    i => { existing.TryGetValue(batch[i].Rel, out var old); res[i] = ParseFile(batch[i].Rel, batch[i].Full, batch[i].Lang, batch[i].Info, old?.Hash); }), ct);
                foreach (var f in res)
                {
                    if (f == null) continue;
                    if (f.Unchanged) { w.Touch(f.File); continue; }
                    if (existing.ContainsKey(f.File.RelativePath)) { await Purge(db, conn, dbtx, projectId, pid, f.File.RelativePath, ct); await db.Files.Where(x => x.ProjectId == projectId && x.RelativePath == f.File.RelativePath).ExecuteDeleteAsync(ct); }
                    w.Write(f); run.FilesReindexed++; run.SymbolsFound += f.Symbols.Count;
                }
                done += batch.Length; progress?.Report(new("Indexing", done, current.Count));
            }

            progress?.Report(new("Building summary", 0, 0));
            project.SummaryJson = JsonSerializer.Serialize(await BuildSummary(db, projectId, ct));
            var sum = JsonSerializer.Deserialize<ProjectSummary>(project.SummaryJson)!;
            project.LanguagesJson = JsonSerializer.Serialize(sum.Languages);
            project.FrameworksJson = JsonSerializer.Serialize(sum.Frameworks);
            project.EntryPointsJson = JsonSerializer.Serialize(sum.EntryPoints);
            project.Status = IndexStatus.Indexed; project.LastIndexedUtc = DateTime.UtcNow;
            run.FinishedUtc = DateTime.UtcNow;
            db.Runs.Add(run);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            progress?.Report(new("Done", current.Count, current.Count));
            return run;
        }
        catch (Exception ex)
        {
            run.Error = ex is OperationCanceledException ? "Indexing cancelled." : ex.Message;
            run.FinishedUtc = DateTime.UtcNow;
            // التراجع تلقائي (المعاملة لم تُثبَّت)؛ نسجّل الحالة بسياق جديد
            await using var db2 = _f.Create();
            var p = await db2.Projects.FindAsync(projectId);
            if (p != null) { p.Status = IndexStatus.Failed; p.StatusMessage = run.Error; db2.Runs.Add(run); await db2.SaveChangesAsync(); }
            if (ex is OperationCanceledException) return run;
            throw;
        }
    }

    static async Task Purge(DevLensDb db, DbConnection conn, DbTransaction tx, Guid pid, string pids, string rel, CancellationToken ct)
    {
        await db.Symbols.Where(s => s.ProjectId == pid && s.FilePath == rel).ExecuteDeleteAsync(ct);
        await db.Dependencies.Where(s => s.ProjectId == pid && s.FilePath == rel).ExecuteDeleteAsync(ct);
        await Exec(conn, tx, "DELETE FROM chunk_fts2 WHERE rowid IN (SELECT rowid FROM chunk_map WHERE projectId=@p AND path=@f)", pids, rel, ct);
        await Exec(conn, tx, "DELETE FROM chunk_map WHERE projectId=@p AND path=@f", pids, rel, ct);
    }
    static async Task Exec(DbConnection c, DbTransaction t, string sql, string p, string f, CancellationToken ct)
    {
        await using var cmd = c.CreateCommand(); cmd.Transaction = t; cmd.CommandText = sql;
        cmd.Parameters.Add(new SqliteParameter("@p", p)); cmd.Parameters.Add(new SqliteParameter("@f", f));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static async Task PurgeAll(DevLensDb db, DbConnection conn, DbTransaction tx, Guid pid, string pids, CancellationToken ct)
    {
        await db.Symbols.Where(s => s.ProjectId == pid).ExecuteDeleteAsync(ct); await db.Dependencies.Where(s => s.ProjectId == pid).ExecuteDeleteAsync(ct); await db.Files.Where(s => s.ProjectId == pid).ExecuteDeleteAsync(ct);
        await Exec(conn, tx, "DELETE FROM chunk_fts2 WHERE rowid IN (SELECT rowid FROM chunk_map WHERE projectId=@p AND @f='')", pids, "", ct); await Exec(conn, tx, "DELETE FROM chunk_map WHERE projectId=@p AND @f=''", pids, "", ct);
    }

    sealed class Parsed { public ProjectFile File = null!; public bool Unchanged; public List<ExtractedSymbol> Symbols = new(); public List<DependencyRef> Deps = new(); public List<(int S, int E, string Text, string Ident)> Chunks = new(); }

    static Parsed? ParseFile(string rel, string full, string lang, FileInfo fi, string? oldHash)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(full); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 4096)).Contains((byte)0)) return null; // ثنائي
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..20];
        var rec = new ProjectFile { RelativePath = rel, Language = lang, SizeBytes = fi.Length, Hash = hash, LastWriteTicks = fi.LastWriteTimeUtc.Ticks };
        if (oldHash == hash) return new Parsed { File = rec, Unchanged = true };
        var text = Encoding.UTF8.GetString(bytes); var name = Path.GetFileName(rel); bool code = LanguageDetector.IsCode(lang);
        var ex = SymbolExtractor.Extract(lang, text); var r = new Parsed { File = rec, Symbols = ex.Symbols };
        rec.LineCount = text.AsSpan().Count('\n') + 1; rec.IsConfig = LanguageDetector.IsConfig(rel);
        rec.IsEntryPoint = code && (EntryNames.Contains(name) || EntryRx.IsMatch(text));
        rec.Summary = $"{lang}, {rec.LineCount} lines" + (ex.Symbols.Count > 0 ? $", {ex.Symbols.Count} symbols: {string.Join(", ", ex.Symbols.Where(s => s.Kind != SymbolKind.Namespace).Take(6).Select(s => s.Name))}" : "");
        foreach (var i in ex.Imports) r.Deps.Add(new DependencyRef { FilePath = rel, Kind = DependencyKind.Import, Target = i.Target, IsExternal = i.IsExternal });
        if (rec.IsConfig && ManifestParser.Parse(name, text) is { } mf)
        {
            foreach (var (n, v) in mf.Packages) r.Deps.Add(new DependencyRef { FilePath = rel, Kind = DependencyKind.Package, Target = n, Version = v, IsExternal = true });
            foreach (var f in mf.Frameworks) r.Deps.Add(new DependencyRef { FilePath = rel, Kind = DependencyKind.Package, Target = "framework:" + f, IsExternal = true });
        }
        r.Chunks = Chunk(text.Split('\n'), ex.Symbols, rel, code || bytes.Length < 300_000 ? MaxChunksPerFile : MaxDataChunks);
        return r;
    }

    /// <summary>مقاطع على حدود الدوال (لا تُقص دالة في نصفها إلا إذا طالت).</summary>
    const int MaxChunkChars = 1800;
    static List<(int, int, string, string)> Chunk(string[] lines, List<ExtractedSymbol> syms, string rel, int max)
    {
        var cuts = new SortedSet<int> { 1 };
        foreach (var s in syms) if (s.Kind is SymbolKind.Function or SymbolKind.Method or SymbolKind.Class or SymbolKind.Struct or SymbolKind.Interface or SymbolKind.Enum) { cuts.Add(s.StartLine); if (s.EndLine > s.StartLine) cuts.Add(s.EndLine + 1); }
        var res = new List<(int, int, string, string)>(); int from = 1; var pathWords = Split(rel);
        void Emit(int a, int b)
        {
            for (int s = a; s <= b && res.Count < max;)
            {
                int e = s; var sb = new StringBuilder(); bool any = false;
                for (; e <= b && e < s + MaxChunk; e++) { var l = lines[e - 1].TrimEnd('\r'); if (l.Length > 1000) l = l[..1000] + " …"; if (e > s && sb.Length + l.Length > MaxChunkChars) break; if (l.Trim().Length > 0) any = true; if (e > s) sb.Append('\n'); sb.Append(l); }
                if (any) { var t = sb.ToString(); res.Add((s, e - 1, t, pathWords + " " + Split(t))); } s = e;
            }
        }
        foreach (var c in cuts.Skip(1).Append(lines.Length + 1)) { if (c > lines.Length + 1) break; if (c - from < MinChunk && c <= lines.Length) continue; Emit(from, c - 1); from = c; }
        if (from <= lines.Length) Emit(from, lines.Length);
        return res;
    }
    static readonly Regex Word = new(@"[A-Za-z][A-Za-z0-9_]{3,60}", RegexOptions.Compiled), Camel = new(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+", RegexOptions.Compiled);
    /// <summary>ExtractSafe ← extract safe، حتى يجدها البحث بالكلمات العادية.</summary>
    internal static string Split(string t)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Word.Matches(t)) { var parts = Camel.Matches(m.Value); if (parts.Count > 1) foreach (Match x in parts) if (x.Length > 2) set.Add(x.Value.ToLowerInvariant()); if (set.Count > 400) break; }
        return string.Join(' ', set);
    }

    /// <summary>كتابة بأوامر SQL محضّرة (أسرع بكثير من تتبع EF في المشاريع الضخمة).</summary>
    sealed class Writer : IDisposable
    {
        readonly Guid _pid; readonly DbCommand _file, _touch, _sym, _dep, _map, _fts;
        public Writer(DbConnection c, DbTransaction t, Guid pid)
        {
            _pid = pid;
            DbCommand Cmd(string sql) { var k = c.CreateCommand(); k.Transaction = t; k.CommandText = sql; foreach (Match m in Regex.Matches(sql, @"@\w+")) k.Parameters.Add(new SqliteParameter(m.Value, DBNull.Value)); return k; }
            _file = Cmd("INSERT INTO Files(ProjectId,RelativePath,Language,SizeBytes,LineCount,Hash,LastWriteTicks,IsEntryPoint,IsConfig,Summary) VALUES(@a,@b,@c,@d,@e,@f,@g,@h,@i,@j)");
            _touch = Cmd("UPDATE Files SET LastWriteTicks=@a WHERE ProjectId=@b AND RelativePath=@c");
            _sym = Cmd("INSERT INTO Symbols(ProjectId,FilePath,Name,Container,Kind,StartLine,EndLine,Signature,Origin) VALUES(@a,@b,@c,@d,@e,@f,@g,@h,@i)");
            _dep = Cmd("INSERT INTO Dependencies(ProjectId,FilePath,Kind,Target,Version,IsExternal) VALUES(@a,@b,@c,@d,@e,@f)");
            _map = Cmd("INSERT INTO chunk_map(projectId,path) VALUES(@a,@b); SELECT last_insert_rowid();");
            _fts = Cmd("INSERT INTO chunk_fts2(rowid,projectId,path,startLine,endLine,content,ident) VALUES(@a,@b,@c,@d,@e,@f,@g)");
        }
        static object? Run(DbCommand k, bool scalar, params object?[] v) { for (int i = 0; i < v.Length; i++) k.Parameters[i].Value = v[i] ?? DBNull.Value; if (scalar) return k.ExecuteScalar(); k.ExecuteNonQuery(); return null; }
        public void Touch(ProjectFile f) => Run(_touch, false, f.LastWriteTicks, _pid, f.RelativePath);
        public void Write(Parsed p)
        {
            var f = p.File; string pid = _pid.ToString();
            Run(_file, false, _pid, f.RelativePath, f.Language, f.SizeBytes, f.LineCount, f.Hash, f.LastWriteTicks, f.IsEntryPoint, f.IsConfig, f.Summary);
            foreach (var s in p.Symbols) Run(_sym, false, _pid, f.RelativePath, s.Name, s.Container, (int)s.Kind, s.StartLine, s.EndLine, s.Signature, s.Origin);
            foreach (var d in p.Deps) Run(_dep, false, _pid, d.FilePath, (int)d.Kind, d.Target, d.Version, d.IsExternal);
            foreach (var (s, e, t, id) in p.Chunks) { var row = (long)Run(_map, true, pid, f.RelativePath)!; Run(_fts, false, row, pid, f.RelativePath, s, e, t, id); }
        }
        public void Dispose() { foreach (var c in new[] { _file, _touch, _sym, _dep, _map, _fts }) c.Dispose(); }
    }

    static async Task<ProjectSummary> BuildSummary(DevLensDb db, Guid pid, CancellationToken ct)
    {
        var files = await db.Files.AsNoTracking().Where(f => f.ProjectId == pid).ToListAsync(ct);
        var symCounts = await db.Symbols.AsNoTracking().Where(s => s.ProjectId == pid).GroupBy(s => s.FilePath).Select(g => new { g.Key, C = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.C, ct);
        var deps = await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == pid).ToListAsync(ct);
        var syms = await db.Symbols.AsNoTracking().Where(s => s.ProjectId == pid && s.Kind != SymbolKind.Namespace && s.Kind != SymbolKind.Property).ToListAsync(ct);

        var langs = files.Where(f => LanguageDetector.IsCode(f.Language)).GroupBy(f => f.Language).OrderByDescending(g => g.Sum(f => f.LineCount));
        string TopDir(string p) { var i = p.IndexOf('/'); return i < 0 ? "(root)" : p[..i]; }
        var typesBy = syms.Where(x => x.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct).GroupBy(x => TopDir(x.FilePath)).ToDictionary(g => g.Key, g => g.Select(x => x.Name).Distinct().Take(8).ToArray());
        var modules = files.GroupBy(f => TopDir(f.RelativePath)).Select(g => new ModuleInfo(g.Key, g.Count(), g.Sum(f => symCounts.GetValueOrDefault(f.RelativePath)),
            g.Select(f => f.Language).Where(LanguageDetector.IsCode).Distinct().ToArray(), typesBy.GetValueOrDefault(g.Key) ?? Array.Empty<string>())).OrderByDescending(m => m.Files).Take(40).ToArray();

        return new ProjectSummary(
            langs.ToDictionary(g => g.Key, g => g.Count()), langs.ToDictionary(g => g.Key, g => g.Sum(f => f.LineCount)),
            deps.Where(d => d.Target.StartsWith("framework:")).Select(d => d.Target[10..]).Distinct().ToArray(),
            files.Where(f => f.IsEntryPoint).Select(f => f.RelativePath).Take(20).ToArray(),
            files.Where(f => f.IsConfig).Select(f => f.RelativePath).Take(30).ToArray(),
            modules,
            deps.Where(d => d.IsExternal && !d.Target.StartsWith("framework:")).GroupBy(d => d.Target).OrderByDescending(g => g.Count()).Take(15).Select(g => g.Key).ToArray(),
            files.OrderByDescending(f => symCounts.GetValueOrDefault(f.RelativePath)).Take(10).Select(f => f.RelativePath).ToArray(),
            files.Where(f => f.SizeBytes > 200).GroupBy(f => f.Hash).Where(g => g.Count() > 1).Take(20).Select(g => g.Select(f => f.RelativePath).ToArray()).ToArray(),
            files.Count, symCounts.Values.Sum(), syms.Count(s => s.Origin == "heuristic"), syms.Count(s => s.Origin == "parser"));
    }
}
