using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using DevLens.Core;
using DevLens.Database;
using Microsoft.EntityFrameworkCore;

namespace DevLens.Infrastructure;

public sealed class ProjectImporter
{
    public const long MaxZipUncompressedBytes = 2L * 1024 * 1024 * 1024;
    public const int MaxZipEntries = 200_000;
    readonly IDbFactory _db;
    readonly string _workspaceDir;

    public ProjectImporter(IDbFactory db, string workspaceDir)
    {
        _db = db; _workspaceDir = workspaceDir;
        Directory.CreateDirectory(workspaceDir);
    }

    // ---------- مجلد محلي (يُقرأ في مكانه ولا يُعدَّل أبداً) ----------
    public async Task<ImportResult> ImportFolderAsync(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return Fail($"Folder not found: {folder}");
        var full = Path.GetFullPath(folder);
        var isGit = Directory.Exists(Path.Combine(full, ".git"));
        var p = new Project
        {
            Name = new DirectoryInfo(full).Name, RootPath = full, SourceLocation = full,
            Source = isGit ? ProjectSource.ExistingGit : ProjectSource.LocalFolder
        };
        if (isGit) { p.GitBranch = await GitAsync(full, "rev-parse --abbrev-ref HEAD", ct); p.GitRemote = await GitAsync(full, "config --get remote.origin.url", ct); }
        return await SaveAsync(p, ct);
    }

    // ---------- ZIP مع حماية من Zip-Slip وقنابل الضغط ----------
    public async Task<ImportResult> ImportZipAsync(string zipPath, CancellationToken ct = default)
    {
        if (!File.Exists(zipPath)) return Fail($"File not found: {zipPath}");
        var name = Path.GetFileNameWithoutExtension(zipPath);
        var dest = UniqueDir(name);
        try
        {
            ExtractSafe(zipPath, dest);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            TryDelete(dest);
            return Fail($"Archive import failed: {ex.Message}");
        }
        // إذا كان الأرشيف بمجلد جذر واحد، ندخل إليه
        var entries = Directory.GetFileSystemEntries(dest);
        var root = entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : dest;
        var p = new Project { Name = name, RootPath = root, SourceLocation = Path.GetFullPath(zipPath), Source = ProjectSource.Zip };
        return await SaveAsync(p, ct);
    }

    public static void ExtractSafe(string zipPath, string dest)
    {
        Directory.CreateDirectory(dest);
        var destFull = Path.GetFullPath(dest).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > MaxZipEntries) throw new InvalidOperationException("The archive contains too many files.");
        long total = 0;
        foreach (var e in zip.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(dest, e.FullName));
            if (!target.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Suspicious path in archive (Path Traversal): {e.FullName}");
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            total += e.Length;
            if (total > MaxZipUncompressedBytes) throw new InvalidOperationException("Extracted archive size exceeds the allowed limit.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: false);
        }
    }

