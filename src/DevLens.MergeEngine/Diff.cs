using System.Text;

namespace DevLens.MergeEngine;

public record DiffLine(char Op, string Text);

public static class DiffEngine
{
    public static List<DiffLine> Diff(string a, string b)
    {
        var x = a.Replace("\r\n", "\n").Split('\n'); var y = b.Replace("\r\n", "\n").Split('\n');
        int pre = 0; while (pre < x.Length && pre < y.Length && x[pre] == y[pre]) pre++;
        int suf = 0; while (suf < x.Length - pre && suf < y.Length - pre && x[^(suf + 1)] == y[^(suf + 1)]) suf++;
        var mx = x[pre..(x.Length - suf)]; var my = y[pre..(y.Length - suf)];
        var res = new List<DiffLine>();
        for (int i = 0; i < pre; i++) res.Add(new(' ', x[i]));
        if ((long)mx.Length * my.Length > 16_000_000) { res.AddRange(mx.Select(l => new DiffLine('-', l))); res.AddRange(my.Select(l => new DiffLine('+', l))); }
        else
        {
            var dp = new int[mx.Length + 1, my.Length + 1];
            for (int i = mx.Length - 1; i >= 0; i--) for (int j = my.Length - 1; j >= 0; j--)
                dp[i, j] = mx[i] == my[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            int p = 0, q = 0;
            while (p < mx.Length && q < my.Length)
            {
                if (mx[p] == my[q]) { res.Add(new(' ', mx[p])); p++; q++; }
                else if (dp[p + 1, q] >= dp[p, q + 1]) res.Add(new('-', mx[p++]));
                else res.Add(new('+', my[q++]));
            }
            while (p < mx.Length) res.Add(new('-', mx[p++])); while (q < my.Length) res.Add(new('+', my[q++]));
        }
        for (int i = x.Length - suf; i < x.Length; i++) res.Add(new(' ', x[i]));
        return res;
    }

    /// <summary>Unified diff مختصر (3 أسطر سياق).</summary>
    public static string Unified(string path, string a, string b)
    {
        var d = Diff(a, b); var sb = new StringBuilder();
        sb.AppendLine($"--- a/{path}").AppendLine($"+++ b/{path}");
        const int ctx = 3; var keep = new bool[d.Count];
        for (int i = 0; i < d.Count; i++) if (d[i].Op != ' ') for (int k = Math.Max(0, i - ctx); k <= Math.Min(d.Count - 1, i + ctx); k++) keep[k] = true;
        bool gap = false;
        for (int i = 0; i < d.Count; i++)
        {
            if (!keep[i]) { gap = true; continue; }
            if (gap) { sb.AppendLine("@@ ... @@"); gap = false; }
            sb.AppendLine(d[i].Op + d[i].Text);
        }
        return sb.ToString();
    }
    public static (int Added, int Removed) Stats(string a, string b) { var d = Diff(a, b); return (d.Count(l => l.Op == '+'), d.Count(l => l.Op == '-')); }
}
