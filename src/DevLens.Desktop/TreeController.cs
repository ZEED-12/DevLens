using Microsoft.EntityFrameworkCore;
using DevLens.Core;
using DevLens.Database;
using DevLens.ProjectGraph;

namespace DevLens.Desktop;

/// <summary>منطق شجرة المشاريع (بدون UI): تحميل كسول، تحديد، ربط، بحث، تراجع.</summary>
public sealed class TreeController
{
    readonly IDbFactory _f; public readonly TreeModel Model; public readonly ConnectionService Conns;
    public List<Connection> Connections { get; private set; } = new();
    public List<NodeMeta> Metas { get; private set; } = new();
    public List<TreeNode> Selection { get; } = new();
    public HashSet<string> Highlight { get; } = new();
    public Connection? SelectedConnection { get; set; }
    public event Action? Changed;
    readonly Stack<Func<Task>> _back = new();
    public bool CanBack => _back.Count > 0;
    public async Task BackAsync() { if (_back.Count == 0) return; var u = _back.Pop(); await u(); SelectedConnection = null; Selection.Clear(); await ReloadConnectionsAsync(); }
    public TreeController(IDbFactory f) { _f = f; Model = new TreeModel(f); Conns = new ConnectionService(f); }
    void Raise() => Changed?.Invoke();

    public async Task AddProjectAsync(Project p)
    {
        if (Model.Roots.Any(r => r.ProjectId == p.Id)) return;
        var n = await Model.AddProjectAsync(p); await Model.LoadAsync(n); n.Expanded = true;
        _back.Push(() => { RemoveProjectCore(p.Id); return Task.CompletedTask; });
        await ReloadConnectionsAsync();
    }
    /// <summary>مشروع واحد فقط في الشجرة، مفتوحاً على أول مستوى.</summary>
    public async Task ShowOnlyAsync(Project p)
    {
        foreach (var id in Model.Roots.Select(r => r.ProjectId).ToList()) Model.RemoveProject(id); Selection.Clear(); Highlight.Clear(); SelectedConnection = null; await AddProjectAsync(p); _back.Clear(); Raise();
    }
    void RemoveProjectCore(Guid id) { Model.RemoveProject(id); Selection.RemoveAll(s => s.ProjectId == id); Raise(); }
    public async Task RemoveProjectAsync(Guid id)
    {
        Project? p; await using (var db = _f.Create()) p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        RemoveProjectCore(id); if (p != null) _back.Push(async () => { var n = await Model.AddProjectAsync(p); await Model.LoadAsync(n); n.Expanded = true; });
    }
    public bool HasProject(Guid id) => Model.Roots.Any(r => r.ProjectId == id);
    /// <summary>حذف ذكي: الخط المحدد، أو إزالة المشروع من الشجرة، أو حذف اتصالات العقدة.</summary>
    public async Task<string> DeleteSelectionAsync()
    {
        if (SelectedConnection != null) { var id = SelectedConnection.Id; await Conns.RemoveAsync(id); _back.Push(() => Conns.UndoAsync()); SelectedConnection = null; await ReloadConnectionsAsync(); return "Connection deleted."; }
        if (Selection.Count == 0) return "Nothing selected. Click a node or a line first.";
        int roots = 0, cons = 0;
        foreach (var n in Selection.ToList())
        {
            if (n.Kind == NodeKind.Project) { await RemoveProjectAsync(n.ProjectId); roots++; continue; }
            foreach (var c in ConnectionsOf(n).ToList()) { await Conns.RemoveAsync(c.Id); _back.Push(() => Conns.UndoAsync()); cons++; }
        }
        Selection.Clear(); await ReloadConnectionsAsync();
        return roots > 0 ? $"Removed {roots} project(s) from the tree (press Back to undo)." : cons > 0 ? $"Deleted {cons} connection(s) (press Back to undo)." : "This node has no connections to delete.";
    }
    public async Task ReloadConnectionsAsync() { Connections = await Conns.ListAsync(); Metas = await Conns.ListMetaAsync(); Raise(); }

