using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DevLens.Core;
using DevLens.Database;
using DevLens.Infrastructure;
using Microsoft.CodeAnalysis.CSharp;

namespace DevLens.MergeEngine;

public record MergeResult(string WorkDir, int Copied, int Overwritten, int Skipped, string PatchFile, long OperationId, List<string> Log);
public record ValidationResult(bool Ok, List<string> Messages);

public sealed class MergeExecutor
{
    readonly IDbFactory _f; readonly string _mergesDir;
    public MergeExecutor(IDbFactory f, string dataDir) { _f = f; _mergesDir = Path.Combine(dataDir, "merges"); Directory.CreateDirectory(_mergesDir); }

    /// <summary>ينسخ الوجهة إلى مجلد معزول ثم يطبّق الخطة هناك. الأصول لا تُمس.</summary>
    public async Task<MergeResult> ApplyAsync(MergePlan plan, bool overwriteConflicts, CancellationToken ct = default)
    {
        if (!plan.Feasible) throw new InvalidOperationException("الخطة محجوبة: " + plan.Blocker);
        var work = Path.Combine(_mergesDir, $"{Safe(plan.DstName)}+{Safe(plan.SrcName)}_{DateTime.Now:yyyyMMdd_HHmmss}");
        var log = new List<string>();
        CopyDir(plan.DstRoot, work, ct); log.Add($"Isolated copy of destination: {work}");
        var patch = new StringBuilder(); int copied = 0, over = 0, skipped = 0;
        foreach (var op in plan.Ops)
        {
            ct.ThrowIfCancellationRequested();
            if (op.Status == "Identical") { skipped++; continue; }
            if (op.Status == "Conflict" && !overwriteConflicts) { skipped++; log.Add($"Skipped (conflict): {op.DstRel}"); continue; }
            var from = Path.Combine(plan.SrcRoot, op.SrcRel); var to = Path.GetFullPath(Path.Combine(work, op.DstRel));
            if (!to.StartsWith(Path.GetFullPath(work) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { log.Add("Rejected path: " + op.DstRel); continue; }
            var oldText = File.Exists(to) ? File.ReadAllText(to) : ""; var newText = File.ReadAllText(from);
            patch.Append(DiffEngine.Unified(op.DstRel, oldText, newText)).AppendLine();
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(from, to, true);
            if (op.Status == "Conflict") over++; else copied++;
        }
        Directory.CreateDirectory(Path.Combine(work, ".devlens"));
        var pf = Path.Combine(work, ".devlens", "merge.patch"); File.WriteAllText(pf, patch.ToString());
        File.WriteAllText(Path.Combine(work, ".devlens", "plan.txt"), plan.Render());
        long opId;
        await using (var db = _f.Create())
        {
            var o = new OperationLog { Kind = "merge", ProjectId = plan.DstId, Title = $"{plan.SrcName} → {plan.DstName}", Status = "applied", BackupPath = work, DetailJson = JsonSerializer.Serialize(new { copied, over, skipped, patch = pf }) };
            db.Operations.Add(o); await db.SaveChangesAsync(ct); opId = o.Id;
        }
        return new MergeResult(work, copied, over, skipped, pf, opId, log);
    }

    public async Task RollbackAsync(long opId)
    {
        await using var db = _f.Create(); var o = await db.Operations.FindAsync(opId); if (o == null) return;
        if (o.BackupPath != null && Directory.Exists(o.BackupPath) && Path.GetFullPath(o.BackupPath).StartsWith(Path.GetFullPath(_mergesDir), StringComparison.OrdinalIgnoreCase)) DeleteDir(o.BackupPath);
        o.Status = "rolled-back"; await db.SaveChangesAsync();
    }

    public static async Task<ValidationResult> ValidateAsync(string dir, CancellationToken ct = default, bool allowBuild = false)
    {
        var msgs = new List<string>(); bool ok = true;
        foreach (var f in ProjectImporter.Enumerate(dir).Where(f => f.EndsWith(".cs")).Take(3000))
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(f));
            var errs = tree.GetDiagnostics(ct).Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Take(3).ToList();
            foreach (var e in errs) { ok = false; msgs.Add($"{Path.GetRelativePath(dir, f)}: {e.GetMessage()}"); }
        }
        msgs.Add(ok ? "✔ C# syntax check: no errors." : "✘ C# syntax errors.");
        if (Which("python") != null)
            foreach (var f in ProjectImporter.Enumerate(dir).Where(f => f.EndsWith(".py")).Take(300))
            { var (c, _, e) = await Run("python", $"-I -m py_compile \"{f}\"", dir, 20000, ct); if (c != 0) { ok = false; msgs.Add($"{Path.GetRelativePath(dir, f)}: {e.Trim().Split('\n').Last()}"); } }
        if (Which("node") != null)
            foreach (var f in ProjectImporter.Enumerate(dir).Where(f => f.EndsWith(".js") || f.EndsWith(".mjs")).Take(300))
            { var (c, _, e) = await Run("node", $"--check \"{f}\"", dir, 20000, ct); if (c != 0) { ok = false; msgs.Add($"{Path.GetRelativePath(dir, f)}: {e.Trim().Split('\n').FirstOrDefault()}"); } }
        // أقرب ملف بناء: كثير من المشاريع تضعه داخل src وليس في الجذر
        var proj = ProjectImporter.Enumerate(dir).Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(f => (Full: f, Rel: Path.GetRelativePath(dir, f))).OrderBy(f => f.Rel.Count(c => c is '\\' or '/')).ThenBy(f => f.Rel.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).Select(f => f.Full).FirstOrDefault();
        if (proj != null && !allowBuild) msgs.Add("ℹ dotnet build skipped: building runs code from the project. Tick 'Allow build' only for projects you trust.");
        else if (proj != null && Which("dotnet") != null)
        {
            var (c, o, e) = await Run("dotnet", $"build \"{proj}\" --nologo -v q", dir, 180000, ct);
            if (c == 0) msgs.Add("✔ dotnet build succeeded."); else { ok = false; msgs.Add("✘ dotnet build failed: " + string.Join(" | ", (o + e).Split('\n').Where(l => l.Contains("error")).Take(5).Select(l => l.Trim()))); }
        }
        return new ValidationResult(ok, msgs);
    }

