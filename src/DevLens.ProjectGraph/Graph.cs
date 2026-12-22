using DevLens.Core;
using DevLens.Database;
using Microsoft.EntityFrameworkCore;

namespace DevLens.ProjectGraph;

public enum NodeKind { Project, Folder, File, Type, Member, Packages, Package, More }

public sealed class TreeNode
{
    public string Id => $"{ProjectId}|{Path}";
    public Guid ProjectId; public string Path = ""; public string Label = ""; public NodeKind Kind;
    public TreeNode? Parent; public List<TreeNode> Children = new();
    public bool Loaded, Expanded, HasChildren;
    public string Detail = "";
    public double X, Y, W = 170, H = 28;
    public string FilePart => Path.Contains('#') ? Path[..Path.IndexOf('#')] : Path;
}

/// <summary>يبني الشجرة تدريجياً (Lazy) من الفهرس المحلي. الجذر = المشروع، ثم مجلدات/ملفات/رموز/حزم.</summary>
public sealed class TreeModel
{
    const int MaxChildren = 150;
    readonly IDbFactory _f;
    readonly Dictionary<Guid, List<ProjectFile>> _files = new();
    public List<TreeNode> Roots { get; } = new();
    public TreeModel(IDbFactory f) { _f = f; }

    public async Task<TreeNode> AddProjectAsync(Project p)
    {
        await using var db = _f.Create();
        _files[p.Id] = await db.Files.AsNoTracking().Where(x => x.ProjectId == p.Id).OrderBy(x => x.RelativePath).ToListAsync();
        var n = new TreeNode { ProjectId = p.Id, Path = "", Label = p.Name, Kind = NodeKind.Project, HasChildren = true, Detail = $"{p.Status} · {_files[p.Id].Count} files" };
        Roots.Add(n); return n;
    }
    public void RemoveProject(Guid id) { Roots.RemoveAll(r => r.ProjectId == id); _files.Remove(id); }

