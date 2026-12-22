using System.Text.RegularExpressions;
using DevLens.Core;
using DevLens.Database;
using Microsoft.EntityFrameworkCore;

namespace DevLens.MergeEngine;

public record FileOp(string SrcRel, string DstRel, string Status, string Why);

public class MergePlan
{
    public Guid SrcId, DstId; public string SrcName = "", DstName = "", SrcRoot = "", DstRoot = "", TargetSubdir = "";
    public List<string> Selected = new();
    public List<FileOp> Ops = new();
    public List<(string Name, string? Version)> PackagesToAdd = new();
    public List<string> PackageConflicts = new(), SymbolClashes = new(), Risks = new(), Security = new(), Tests = new(), Unresolved = new();
    public string SrcLicense = "unknown", DstLicense = "unknown";
    public bool Feasible = true; public string? Blocker;
    public string Rollback = "The isolated working copy is deleted entirely; the two original projects are never touched.";
    public string Render()
    {
        var s = new System.Text.StringBuilder();
        s.AppendLine($"INTEGRATION PLAN: {SrcName}  →  {DstName}  (target: /{TargetSubdir})");
        s.AppendLine(Feasible ? "Feasibility: possible (see risks)" : "Feasibility: BLOCKED — " + Blocker);
        s.AppendLine($"\nSelected: {string.Join(", ", Selected.Select(x => x == "" ? "(entire project)" : x))}");
        s.AppendLine($"\nFiles: {Ops.Count(o => o.Status == "New")} new · {Ops.Count(o => o.Status == "Conflict")} conflicts · {Ops.Count(o => o.Status == "Identical")} identical");
        foreach (var o in Ops.Take(60)) s.AppendLine($"  [{o.Status}] {o.SrcRel} → {o.DstRel}   ({o.Why})");
        if (Ops.Count > 60) s.AppendLine($"  … +{Ops.Count - 60} more");
        if (PackagesToAdd.Count > 0) s.AppendLine("\nPackages the destination would need: " + string.Join(", ", PackagesToAdd.Select(p => p.Name + (p.Version != null ? " " + p.Version : ""))));
        if (PackageConflicts.Count > 0) s.AppendLine("⚠ Package version conflicts: " + string.Join("; ", PackageConflicts));
        if (SymbolClashes.Count > 0) s.AppendLine("⚠ Same-named types already in destination: " + string.Join(", ", SymbolClashes.Take(15)));
        if (Unresolved.Count > 0) s.AppendLine("ℹ Imports I could not resolve locally (verify manually): " + string.Join(", ", Unresolved.Take(15)));
        s.AppendLine($"\nLicenses: source={SrcLicense}, destination={DstLicense}");
        foreach (var r in Risks) s.AppendLine("⚠ " + r);
        foreach (var r in Security) s.AppendLine("🔒 " + r);
        s.AppendLine("\nValidation to run: " + string.Join("; ", Tests));
        s.AppendLine("Rollback: " + Rollback);
        s.AppendLine("\nNote: this plan is produced by local static analysis only (no AI). Dependency resolution covers C#, JS/TS and Python; other languages are copied as-is.");
        return s.ToString();
    }
}