    static string? Which(string exe) => Environment.GetEnvironmentVariable("PATH")?.Split(';').Select(p => { try { return Path.Combine(p, exe + ".exe"); } catch { return ""; } }).FirstOrDefault(File.Exists);
    static async Task<(int, string, string)> Run(string exe, string args, string cwd, int timeoutMs, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!; var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, "", "timeout"); }
        return (p.ExitCode, await o, await e);
    }
    static string Safe(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"[^\w.\-]", "_");
    static void CopyDir(string src, string dst, CancellationToken ct)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in ProjectImporter.Enumerate(src)) { ct.ThrowIfCancellationRequested(); var t = Path.Combine(dst, Path.GetRelativePath(src, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t, true); }
    }
    public static void DeleteDir(string d) { foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(d, true); }
}

/// <summary>التعديل الذكي المتحكَّم به: يعرض Diff، ثم (بموافقة) يطبّق مع نسخة احتياطية وسجل وتراجع.</summary>
public record EditProposal(string RelPath, string NewContent);
public record ModificationPreview(string RelPath, bool IsNew, string Unified, int Added, int Removed);

public sealed class ModificationService
{
    readonly IDbFactory _f; readonly string _backups;
    public ModificationService(IDbFactory f, string dataDir) { _f = f; _backups = Path.Combine(dataDir, "backups"); Directory.CreateDirectory(_backups); }

    public List<ModificationPreview> Preview(Project p, IEnumerable<EditProposal> edits)
    {
        var res = new List<ModificationPreview>();
        foreach (var e in edits)
        {
            var full = SafePath(p.RootPath, e.RelPath); var old = File.Exists(full) ? File.ReadAllText(full) : "";
            var (a, r) = DiffEngine.Stats(old, e.NewContent);
            res.Add(new(e.RelPath, !File.Exists(full), DiffEngine.Unified(e.RelPath, old, e.NewContent), a, r));
        }
        return res;
    }

    public async Task<long> ApplyAsync(Project p, IEnumerable<EditProposal> edits, string title)
    {
        var list = edits.ToList(); var id = Guid.NewGuid().ToString("N")[..8]; var dir = Path.Combine(_backups, $"{DateTime.Now:yyyyMMdd_HHmmss}_{id}");
        Directory.CreateDirectory(dir); var created = new List<string>(); var changed = new List<string>();
        foreach (var e in list)
        {
            var full = SafePath(p.RootPath, e.RelPath);
            if (File.Exists(full)) { var b = Path.Combine(dir, "files", e.RelPath); Directory.CreateDirectory(Path.GetDirectoryName(b)!); File.Copy(full, b, true); changed.Add(e.RelPath); } else created.Add(e.RelPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, e.NewContent);
        }
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(new { created, changed, root = p.RootPath }));
        await using var db = _f.Create();
        var o = new OperationLog { Kind = "modify", ProjectId = p.Id, Title = title, Status = "applied", BackupPath = dir, DetailJson = JsonSerializer.Serialize(new { created, changed }) };
        db.Operations.Add(o); await db.SaveChangesAsync(); return o.Id;
    }

    public async Task RollbackAsync(long opId)
    {
        await using var db = _f.Create(); var o = await db.Operations.FindAsync(opId); if (o?.BackupPath == null || o.Status != "applied") return;
        var man = JsonDocument.Parse(File.ReadAllText(Path.Combine(o.BackupPath, "manifest.json"))).RootElement; var root = man.GetProperty("root").GetString()!;
        foreach (var c in man.GetProperty("created").EnumerateArray()) { var f = SafePath(root, c.GetString()!); if (File.Exists(f)) File.Delete(f); }
        foreach (var c in man.GetProperty("changed").EnumerateArray()) File.Copy(Path.Combine(o.BackupPath, "files", c.GetString()!), SafePath(root, c.GetString()!), true);
        o.Status = "rolled-back"; await db.SaveChangesAsync();
    }

    static string SafePath(string root, string rel)
    {
        var full = Path.GetFullPath(Path.Combine(root, rel)); var r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        if (!full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Path outside the project: " + rel);
        return full;
    }
}
