using DevLens.Core;
using DevLens.Database;
using Microsoft.EntityFrameworkCore;

namespace DevLens.ProjectGraph;

public record ModuleEdge(string From, string To, int Count);
public record ModuleGraphData(List<string> Modules, Dictionary<string, int> FileCounts, List<ModuleEdge> Edges, List<List<string>> Cycles, List<string> ExternalPackages);

/// <summary>رسم اعتماديات على مستوى الوحدات (المجلد الأعلى): C# عبر الـnamespaces، JS/TS عبر الاستيراد النسبي.</summary>
public static class ModuleGraph
{
    static string Mod(string path) { var i = path.IndexOf('/'); return i < 0 ? "(root)" : path[..i]; }

    public static async Task<ModuleGraphData> BuildAsync(IDbFactory f, Guid pid)
    {
        await using var db = f.Create();
        var files = await db.Files.AsNoTracking().Where(x => x.ProjectId == pid).Select(x => x.RelativePath).ToListAsync();
        var set = files.ToHashSet();
        var ns = (await db.Symbols.AsNoTracking().Where(s => s.ProjectId == pid && s.Kind == SymbolKind.Namespace).Select(s => new { s.Name, s.FilePath }).ToListAsync())
            .GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.Select(x => Mod(x.FilePath)).Distinct().ToList());
        var imports = await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == pid && d.Kind == DependencyKind.Import).ToListAsync();
        var edges = new Dictionary<(string, string), int>();
        foreach (var i in imports)
        {
            var from = Mod(i.FilePath); var targets = new List<string>();
            if (ns.TryGetValue(i.Target, out var m)) targets.AddRange(m);
            else if (i.Target.StartsWith('.'))
            {
                var dir = Path.GetDirectoryName(i.FilePath)?.Replace('\\', '/') ?? ""; var parts = new List<string>();
                foreach (var s in (dir + "/" + i.Target).Split('/')) { if (s is "" or ".") continue; if (s == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); } else parts.Add(s); }
                var b = string.Join('/', parts); var hit = new[] { "", ".ts", ".tsx", ".js", ".jsx", "/index.ts", "/index.js" }.Select(e => b + e).FirstOrDefault(set.Contains);
                if (hit != null) targets.Add(Mod(hit));
            }
            foreach (var t in targets.Where(t => t != from)) edges[(from, t)] = edges.GetValueOrDefault((from, t)) + 1;
        }
        var mods = files.Select(Mod).Distinct().OrderBy(x => x).ToList();
        var counts = files.GroupBy(Mod).ToDictionary(g => g.Key, g => g.Count());
        var adj = mods.ToDictionary(m => m, m => edges.Keys.Where(k => k.Item1 == m).Select(k => k.Item2).ToList());
        var pk = await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == pid && d.Kind == DependencyKind.Package && !d.Target.StartsWith("framework:")).Select(d => d.Target).Distinct().Take(12).ToListAsync();
        return new(mods, counts, edges.Select(e => new ModuleEdge(e.Key.Item1, e.Key.Item2, e.Value)).ToList(), Scc(mods, adj), pk);
    }

    static List<List<string>> Scc(List<string> nodes, Dictionary<string, List<string>> adj)
    {
        int idx = 0; var index = new Dictionary<string, int>(); var low = new Dictionary<string, int>(); var st = new Stack<string>(); var on = new HashSet<string>(); var res = new List<List<string>>();
        void Go(string v)
        {
            index[v] = low[v] = idx++; st.Push(v); on.Add(v);
            foreach (var w in adj.GetValueOrDefault(v) ?? new()) { if (!index.ContainsKey(w)) { Go(w); low[v] = Math.Min(low[v], low[w]); } else if (on.Contains(w)) low[v] = Math.Min(low[v], index[w]); }
            if (low[v] == index[v]) { var c = new List<string>(); string w; do { w = st.Pop(); on.Remove(w); c.Add(w); } while (w != v); if (c.Count > 1) res.Add(c); }
        }
        foreach (var n in nodes) if (!index.ContainsKey(n)) Go(n);
        return res;
    }
}