public sealed class MergePlanner
{
    readonly IDbFactory _f;
    public MergePlanner(IDbFactory f) { _f = f; }
    static readonly Regex Risky = new(@"Process\.Start|\beval\s*\(|\bexec\s*\(|os\.system|subprocess|Runtime\.getRuntime|(password|secret|api[_-]?key)\s*[=:]\s*[""'][^""']{4,}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<MergePlan> PlanAsync(Guid srcId, IEnumerable<string> selected, Guid dstId, string targetSubdir, bool includeDependencies = true, CancellationToken ct = default)
    {
        await using var db = _f.Create();
        var src = await db.Projects.AsNoTracking().FirstAsync(p => p.Id == srcId, ct); var dst = await db.Projects.AsNoTracking().FirstAsync(p => p.Id == dstId, ct);
        var plan = new MergePlan { SrcId = srcId, DstId = dstId, SrcName = src.Name, DstName = dst.Name, SrcRoot = src.RootPath, DstRoot = dst.RootPath, TargetSubdir = targetSubdir.Trim('/', '\\').Replace('\\', '/'), Selected = selected.ToList() };
        if (srcId == dstId) { plan.Feasible = false; plan.Blocker = "Source and destination are the same project."; return plan; }
        if (src.Status != IndexStatus.Indexed || dst.Status != IndexStatus.Indexed) { plan.Feasible = false; plan.Blocker = "Both projects must be indexed before planning (press Index)."; return plan; }

        var sf = await db.Files.AsNoTracking().Where(f => f.ProjectId == srcId).ToListAsync(ct);
        var df = (await db.Files.AsNoTracking().Where(f => f.ProjectId == dstId).ToListAsync(ct)).ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
        var byPath = sf.ToDictionary(f => f.RelativePath);
        var chosen = new Dictionary<string, string>(); // rel → why
        foreach (var sel in plan.Selected)
        {
            var file = sel.Contains('#') ? sel[..sel.IndexOf('#')] : sel;
            if (file.StartsWith('@')) continue;
            foreach (var f in sf.Where(f => file == "" || f.RelativePath == file || f.RelativePath.StartsWith(file + "/")))
                chosen.TryAdd(f.RelativePath, sel.Contains('#') ? "selected symbol (whole file is copied)" : "selected");
        }
        if (chosen.Count == 0) { plan.Feasible = false; plan.Blocker = "No files selected."; return plan; }

        // إغلاق الاعتماديات داخل المصدر
        var srcPkgs = await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == srcId && d.Kind == DependencyKind.Package && !d.Target.StartsWith("framework:")).ToListAsync(ct);
        var (extra, needPkgs, unresolved) = (await DependencyResolver.LoadAsync(_f, src, ct)).Close(chosen.Keys.ToList());
        foreach (var (h, by) in extra) if (includeDependencies && byPath.ContainsKey(h)) chosen.TryAdd(h, $"dependency of {by}"); else unresolved.Add($"{h} (needed by {by})");
        plan.Unresolved = unresolved.Take(30).ToList();

        // عمليات الملفات
        var root = plan.TargetSubdir.Length > 0 ? plan.TargetSubdir + "/" : "";
        foreach (var (rel, why) in chosen.OrderBy(k => k.Key))
        {
            var dstRel = root + rel; string status = "New";
            if (df.TryGetValue(dstRel, out var ex)) status = ex.Hash == byPath[rel].Hash ? "Identical" : "Conflict";
            plan.Ops.Add(new FileOp(rel, dstRel, status, why));
        }

        // حزم + تعارض إصدارات
        var dstPkgs = await db.Dependencies.AsNoTracking().Where(d => d.ProjectId == dstId && d.Kind == DependencyKind.Package).ToListAsync(ct);
        foreach (var n in needPkgs)
        {
            var s = srcPkgs.First(p => p.Target == n); var d = dstPkgs.FirstOrDefault(p => p.Target.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (d == null) plan.PackagesToAdd.Add((n, s.Version)); else if (d.Version != s.Version) plan.PackageConflicts.Add($"{n}: source {s.Version} vs destination {d.Version}");
        }
        // تعارض أسماء الأنواع
        var kinds = new[] { SymbolKind.Class, SymbolKind.Interface, SymbolKind.Struct, SymbolKind.Enum };
        var chosenFiles = chosen.Keys.ToHashSet();
        var srcTypes = (await db.Symbols.AsNoTracking().Where(s => s.ProjectId == srcId && kinds.Contains(s.Kind)).Select(s => new { s.Name, s.FilePath }).ToListAsync(ct)).Where(s => chosenFiles.Contains(s.FilePath)).Select(s => s.Name).ToHashSet();
        var dstTypes = (await db.Symbols.AsNoTracking().Where(s => s.ProjectId == dstId && kinds.Contains(s.Kind)).Select(s => s.Name).ToListAsync(ct)).ToHashSet();
        var overwritten = plan.Ops.Where(o => o.Status != "New").Select(o => o.SrcRel).ToHashSet();
        plan.SymbolClashes = srcTypes.Intersect(dstTypes).Where(n => !plan.Ops.Any(o => o.Status != "New" && overwritten.Contains(o.SrcRel) && false)).Take(30).ToList();

        // لغات
        var srcLangs = chosen.Keys.Select(r => byPath[r].Language).Where(LanguageDetector.IsCode).Distinct().ToList();
        var dstLangs = df.Values.Select(f => f.Language).Where(LanguageDetector.IsCode).Distinct().ToList();
        if (srcLangs.Count > 0 && dstLangs.Count > 0 && !srcLangs.Intersect(dstLangs).Any())
        { plan.Feasible = false; plan.Blocker = $"Code languages are completely different (source: {string.Join("/", srcLangs)} — destination: {string.Join("/", dstLangs)}). A direct merge is not possible; alternatives: connect through an API / separate process, or port manually or with AI help."; }
        else if (srcLangs.Except(dstLangs).Any()) plan.Risks.Add($"Source languages not present in destination: {string.Join(", ", srcLangs.Except(dstLangs))}");
        if (plan.Ops.Any(o => o.Status == "Conflict")) plan.Risks.Add($"{plan.Ops.Count(o => o.Status == "Conflict")} file(s) already exist in the destination with different content — they are replaced only with your explicit approval.");
        if (plan.SymbolClashes.Count > 0) plan.Risks.Add("Duplicate type names may cause compile errors.");
        if (plan.PackageConflicts.Count > 0) plan.Risks.Add("Package version conflicts need a manual decision.");
        if (dst.RootPath != "" && src.Source == ProjectSource.GitHub) plan.Risks.Add("Check the source repository's license before reuse.");

        // رخص + أمن
        plan.SrcLicense = DetectLicense(src.RootPath); plan.DstLicense = DetectLicense(dst.RootPath);
        if (plan.SrcLicense != plan.DstLicense && plan.SrcLicense != "unknown") plan.Risks.Add($"License mismatch: {plan.SrcLicense} ← {plan.DstLicense} (check compatibility).");
        int risky = 0;
        foreach (var rel in chosen.Keys.Where(r => LanguageDetector.IsCode(byPath[r].Language)).Take(500))
        {
            try { var p = Path.Combine(src.RootPath, rel); if (File.Exists(p) && Risky.IsMatch(File.ReadAllText(p))) { risky++; if (risky <= 5) plan.Security.Add($"Sensitive pattern in {rel} (command execution / eval / possible embedded secret)"); } } catch (IOException) { }
        }
        if (risky > 5) plan.Security.Add($"+{risky - 5} more files with sensitive patterns");
        plan.Tests = new() { "Syntax check (Roslyn for C# / py_compile / node --check when available)", "dotnet build if a .NET project exists in the working copy" };
        return plan;
    }

    public static string DetectLicense(string root)
    {
        try
        {
            var f = Directory.EnumerateFiles(root).FirstOrDefault(x => Regex.IsMatch(Path.GetFileName(x), "^(LICEN[SC]E|COPYING)", RegexOptions.IgnoreCase)); if (f == null) return "unknown";
            var t = File.ReadAllText(f); if (t.Length > 20000) t = t[..20000];
            if (t.Contains("GNU AFFERO", StringComparison.OrdinalIgnoreCase)) return "AGPL"; if (t.Contains("GNU LESSER", StringComparison.OrdinalIgnoreCase)) return "LGPL";
            if (t.Contains("GNU GENERAL PUBLIC", StringComparison.OrdinalIgnoreCase)) return "GPL"; if (t.Contains("Apache License", StringComparison.OrdinalIgnoreCase)) return "Apache-2.0";
            if (t.Contains("Mozilla Public", StringComparison.OrdinalIgnoreCase)) return "MPL"; if (t.Contains("Permission is hereby granted", StringComparison.OrdinalIgnoreCase)) return "MIT";
            if (t.Contains("Redistribution and use", StringComparison.OrdinalIgnoreCase)) return "BSD"; return "custom";
        }
        catch { return "unknown"; }
    }
}
