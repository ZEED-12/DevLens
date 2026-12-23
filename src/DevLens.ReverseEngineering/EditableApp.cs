using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevLens.ReverseEngineering;

/// <summary>
/// يحوّل نسخة البرنامج إلى مشروع يُفتح في VS Code ويُعدّل ويُبنى: يفك واجهات الويب، يرتب كودها، ويكتب ملفات البناء.
/// original لا يتغير أبداً؛ البناء يخرج في مجلد build.
/// </summary>
public static class EditableApp
{
    /// <summary>from: المجلد القابل للتعديل. to: مكانه داخل البرنامج. kind: zip أو folder. remove: ما يحل محله.</summary>
    public sealed record Part(string from, string to, string kind, string? remove = null);
    sealed record Plan(string main, List<Part> parts);
    static readonly EnumerationOptions All = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
    static readonly UTF8Encoding Utf8 = new(false, true);

    public static (string Text, int Parts) Make(string dir, string mainFile, ProgramKind? kind = null, CancellationToken ct = default)
    {
        var orig = Path.GetFullPath(Path.Combine(dir, "original")); var app = Path.Combine(dir, "app"); var parts = new List<Part>(); int files = 0; bool electron = Directory.Exists(app);
        if (electron && File.Exists(Path.Combine(orig, "resources", "app.asar"))) parts.Add(new("app", "resources/app", "folder", "resources/app.asar"));
        else if (!electron)
        {
            foreach (var f in Directory.EnumerateFiles(orig, "*", All).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".spa" or ".nw" or ".zip").ToList())
            {
                ct.ThrowIfCancellationRequested(); var n = Path.GetFileNameWithoutExtension(f); var to = Path.Combine(app, n); for (int k = 2; Directory.Exists(to); k++) to = Path.Combine(app, $"{n}-{k}"); int c = Unzip(f, to, ct); if (c == 0) continue; files += c; parts.Add(new(Rel(dir, to), Rel(orig, f), "zip"));
            }
        }
        bool sln = Directory.GetFiles(dir, "*.sln").Length > 0; var main = Rel(ProgramKind.Root(mainFile), Path.GetFullPath(mainFile)); if (!File.Exists(Path.Combine(orig, main))) main = Path.GetFileName(mainFile);
        // لعبة Unity: نبني كودها ونضع الناتج مكان الأصلي داخل اللعبة
        if (kind?.ManagedMain is { } mm) foreach (var p in Directory.GetDirectories(dir).Select(Path.GetFileName).Where(p => File.Exists(Path.Combine(dir, p!, p + ".csproj")))) parts.Add(new(p!, Rel(ProgramKind.Root(mainFile), Path.Combine(Path.GetDirectoryName(mm)!, p + ".dll")), "dll"));
        if (!electron && (!sln || kind?.ManagedMain != null)) files += Loose(dir, orig, parts, ct);
        long hidden = parts.Count > 0 ? Snapshots(dir, orig, parts, ct) : 0; int tidy = Tidy(dir, parts, ct); if (parts.Count > 0) { File.WriteAllText(Path.Combine(dir, "devlens.build.json"), JsonSerializer.Serialize(new Plan(main, parts), new JsonSerializerOptions { WriteIndented = true })); File.WriteAllText(Path.Combine(dir, "build.ps1"), Script, new UTF8Encoding(true)); }
        Workspace(dir, main, parts, sln && parts.Count == 0); if (parts.Count == 0) return ("", 0);
        return ((electron ? "" : $"{files} editable file(s), ") + $"{tidy} packed file(s) made readable" + (hidden > 0 ? $", {hidden / 1000:N0}k characters of code recovered from the start-up snapshot" : ""), parts.Count);
    }
    static string Rel(string root, string f) => Path.GetRelativePath(root, f).Replace('\\', '/');

    /// <summary>يفك الملف إذا كان أرشيف واجهة ويب (فيه html أو js)، وإلا يتركه.</summary>
    static int Unzip(string file, string to, CancellationToken ct)
    {
        try
        {
            using var z = ZipFile.OpenRead(file); var e = z.Entries.Where(x => x.Name != "").ToList(); if (!e.Any(x => Path.GetExtension(x.Name).ToLowerInvariant() is ".js" or ".html")) return 0; if (e.Count > 200_000 || e.Sum(x => x.Length) > 2L << 30) return 0; var root = Path.GetFullPath(to) + "\\";
            foreach (var x in e) { ct.ThrowIfCancellationRequested(); var t = Path.GetFullPath(Path.Combine(to, x.FullName)); if (!t.StartsWith(root, StringComparison.OrdinalIgnoreCase) || x.FullName.Contains(':')) throw new InvalidOperationException("Unsafe path in " + Path.GetFileName(file)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); x.ExtractToFile(t, true); } return e.Count;
        }
        catch (InvalidDataException) { return 0; }
    }

    static readonly HashSet<string> Scripts = new(StringComparer.OrdinalIgnoreCase) { ".js", ".mjs", ".cjs", ".html", ".htm", ".css", ".lua", ".py", ".rpy", ".rb", ".gd", ".cs", ".nut", ".as", ".vbs", ".ps1", ".bat", ".cmd", ".sql", ".glsl", ".hlsl", ".vert", ".frag", ".shader", ".fx", ".qml", ".php", ".pl", ".tcl" };
    static readonly HashSet<string> Settings = new(StringComparer.OrdinalIgnoreCase) { ".json", ".ini", ".cfg", ".conf", ".config", ".xml", ".yaml", ".yml", ".toml", ".csv", ".properties", ".svg" };
    /// <summary>قاعدة عامة لأي برنامج: كل ملف كود أو إعدادات مكتوب كنص يصير قابلاً للتعديل، ويرجع مكانه عند البناء.</summary>
    static int Loose(string dir, string orig, List<Part> parts, CancellationToken ct)
    {
        var all = Directory.EnumerateFiles(orig, "*", All).Where(f => (Scripts.Contains(Path.GetExtension(f)) || Settings.Contains(Path.GetExtension(f))) && !Regex.IsMatch(f, @"\\node_modules\\|\.(deps|runtimeconfig)\.json$|\\(_CommonRedist|Redist)\\", RegexOptions.IgnoreCase) && !Regex.IsMatch(Path.GetFileName(f), @"licen[sc]e|copying|notice", RegexOptions.IgnoreCase)).Take(30_000).Where(f => new FileInfo(f).Length is > 0 and < 30_000_000).ToList();
        // إعدادات بلا أي كود، وعندنا أجزاء أهم: لا نزحم المشروع بها
        if (all.Count == 0 || parts.Count > 0 && !all.Any(f => Scripts.Contains(Path.GetExtension(f)))) return 0; var to = Path.Combine(dir, "app", "files"); int n = 0;
        foreach (var f in all) { ct.ThrowIfCancellationRequested(); if (Binary(f)) continue; var t = Path.Combine(to, Path.GetRelativePath(orig, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t, true); n++; } if (n > 0) parts.Add(new("app/files", ".", "overlay")); return n;
    }
    static bool Binary(string f) { var b = new byte[4096]; using var s = File.OpenRead(f); int n = s.Read(b, 0, b.Length); return !(n > 1 && (b[0] == 0xFF && b[1] == 0xFE || b[0] == 0xFE && b[1] == 0xFF)) && Array.IndexOf(b, (byte)0, 0, n) >= 0; }

    static int Tidy(string dir, List<Part> parts, CancellationToken ct)
    {
        int n = 0; foreach (var p in parts.Where(p => p.kind != "dll"))
        {
            var root = Path.Combine(dir, p.from); var all = Directory.EnumerateFiles(root, "*", All).Where(f => !Rel(root, f).Contains("node_modules/")).ToList();
            // صفحة تتحقق من بصمة ملفاتها: أي تغيير يوقفها، فنترك الملفات كما هي
            if (all.Where(f => f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length < 2_000_000).Any(f => Regex.IsMatch(File.ReadAllText(f), @"\sintegrity=[""']?sha"))) continue;
            Parallel.ForEach(all.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".js" or ".mjs" or ".cjs" or ".css"), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = ct }, f =>
            {
                if (new FileInfo(f).Length > 60_000_000) return; string t; try { t = File.ReadAllText(f, Utf8); } catch (DecoderFallbackException) { return; } var r = f.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? CodeTidy.Css(t) : CodeTidy.Js(t); if (!ReferenceEquals(r, t)) { File.WriteAllText(f, r, Utf8); Interlocked.Increment(ref n); }
            });
        }
        return n;
    }

    /// <summary>بعض البرامج تضع كود واجهتها داخل لقطة تشغيل V8 بدل ملفات js. نستخرجه ونجعل الصفحة تحمّله، حتى يؤثر تعديله.</summary>
    static long Snapshots(string dir, string orig, List<Part> parts, CancellationToken ct)
    {
        long total = 0; foreach (var f in Directory.EnumerateFiles(orig, "*snapshot*.bin", All).Where(f => new FileInfo(f).Length is > 3_000_000 and < 500_000_000).ToList())
        {
            foreach (var code in Sources(File.ReadAllBytes(f)))
            {
                ct.ThrowIfCancellationRequested(); var name = Regex.Match(code[^Math.Min(300, code.Length)..], @"sourceMappingURL=([\w~.\-]+\.js)\.map").Groups[1].Value; if (name == "") continue; bool used = false;
                foreach (var h in parts.Where(p => p.kind != "dll").SelectMany(p => Directory.EnumerateFiles(Path.Combine(dir, p.from), "*.html", SearchOption.TopDirectoryOnly)))
                {
                    var t = File.ReadAllText(h); var m = Regex.Matches(t, @"<script\b[^>]*\bsrc=""(/?)([\w~.\-]+)-snapshot\.js""[^>]*></script>").FirstOrDefault(m => name.StartsWith(m.Groups[2].Value + "-", StringComparison.OrdinalIgnoreCase)); if (m == null) continue; var js = Path.Combine(Path.GetDirectoryName(h)!, name); if (File.Exists(js)) continue;
                    File.WriteAllText(js, code, new UTF8Encoding(false)); File.WriteAllText(h, t.Insert(m.Index, m.Value.Replace(m.Groups[2].Value + "-snapshot.js", name)), new UTF8Encoding(false)); used = true; break;
                }
                if (!used) { Directory.CreateDirectory(Path.Combine(dir, "code")); File.WriteAllText(Path.Combine(dir, "code", name), code, new UTF8Encoding(false)); } total += code.Length;
            }
        }
        return total;
    }
    /// <summary>نصوص الكود الطويلة داخل اللقطة، بترميز UTF-16 أو Latin-1.</summary>
    static IEnumerable<string> Sources(byte[] b)
    {
        static bool Ok(int c) => c is 9 or 10 or 13 || c >= 32 && c != 0x7f && c < 0xfffe; const int min = 50_000;
        for (int al = 0; al < 2; al++) for (int i = al; i + 1 < b.Length;) { int s = i; while (i + 1 < b.Length && Ok(b[i] | b[i + 1] << 8)) i += 2; if ((i - s) / 2 >= min && Clean(Encoding.Unicode.GetString(b, s, i - s)) is { } t) yield return t; i += 2; }
        for (int i = 0; i < b.Length; i++) { int s = i; while (i < b.Length && Ok(b[i])) i++; if (i - s >= min && Clean(Encoding.Latin1.GetString(b, s, i - s)) is { } t) yield return t; }
    }
    static string? Clean(string t)
    {
        if (t.Take(20_000).Count(c => c < 128) < 18_000) return null; int s = 0; for (int k = 0; k < Math.Min(16, t.Length); k++) if (t[k] >= 128) s = k + 1; t = t[s..]; var m = Regex.Match(t[..Math.Min(400, t.Length)], @"(var |let |const |!function|\(function|\(\(\)|/\*|""use strict""|\(self)"); if (!m.Success) return null; t = t[m.Index..]; var end = Regex.Match(t[^Math.Min(300, t.Length)..], @"//# sourceMappingURL=[\w~.\-]+"); return end.Success ? t[..(t.Length - Math.Min(300, t.Length) + end.Index + end.Length)] : t;
    }

    static void Workspace(string dir, string main, List<Part> parts, bool sln)
    {
        var vs = Path.Combine(dir, ".vscode"); Directory.CreateDirectory(vs); var name = Path.GetFileNameWithoutExtension(main); var json = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }; void J(string f, object o) => File.WriteAllText(Path.Combine(vs, f), JsonSerializer.Serialize(o, json)); var hide = new Dictionary<string, bool> { ["original/**"] = true, ["unpacked/**"] = true, ["build/**"] = true, ["**/bin/**"] = true, ["**/obj/**"] = true };
        J("settings.json", new Dictionary<string, object> { ["search.exclude"] = hide, ["files.watcherExclude"] = hide, ["files.readonlyInclude"] = new Dictionary<string, bool> { ["original/**"] = true, ["unpacked/**"] = true }, ["editor.largeFileOptimizations"] = true });
        bool build = sln || parts.Count > 0; if (build)
        {
            object Task(string label, string cmd, string[] args, object? group) => new { label, type = "process", command = cmd, args, group, problemMatcher = sln ? "$msCompile" : (object)Array.Empty<string>(), presentation = new { reveal = "always", panel = "shared" } }; var ps = new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "${workspaceFolder}/build.ps1" }; var def = new { kind = "build", isDefault = true }; var proj = Directory.GetFiles(dir, "*.sln").Select(f => Path.GetFileNameWithoutExtension(f)).FirstOrDefault() ?? name;
            J("tasks.json", new { version = "2.0.0", tasks = sln ? new[] { Task("Build", "dotnet", new[] { "build", $"${{workspaceFolder}}/{proj}.sln", "-c", "Release", "--nologo" }, def), Task("Build and run", "dotnet", new[] { "run", "-c", "Release", "--project", $"${{workspaceFolder}}/{proj}/{proj}.csproj" }, new { kind = "test", isDefault = true }) } : new[] { Task("Build", "powershell", ps, def), Task("Build and run", "powershell", ps.Append("-Run").ToArray(), new { kind = "test", isDefault = true }) } });
        }
        File.WriteAllText(Path.Combine(dir, ".gitignore"), "original/\nunpacked/\nbuild/\nbin/\nobj/\n"); var sb = new StringBuilder($"# {name}: editable copy\n\n"); sb.Append("| Folder | What it is |\n|---|---|\n| `original` | The program as it was installed. Do not edit it. |\n"); if (sln) sb.Append("| `*.sln` and the project folders | The recovered C# code. Edit this. |\n"); foreach (var p in parts) sb.Append($"| `{p.from}` | {(p.kind == "overlay" ? "Scripts and settings that the program keeps as text" : $"The code of `{p.to}`")}. Edit this. |\n"); if (Directory.Exists(Path.Combine(dir, "assets"))) sb.Append("| `assets` | The files from inside the game's pack. For reading: the build does not put them back. |\n"); if (Directory.Exists(Path.Combine(dir, "code"))) sb.Append("| `code` | Compiled code as readable assembly. For reading only: it cannot be built again. |\n"); if (parts.Count > 0 && !sln) sb.Append("| `build` | Your version, made by the build. |\n");
        sb.Append(build ? "\n## Change it\n\n1. Open this folder in VS Code.\n2. Edit the code.\n3. Press **Ctrl+Shift+B** to build. To build and start it: Terminal → Run Task → **Build and run**.\n\nClose the program before you build again.\n" : "\nThis program is fully compiled (C, C++, Rust or similar). Its original source is not in the files, so there is nothing here that can be edited and built.\n"); if (parts.Count > 0) sb.Append("\nPacked code was split into lines so you can read it. Its original names and comments are not in the program.\n"); sb.Append("\n## Rights\n\nBeing able to read and edit this code does not make it open source. It still belongs to its owner, and its notices and licence checks were kept. Use it to learn or for programs you own. Do not publish it without the owner's permission.\n"); File.WriteAllText(Path.Combine(dir, "README.md"), sb.ToString());
    }

    const string Script = """
param([switch]$Run)
# Puts your edited code into a fresh copy of the program, in the folder "build". The folder "original" is never changed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot; $out = Join-Path $root 'build'
$plan = Get-Content -LiteralPath (Join-Path $root 'devlens.build.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
robocopy (Join-Path $root 'original') $out /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { Write-Host 'error: the program could not be copied. Close it if it is running, then build again.'; exit 1 }
foreach ($p in $plan.parts) {
  $from = (Resolve-Path -LiteralPath (Join-Path $root $p.from)).Path; $to = Join-Path $out $p.to
  if ($p.remove) { Remove-Item -LiteralPath (Join-Path $out $p.remove) -Force -ErrorAction SilentlyContinue }
  if ($p.kind -eq 'folder') {
    robocopy $from $to /MIR /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "error: $($p.to) could not be written."; exit 1 }
  } elseif ($p.kind -eq 'overlay') {
    robocopy $from $to /E /IS /R:1 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host 'error: your edited files could not be written.'; exit 1 }
  } elseif ($p.kind -eq 'dll') {
    $dll = Split-Path $to -Leaf; dotnet build $from -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Write-Host "error: $dll did not build."; exit 1 }
    $new = Get-ChildItem -LiteralPath (Join-Path $from 'bin/Release') -Recurse -Filter $dll | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    Copy-Item -LiteralPath $new.FullName -Destination $to -Force
  } else {
    $tmp = "$to.new"; if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    $zip = [IO.Compression.ZipFile]::Open($tmp, 'Create')
    try { foreach ($f in [IO.Directory]::GetFiles($from, '*', 'AllDirectories')) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f, $f.Substring($from.Length + 1).Replace('\', '/'), 'Fastest') } } finally { $zip.Dispose() }
    Move-Item -LiteralPath $tmp -Destination $to -Force
  }
  Write-Host "built $($p.to)"
}
$exe = Join-Path $out $plan.main; Write-Host "Done: $exe"
if ($Run) { Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) }
exit 0
""";
}
