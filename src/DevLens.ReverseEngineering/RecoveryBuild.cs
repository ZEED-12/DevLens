using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DevLens.ReverseEngineering;

/// <summary>
/// يبني البرنامج المسترجع. الجزء الذي لا ينبني من كوده يُستبدل بملفه الأصلي حتى يعمل الباقي، ويُذكر ذلك صراحة.
/// </summary>
public static class RecoveryBuild
{
    public sealed record Result(bool Ok, string Output, List<string> KeptOriginal, List<string> Errors);

    public static async Task<Result> RunAsync(string dir, IProgress<string>? log = null, CancellationToken ct = default)
    {
        var sln = Directory.GetFiles(dir, "*.sln").FirstOrDefault(); bool pack = File.Exists(Path.Combine(dir, "build.ps1")) && File.Exists(Path.Combine(dir, "devlens.build.json")); if (sln == null && pack) return await Pack(dir, new(), log, ct);
        if (sln == null) return new(false, "", new(), new() { "There is no buildable project here." });
        var name = Path.GetFileNameWithoutExtension(sln); var store = Directory.Exists(Path.Combine(dir, "unpacked")) ? "unpacked" : "original"; var kept = new List<string>(); var errors = new List<string>();
        for (int round = 1; round <= 6; round++)
        {
            log?.Report($"build {round}"); var (code, text) = await Dotnet($"build \"{sln}\" -c Release --nologo -v q", dir, ct);
            if (code == 0) return pack ? await Pack(dir, kept, log, ct) : new(true, Output(dir, name), kept, new());
            errors = text.Split('\n').Where(l => Regex.IsMatch(l, @"\berror( [A-Z]+\d+)?\s*:", RegexOptions.IgnoreCase)).Select(l => l.Trim()).Distinct().ToList();
            if (round < 6 && Repair(errors)) continue;
            var bad = errors.Select(e => Regex.Match(e, @"\[[^\]]*[\\/]([^\\/\]]+)\.csproj(::[^\]]*)?\]\s*$").Groups[1].Value).Where(n => n != "" && !n.Equals(name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Where(n => File.Exists(Path.Combine(dir, store, n + ".dll"))).ToList();
            if (bad.Count == 0) break; foreach (var b in bad) { log?.Report($"{b}: " + errors.First(e => e.Contains($"{b}.csproj"))); Keep(dir, sln, store, b); kept.Add(b); }
        }
        return new(false, "", kept, errors.Select(e => e.Replace(dir + "\\", "")).Take(60).ToList());
    }
    /// <summary>يضع الكود المعدّل داخل نسخة جديدة من البرنامج (build.ps1 الذي كتبه DevLens).</summary>
    static async Task<Result> Pack(string dir, List<string> kept, IProgress<string>? log, CancellationToken ct)
    {
        log?.Report("pack"); var (c, t) = await Execute("powershell", $"-NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(dir, "build.ps1")}\"", dir, ct); var o = Regex.Match(t, @"^Done: (.+?)\r?$", RegexOptions.Multiline).Groups[1].Value; return c == 0 && File.Exists(o) ? new(true, Path.GetFullPath(o), kept, new()) : new(false, "", kept, t.Split('\n').Select(l => l.Trim()).Where(l => l != "").TakeLast(20).ToList());
    }
    /// <summary>أخطاء معروفة في الكود المسترجع لها إصلاح واحد لا يغيّر السلوك. ترجع true إذا تغيّر شيء.</summary>
    static bool Repair(List<string> errors)
    {
        bool any = false; foreach (var e in errors.Select(e => Regex.Match(e, @"^(.+?\.cs)\((\d+),\d+\): error (CS\d+): (.*?)\s*\[(.+?\.csproj)[^\]]*\]$")).Where(m => m.Success))
        {
            string file = e.Groups[1].Value, code = e.Groups[3].Value, msg = e.Groups[4].Value; if (!File.Exists(file)) continue; if (code is "CS0272" or "CS8852")
            {
                // خاصية يضبطها كود مولّد في نفس البرنامج: نفتحها داخل البرنامج فقط
                var q = Regex.Match(msg, @"'([\w.<>]+)\.(\w+)'"); if (!q.Success) continue; var cls = q.Groups[1].Value.Split('.').Last(); foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(e.Groups[5].Value)!, cls + ".cs", SearchOption.AllDirectories)) { var t = File.ReadAllText(f); var n = Regex.Replace(t, @"(\s" + q.Groups[2].Value + @"\s*\{(?:\s*get(?:;|\s*\{[^{}]*(?:\{[^{}]*\}[^{}]*)*\}))?\s*)(private set|protected set|init)\b", m => m.Groups[1].Value + (m.Groups[2].Value == "init" ? "set" : "internal set")); if (n != t) { File.WriteAllText(f, n); any = true; } }
                continue;
            }
            var l = File.ReadAllLines(file); int i = int.Parse(e.Groups[2].Value) - 1; if (i >= l.Length) continue; var old = l[i];
            if (code == "CS8121") l[i] = Regex.Replace(old, @"\((\w+) is ", "((object)$1 is "); else if (code == "CS0445") l[i] = Regex.Replace(old, @"^(\s*)\(\(([\w.]+)\)(\w+)\)\.", "$1System.Runtime.CompilerServices.Unsafe.Unbox<$2>($3)."); else if (code == "CS0103" && Regex.Match(old, @"^\s*_(\w+) = (\w+);$") is { Success: true } s && s.Groups[1].Value == s.Groups[2].Value && l.Skip(Math.Max(0, i - 2)).Take(2).Any(x => x.Trim() == "set")) l[i] = old.Replace("= " + s.Groups[2].Value, "= value");
            if (l[i] != old) { File.WriteAllLines(file, l); any = true; }
        }
        return any;
    }
    static string Output(string dir, string name) { var bin = Path.Combine(dir, name, "bin", "Release"); return Directory.Exists(bin) ? Directory.EnumerateFiles(bin, name + ".*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".exe" or ".dll").OrderBy(f => Path.GetExtension(f) == ".exe" ? 0 : 1).FirstOrDefault() ?? "" : ""; }

    /// <summary>كل من يعتمد على هذا الجزء يستخدم ملفه الأصلي، ومعه الأجزاء التي يحتاجها.</summary>
    static void Keep(string dir, string sln, string store, string part)
    {
        static MatchCollection Refs(string t) => Regex.Matches(t, "[ \\t]*<ProjectReference Include=\"[^\"]*\"\\s*/>\\r?\\n"); var needs = Refs(File.ReadAllText(Path.Combine(dir, part, part + ".csproj"))).Select(m => m.Value).ToList();
        foreach (var f in Directory.GetDirectories(dir).Select(d => Path.Combine(d, Path.GetFileName(d) + ".csproj")).Where(File.Exists))
        {
            var t = File.ReadAllText(f); var line = Refs(t).Select(m => m.Value).FirstOrDefault(l => l.Contains($"\\{part}.csproj\"", StringComparison.OrdinalIgnoreCase)); if (line == null) continue; var self = $"\\{Path.GetFileName(f)}\"";
            File.WriteAllText(f, t.Replace(line, $"    <Reference Include=\"{part}\"><HintPath>..\\{store}\\{part}.dll</HintPath></Reference>\n" + string.Concat(needs.Where(n => !t.Contains(n.Trim()) && !n.Contains(self, StringComparison.OrdinalIgnoreCase)))));
        }
        var s = File.ReadAllText(sln); var id = Regex.Match(s, "= \"" + Regex.Escape(part) + "\", \"[^\"]*\", \"(\\{[^}]*\\})\"\\r?\\nEndProject\\r?\\n"); if (!id.Success) return; s = Regex.Replace(s, "Project\\(\"[^\"]*\"\\) " + Regex.Escape(id.Value), ""); File.WriteAllText(sln, string.Join("\n", s.Split('\n').Where(l => !l.Contains(id.Groups[1].Value))));
    }
    static Task<(int, string)> Dotnet(string args, string cwd, CancellationToken ct) => Execute("dotnet", args, cwd, ct);
    static async Task<(int, string)> Execute(string exe, string args, string cwd, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en"; psi.Environment["MSBUILDDISABLENODEREUSE"] = "1"; Process p; try { p = Process.Start(psi)!; } catch (System.ComponentModel.Win32Exception) { return (-1, "error: the .NET SDK is not installed."); }
        using (p) { using var lim = CancellationTokenSource.CreateLinkedTokenSource(ct); lim.CancelAfter(TimeSpan.FromMinutes(8)); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); try { await p.WaitForExitAsync(lim.Token); } catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } ct.ThrowIfCancellationRequested(); return (-1, "error: the build took longer than 8 minutes."); } return (p.ExitCode, await o + "\n" + await e); }
    }
}