    public async Task LoadAsync(TreeNode n)
    {
        if (n.Loaded) return; n.Loaded = true; n.Children.Clear();
        var files = _files[n.ProjectId];
        switch (n.Kind)
        {
            case NodeKind.Project or NodeKind.Folder:
                var prefix = n.Path == "" ? "" : n.Path + "/";
                var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase); var direct = new List<ProjectFile>();
                foreach (var f in files)
                {
                    if (!f.RelativePath.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var rest = f.RelativePath[prefix.Length..]; var i = rest.IndexOf('/');
                    if (i < 0) direct.Add(f); else folders.Add(rest[..i]);
                }
                var list = new List<TreeNode>();
                foreach (var d in folders)
                {
                    var fp = prefix + d; int cnt = files.Count(f => f.RelativePath.StartsWith(fp + "/"));
                    list.Add(new TreeNode { ProjectId = n.ProjectId, Path = fp, Label = d, Kind = NodeKind.Folder, Parent = n, HasChildren = true, Detail = $"{cnt} files" });
                }
                foreach (var f in direct)
                    list.Add(new TreeNode { ProjectId = n.ProjectId, Path = f.RelativePath, Label = Path.GetFileName(f.RelativePath), Kind = NodeKind.File, Parent = n, HasChildren = f.Summary?.Contains("symbols") == true, Detail = f.Summary ?? f.Language });
                if (n.Kind == NodeKind.Project)
                {
                    await using var db = _f.Create();
                    int pk = await db.Dependencies.CountAsync(d => d.ProjectId == n.ProjectId && d.Kind == DependencyKind.Package && !d.Target.StartsWith("framework:"));
                    if (pk > 0) list.Add(new TreeNode { ProjectId = n.ProjectId, Path = "@packages", Label = "Dependencies", Kind = NodeKind.Packages, Parent = n, HasChildren = true, Detail = $"{pk} packages" });
                }
                Attach(n, list); break;
            case NodeKind.Packages:
                await using (var db = _f.Create())
                {
                    var pk = await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == n.ProjectId && d.Kind == DependencyKind.Package && !d.Target.StartsWith("framework:")).OrderBy(d => d.Target).ToListAsync();
                    Attach(n, pk.Select(d => new TreeNode { ProjectId = n.ProjectId, Path = "@pkg:" + d.Target, Label = d.Target, Kind = NodeKind.Package, Parent = n, Detail = d.Version ?? "" }).ToList());
                }
                break;
            case NodeKind.File:
                await using (var db = _f.Create())
                {
                    var syms = await db.Symbols.AsNoTracking().Where(s => s.ProjectId == n.ProjectId && s.FilePath == n.Path && s.Kind != SymbolKind.Namespace && s.Kind != SymbolKind.Property).OrderBy(s => s.StartLine).ToListAsync();
                    var top = syms.Where(s => s.Container == null || !syms.Any(t => t.Name == s.Container && t.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct)).ToList();
                    Attach(n, top.Select(s => Sym(n, s, syms.Any(m => m.Container == s.Name && m != s))).ToList());
                }
                break;
            case NodeKind.Type:
                await using (var db = _f.Create())
                {
                    var name = n.Label;
                    var mem = await db.Symbols.AsNoTracking().Where(s => s.ProjectId == n.ProjectId && s.FilePath == n.FilePart && s.Container == name && s.Kind != SymbolKind.Namespace).OrderBy(s => s.StartLine).ToListAsync();
                    Attach(n, mem.Select(s => Sym(n, s, false)).ToList());
                }
                break;
        }
    }

    static TreeNode Sym(TreeNode parent, Symbol s, bool hasKids) => new()
    {
        ProjectId = s.ProjectId, Path = $"{s.FilePath}#{s.Name}", Label = s.Name, Parent = parent, HasChildren = hasKids,
        Kind = s.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Struct or SymbolKind.Enum ? NodeKind.Type : NodeKind.Member,
        Detail = s.Signature ?? $"{s.Kind} · line {s.StartLine}"
    };

    static void Attach(TreeNode n, List<TreeNode> kids)
    {
        if (kids.Count > MaxChildren)
        {
            int extra = kids.Count - MaxChildren; kids = kids.Take(MaxChildren).ToList();
            kids.Add(new TreeNode { ProjectId = n.ProjectId, Path = n.Path + "@more", Label = $"+{extra} more…", Kind = NodeKind.More, Parent = n });
        }
        n.Children = kids; n.HasChildren = kids.Count > 0;
    }

    /// <summary>تخطيط أفقي: كل فرع مفتوح يتوزع رأسياً. يعيد حجم اللوحة.</summary>
    public (double W, double H) Layout()
    {
        double y = 20, maxX = 0;
        foreach (var r in Roots) { LayoutNode(r, 0, ref y, ref maxX); y += 24; }
        return (maxX + 220, y + 40);
    }
    void LayoutNode(TreeNode n, int depth, ref double y, ref double maxX)
    {
        n.X = 20 + depth * 230; maxX = Math.Max(maxX, n.X);
        var kids = n.Expanded ? n.Children : new List<TreeNode>();
        if (kids.Count == 0) { n.Y = y; y += 40; return; }
        double first = double.NaN, last = 0;
        foreach (var k in kids) { LayoutNode(k, depth + 1, ref y, ref maxX); if (double.IsNaN(first)) first = k.Y; last = k.Y; }
        n.Y = (first + last) / 2;
    }

    public IEnumerable<TreeNode> Visible()
    {
        var st = new Stack<TreeNode>(Roots.AsEnumerable().Reverse());
        while (st.Count > 0) { var n = st.Pop(); yield return n; if (n.Expanded) foreach (var c in Enumerable.Reverse(n.Children)) st.Push(c); }
    }
    public TreeNode? Find(Guid pid, string path) => Visible().FirstOrDefault(n => n.ProjectId == pid && n.Path == path);

    /// <summary>أقرب عقدة ظاهرة تمثل المسار (لرسم الاتصال حتى لو الفرع مطوي).</summary>
    public TreeNode? NearestVisible(Guid pid, string path)
    {
        var root = Roots.FirstOrDefault(r => r.ProjectId == pid); if (root == null) return null;
        var cur = root; var vis = Visible().Where(n => n.ProjectId == pid).ToDictionary(n => n.Path, n => n);
        var file = path.Contains('#') ? path[..path.IndexOf('#')] : path;
        TreeNode best = root;
        foreach (var k in vis.Values)
            if (k.Kind != NodeKind.Packages && (k.Path == path || (k.Path != "" && (file == k.Path || file.StartsWith(k.Path + "/")) && k.Path.Length > best.Path.Length))) best = k;
        return vis.TryGetValue(path, out var exact) ? exact : best;
    }
}