    public async Task ToggleAsync(TreeNode n)
    {
        if (n.Kind == NodeKind.More || !n.HasChildren) return;
        if (!n.Expanded) await Model.LoadAsync(n);
        n.Expanded = !n.Expanded; var nn = n; _back.Push(() => { nn.Expanded = !nn.Expanded; return Task.CompletedTask; }); Raise();
    }
    public async Task ExpandAllAsync(TreeNode n, int depth = 2)
    {
        if (depth < 0 || !n.HasChildren) return; await Model.LoadAsync(n); n.Expanded = true;
        foreach (var c in n.Children.Where(c => c.Kind is NodeKind.Folder or NodeKind.Project).Take(60)) await ExpandAllAsync(c, depth - 1);
        Raise();
    }
    public void Collapse(TreeNode n) { n.Expanded = false; Raise(); }

    public void Select(TreeNode n, bool multi)
    {
        SelectedConnection = null;
        if (!multi) Selection.Clear();
        if (Selection.Contains(n)) Selection.Remove(n); else Selection.Add(n);
        Raise();
    }
    public void ClearSelection() { Selection.Clear(); SelectedConnection = null; Raise(); }

    public async Task<RelationReport?> AnalyzeSelectionAsync()
    {
        if (Selection.Count != 2) return null;
        var (a, b) = (Selection[0], Selection[1]);
        return await RelationAnalyzer.AnalyzeAsync(_f, a.ProjectId, a.Path, b.ProjectId, b.Path);
    }

    public async Task<Connection?> ConnectAsync(ConnectionType type, string label)
    {
        if (Selection.Count != 2) return null;
        var (a, b) = (Selection[0], Selection[1]);
        if (a.ProjectId == b.ProjectId && (a.Path == b.Path)) return null;
        var rep = await RelationAnalyzer.AnalyzeAsync(_f, a.ProjectId, a.Path, b.ProjectId, b.Path);
        var c = await Conns.AddAsync(new Connection { SourceProjectId = a.ProjectId, SourcePath = a.Path, TargetProjectId = b.ProjectId, TargetPath = b.Path, Type = type, Label = label, Reason = rep.Text });
        _back.Push(() => Conns.UndoAsync()); await ReloadConnectionsAsync(); return c;
    }
    public async Task RemoveConnectionAsync(long id) { await Conns.RemoveAsync(id); _back.Push(() => Conns.UndoAsync()); SelectedConnection = null; await ReloadConnectionsAsync(); }

    public async Task SearchAsync(string q)
    {
        Highlight.Clear(); q = q.Trim();
        if (q.Length < 2) { Raise(); return; }
        await using var db = _f.Create(); int shown = 0;
        foreach (var root in Model.Roots.ToList())
        {
            var files = db.Files.Where(f => f.ProjectId == root.ProjectId && f.RelativePath.Contains(q)).Select(f => f.RelativePath).Take(40).ToList();
            foreach (var f in files) { if (shown++ > 40) break; await RevealAsync(root, f); Highlight.Add(root.ProjectId + "|" + f); }
            var syms = db.Symbols.Where(s => s.ProjectId == root.ProjectId && s.Name.Contains(q)).Select(s => new { s.FilePath, s.Name }).Take(15).ToList();
            foreach (var s in syms) { await RevealAsync(root, s.FilePath); Highlight.Add(root.ProjectId + "|" + s.FilePath); }
        }
        Raise();
    }
    async Task RevealAsync(TreeNode root, string file)
    {
        var cur = root; await Model.LoadAsync(cur); cur.Expanded = true;
        var parts = file.Split('/'); var acc = "";
        for (int i = 0; i < parts.Length - 1; i++)
        {
            acc = acc == "" ? parts[i] : acc + "/" + parts[i];
            var next = cur.Children.FirstOrDefault(c => c.Path == acc); if (next == null) return;
            await Model.LoadAsync(next); next.Expanded = true; cur = next;
        }
    }

    public async Task SaveMetaAsync(TreeNode n, string? label, string? note, bool? bookmark) { await Conns.SetMetaAsync(n.ProjectId, n.Path, label, note, bookmark); await ReloadConnectionsAsync(); }
    public NodeMeta? MetaOf(TreeNode n) => Metas.FirstOrDefault(m => m.ProjectId == n.ProjectId && m.Path == n.Path);
    public IEnumerable<Connection> ConnectionsOf(TreeNode n) => Connections.Where(c =>
        (c.SourceProjectId == n.ProjectId && Covers(c.SourcePath, n.Path)) || (c.TargetProjectId == n.ProjectId && Covers(c.TargetPath, n.Path)));
    static bool Covers(string cp, string np) => cp == np || (np != "" && cp.StartsWith(np.Split('#')[0] + "/"));
}