    // ---------- GitHub (git clone سطحي، رابط https فقط) ----------
    static readonly Regex GitUrl = new(@"^https://(www\.)?(github\.com|gitlab\.com|codeberg\.org|bitbucket\.org)/(?<p>[\w.\-]+(/[\w.\-]+)+?)(\.git)?/?(/(-/)?(tree|src/branch)/(?<b>[\w.\-/]+))?$", RegexOptions.IgnoreCase);
    public async Task<ImportResult> CloneGitHubAsync(string url, CancellationToken ct = default)
    {
        url = url.Trim(); var um = GitUrl.Match(url);
        if (!um.Success || url.Contains("..")) return Fail("The URL must look like https://github.com/owner/repo (GitHub, GitLab, Codeberg or Bitbucket)");
        var branch = um.Groups["b"].Value.TrimEnd('/'); if (branch.StartsWith('-')) return Fail("Invalid branch.");
        url = "https://" + new Uri(url).Host + "/" + um.Groups["p"].Value;
        var repo = um.Groups["p"].Value.Split('/')[^1];
        var dest = UniqueDir(repo);
        // آخر نسخة فقط (بدون التاريخ)، ومسارات طويلة، وبدون روابط رمزية أو مشاريع فرعية
        var (code, _, err) = await RunAsync("git", $"-c core.longpaths=true -c core.symlinks=false -c core.hooksPath=NUL -c protocol.file.allow=never clone --depth 1 --single-branch --no-tags {(branch != "" ? $"--branch \"{branch}\" " : "")}-- \"{url}\" \"{dest}\"", null, ct);
        if (code != 0) { TryDelete(dest); return Fail($"git clone failed: {err.Trim()}"); }
        var p = new Project
        {
            Name = repo, RootPath = dest, SourceLocation = url, Source = ProjectSource.GitHub, GitRemote = url,
            GitBranch = await GitAsync(dest, "rev-parse --abbrev-ref HEAD", ct)
        };
        return await SaveAsync(p, ct);
    }

    // ---------- حفظ + فحص سلامة الهيكل ----------
    async Task<ImportResult> SaveAsync(Project p, CancellationToken ct)
    {
        var warnings = Validate(p.RootPath);
        if (warnings.Any(w => w.Code == "EMPTY")) return new ImportResult(null, warnings, "The folder is empty; nothing to import.");
        await using var db = _db.Create();
        if (await db.Projects.AnyAsync(x => x.RootPath == p.RootPath && !x.IsArchived, ct))
            return new ImportResult(null, warnings, "This project is already imported.");
        db.Projects.Add(p);
        await db.SaveChangesAsync(ct);
        return new ImportResult(p, warnings, null);
    }

    public static List<ProjectWarning> Validate(string root)
    {
        var w = new List<ProjectWarning>();
        int files = 0, code = 0;
        foreach (var f in Enumerate(root))
        {
            files++;
            if (LanguageDetector.IsCode(LanguageDetector.Detect(f))) code++;
            if (files > 500_000) { w.Add(new("HUGE", "Very large project (>500k files); indexing may be slow.")); break; }
        }
        if (files == 0) w.Add(new("EMPTY", "The folder is empty."));
        else if (code == 0) w.Add(new("NO_SOURCE", "No supported source files found; the project may be incomplete or use an unsupported language."));
        var exe = Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly)
            .Count(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        if (exe > 0) w.Add(new("BINARIES", $"{exe} executable/DLL file(s) in the root. They will not be run (use Reverse Engineering to analyse them)."));
        return w;
    }

    public static IEnumerable<string> Enumerate(string root)
    {
        var stack = new Stack<string>(); stack.Push(root); bool recovered = File.Exists(Path.Combine(root, "BINARY.md")); // برنامج مسترجع: نسخته الأصلية ليست كوداً يُفهرس
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            IEnumerable<string> dirs, files;
            try { dirs = Directory.EnumerateDirectories(d); files = Directory.EnumerateFiles(d); }
            catch (Exception) { continue; }
            foreach (var f in files) yield return f;
            foreach (var s in dirs)
            {
                var n = Path.GetFileName(s);
                if (LanguageDetector.IgnoredDirs.Contains(n) || recovered && d == root && (n is "original" or "unpacked")) continue;
                if (n.Equals("packages", StringComparison.OrdinalIgnoreCase) && IsNuGetCache(s)) continue; // packages في المستودعات الكبيرة كود حقيقي
                // نتجاهل الروابط الرمزية لتفادي الخروج من المجلد
                try { if (new DirectoryInfo(s).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; } catch { continue; }
                stack.Push(s);
            }
        }
    }

    static bool IsNuGetCache(string dir) { try { return Directory.EnumerateDirectories(dir).Take(5).Any(d => Directory.EnumerateFiles(d, "*.nupkg").Any()); } catch (Exception) { return true; } }

    // ---------- إدارة ----------
    public async Task ArchiveAsync(Guid id, bool archived)
    {
        await using var db = _db.Create();
        var p = await db.Projects.FindAsync(id);
        if (p == null) return;
        p.IsArchived = archived; await db.SaveChangesAsync();
    }

    /// <summary>يحذف المشروع من DevLens (وفهرسه). المجلد الأصلي لا يُمس؛ النسخ المستخرجة داخل workspace فقط تُحذف.</summary>
    public async Task RemoveAsync(Guid id)
    {
        await using var db = _db.Create();
        var p = await db.Projects.FindAsync(id);
        if (p == null) return;
        await db.Database.ExecuteSqlRawAsync("DELETE FROM chunk_fts2 WHERE rowid IN (SELECT rowid FROM chunk_map WHERE projectId = {0})", id.ToString());
        await db.Database.ExecuteSqlRawAsync("DELETE FROM chunk_map WHERE projectId = {0}", id.ToString());
        db.Projects.Remove(p); await db.SaveChangesAsync();
        var ws = Path.GetFullPath(_workspaceDir).TrimEnd('\\') + "\\";
        if ((p.Source is ProjectSource.Zip or ProjectSource.GitHub) && Path.GetFullPath(p.RootPath).StartsWith(ws, StringComparison.OrdinalIgnoreCase))
            TryDelete(p.RootPath);
    }

    // ---------- أدوات ----------
    string UniqueDir(string name)
    {
        var safe = Regex.Replace(name, @"[^\w.\-]", "_");
        var d = Path.Combine(_workspaceDir, safe);
        for (int i = 2; Directory.Exists(d); i++) d = Path.Combine(_workspaceDir, $"{safe}_{i}");
        return d;
    }
    static void TryDelete(string d)
    {
        try
        {
            if (!Directory.Exists(d)) return;
            foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(d, true);
        }
        catch { }
    }
    static ImportResult Fail(string m) => new(null, Array.Empty<ProjectWarning>(), m);
    static async Task<string?> GitAsync(string dir, string args, CancellationToken ct)
    {
        var (c, o, _) = await RunAsync("git", args, dir, ct);
        return c == 0 ? o.Trim() : null;
    }
    static async Task<(int, string, string)> RunAsync(string exe, string args, string? cwd, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            if (cwd != null) psi.WorkingDirectory = cwd;
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var pr = Process.Start(psi)!;
            var o = pr.StandardOutput.ReadToEndAsync(ct); var e = pr.StandardError.ReadToEndAsync(ct);
            await pr.WaitForExitAsync(ct);
            return (pr.ExitCode, await o, await e);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception) { return (-1, "", "git is not installed or not on PATH."); }
    }
}

/// <summary>واجهة عامة لتعداد ملفات المشروع (تتجاهل node_modules/.git/الروابط الرمزية).</summary>
public static class ProjectImporterAccess
{
    public static IEnumerable<string> Enumerate(string root) => ProjectImporter.Enumerate(root);
}