public record RelationReport(
    string[] SharedPackages, string[] VersionConflicts, string[] SameNamedSymbols, string[][] DuplicateFiles,
    string[] LanguagesA, string[] LanguagesB, ConnectionType Suggested, string Text);

public static class RelationAnalyzer
{
    static bool Under(string file, string prefix) => prefix == "" || prefix.StartsWith('@') || file == prefix || file.StartsWith(prefix + "/");
    static string File(string p) => p.Contains('#') ? p[..p.IndexOf('#')] : p;

    public static async Task<RelationReport> AnalyzeAsync(IDbFactory f, Guid pa, string a, Guid pb, string b)
    {
        await using var db = f.Create();
        var fa = File(a); var fb = File(b);
        var filesA = (await db.Files.AsNoTracking().Where(x => x.ProjectId == pa).ToListAsync()).Where(x => Under(x.RelativePath, fa)).ToList();
        var filesB = (await db.Files.AsNoTracking().Where(x => x.ProjectId == pb).ToListAsync()).Where(x => Under(x.RelativePath, fb)).ToList();
        var setA = filesA.Select(x => x.RelativePath).ToHashSet(); var setB = filesB.Select(x => x.RelativePath).ToHashSet();
        var depA = (await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == pa && d.Kind == DependencyKind.Package).ToListAsync()).Where(d => Under(d.FilePath, fa) || a.StartsWith('@')).ToList();
        var depB = (await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == pb && d.Kind == DependencyKind.Package).ToListAsync()).Where(d => Under(d.FilePath, fb) || b.StartsWith('@')).ToList();
        var common = depA.Select(d => d.Target).Intersect(depB.Select(d => d.Target), StringComparer.OrdinalIgnoreCase).Where(t => !t.StartsWith("framework:")).ToArray();
        var conflicts = common.Where(t => depA.First(d => d.Target.Equals(t, StringComparison.OrdinalIgnoreCase)).Version != depB.First(d => d.Target.Equals(t, StringComparison.OrdinalIgnoreCase)).Version)
            .Select(t => $"{t}: {depA.First(d => d.Target.Equals(t, StringComparison.OrdinalIgnoreCase)).Version} ≠ {depB.First(d => d.Target.Equals(t, StringComparison.OrdinalIgnoreCase)).Version}").ToArray();
        var kinds = new[] { SymbolKind.Class, SymbolKind.Interface, SymbolKind.Function, SymbolKind.Struct };
        var sa = (await db.Symbols.AsNoTracking().Where(s => s.ProjectId == pa && kinds.Contains(s.Kind)).Select(s => new { s.Name, s.FilePath }).ToListAsync()).Where(s => setA.Contains(s.FilePath)).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sb = (await db.Symbols.AsNoTracking().Where(s => s.ProjectId == pb && kinds.Contains(s.Kind)).Select(s => new { s.Name, s.FilePath }).ToListAsync()).Where(s => setB.Contains(s.FilePath)).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var same = sa.Intersect(sb, StringComparer.OrdinalIgnoreCase).Where(n => n.Length > 2 && n != "Main" && n != "main").Take(40).ToArray();
        var dups = filesA.Where(x => x.SizeBytes > 200).Join(filesB.Where(x => x.SizeBytes > 200), x => x.Hash, y => y.Hash, (x, y) => new[] { x.RelativePath, y.RelativePath }).Take(30).ToArray();
        var la = filesA.Select(x => x.Language).Where(LanguageDetector.IsCode).Distinct().ToArray(); var lb = filesB.Select(x => x.Language).Where(LanguageDetector.IsCode).Distinct().ToArray();
        var type = conflicts.Length > 0 ? ConnectionType.Conflict : dups.Length > 0 ? ConnectionType.MergeCandidate : same.Length > 0 ? ConnectionType.SharedModule : common.Length > 0 ? ConnectionType.Dependency : ConnectionType.Integration;
        var t = new System.Text.StringBuilder();
        t.AppendLine($"Source: {filesA.Count} files [{string.Join(", ", la)}]  ↔  Target: {filesB.Count} files [{string.Join(", ", lb)}]");
        t.AppendLine(la.Intersect(lb).Any() ? "Languages: shared " + string.Join(", ", la.Intersect(lb)) : "⚠ Different languages — direct code merge is not possible; integration would need an API/process boundary.");
        t.AppendLine($"Shared packages: {(common.Length == 0 ? "none" : string.Join(", ", common.Take(10)))}");
        if (conflicts.Length > 0) t.AppendLine("⚠ Version conflicts: " + string.Join("; ", conflicts));
        t.AppendLine($"Same-named types/functions: {(same.Length == 0 ? "none" : string.Join(", ", same.Take(10)))}");
        t.AppendLine($"Identical files: {dups.Length}");
        return new RelationReport(common, conflicts, same, dups, la, lb, type, t.ToString());
    }
}

public sealed class ConnectionService
{
    readonly IDbFactory _f;
    public ConnectionService(IDbFactory f) { _f = f; }
    readonly Stack<Func<Task>> _undo = new(); readonly Stack<Func<Task>> _redo = new();

    public async Task<List<Connection>> ListAsync() { await using var db = _f.Create(); return await db.Connections.AsNoTracking().ToListAsync(); }

    public async Task<Connection> AddAsync(Connection c)
    {
        await using (var db = _f.Create()) { db.Connections.Add(c); await db.SaveChangesAsync(); }
        _undo.Push(() => RemoveInternal(c.Id)); _redo.Clear(); return c;
    }
    public async Task RemoveAsync(long id)
    {
        Connection? copy; await using (var db = _f.Create()) copy = await db.Connections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (copy == null) return; await RemoveInternal(id);
        _undo.Push(async () => { copy.Id = 0; await using var db = _f.Create(); db.Connections.Add(copy); await db.SaveChangesAsync(); }); _redo.Clear();
    }
    async Task RemoveInternal(long id) { await using var db = _f.Create(); await db.Connections.Where(c => c.Id == id).ExecuteDeleteAsync(); }
    public bool CanUndo => _undo.Count > 0;
    public async Task UndoAsync() { if (_undo.Count == 0) return; var u = _undo.Pop(); await u(); }

    public async Task<NodeMeta?> GetMetaAsync(Guid p, string path) { await using var db = _f.Create(); return await db.NodeMetas.AsNoTracking().FirstOrDefaultAsync(m => m.ProjectId == p && m.Path == path); }
    public async Task SetMetaAsync(Guid p, string path, string? label, string? note, bool? bookmark)
    {
        await using var db = _f.Create();
        var m = await db.NodeMetas.FirstOrDefaultAsync(x => x.ProjectId == p && x.Path == path);
        if (m == null) { m = new NodeMeta { ProjectId = p, Path = path }; db.NodeMetas.Add(m); }
        if (label != null) m.Label = label; if (note != null) m.Note = note; if (bookmark != null) m.Bookmarked = bookmark.Value;
        await db.SaveChangesAsync();
    }
    public async Task<List<NodeMeta>> ListMetaAsync() { await using var db = _f.Create(); return await db.NodeMetas.AsNoTracking().ToListAsync(); }
}
