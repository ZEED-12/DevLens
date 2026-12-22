using System.Text.Json.Nodes;
using DevLens.AI;
using DevLens.Core;
using DevLens.Mcp;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Abstractions;

namespace DevLens.Tests;

public class McpTests
{
    readonly ITestOutputHelper _out;
    public McpTests(ITestOutputHelper o) => _out = o;
    static JsonObject A(string json) => JsonNode.Parse(json)!.AsObject();

    static async Task<(Env, McpTools, Project)> Setup()
    {
        var e = new Env(); var d = Path.Combine(e.Dir, "Proj"); Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "A.cs"), "class Calc\n{\n    public int Add(int a, int b)\n    {\n        return a + b;\n    }\n    const string apiKey = \"abcdef123456\";\n}\n");
        File.WriteAllText(Path.Combine(d, ".env.json"), "{\"password\":\"hunter2hunter2\"}");
        File.WriteAllText(Path.Combine(d, "secrets.json"), "{\"x\":\"zzzz-secret-zzzz\"}");
        var p = (await e.Imp.ImportFolderAsync(d)).Project!; await e.Idx.IndexAsync(p.Id);
        return (e, new McpTools(e.Dir + "\\mcpdata"), p);
    }
    // نفس قاعدة بيانات Env
    static McpTools Tools(Env e) { using (var db = e.Db.Create()) db.Database.ExecuteSqlRaw("PRAGMA wal_checkpoint(TRUNCATE)"); File.Copy(Path.Combine(e.Dir, "t.db"), Path.Combine(e.Dir, "devlens.db"), true); return new McpTools(e.Dir); }

    [Fact] public async Task Secrets_are_not_indexed_and_are_redacted()
    {
        var (e, _, p) = await Setup(); using var _e = e; var t = Tools(e);
        await using (var db = e.Db.Create()) Assert.Equal(new[] { "A.cs" }, await db.Files.Select(f => f.RelativePath).ToArrayAsync());
        var r = await t.CallAsync("devlens_read", A("""{"project":"Proj","path":"A.cs"}"""));
        Assert.Contains("return a + b", r); Assert.DoesNotContain("abcdef123456", r); Assert.Contains("[REDACTED]", r);
        Assert.DoesNotContain("sk-abc", Secrets.Redact("x = sk-abcdefghijklmnopqrstuvwx"));
    }
    [Fact] public async Task Read_outline_and_memory_work()
    {
        var (e, _, p) = await Setup(); using var _e = e; var t = Tools(e);
        Assert.Contains("Add(int a", await t.CallAsync("devlens_outline", A("""{"project":"Proj","path":"A.cs"}""")));
        var one = await t.CallAsync("devlens_read", A("""{"project":"Proj","path":"A.cs","symbol":"Add"}""")); Assert.Contains("return a + b", one); Assert.DoesNotContain("apiKey", one);
        await t.CallAsync("devlens_memory_save", A("""{"project":"Proj","topic":"math","text":"Add lives in A.cs"}"""));
        Assert.Contains("Add lives in A.cs", await t.CallAsync("devlens_memory_get", A("""{"project":"Proj"}""")));
        Assert.Equal("No changes.", await t.CallAsync("devlens_changes", A("""{"project":"Proj"}""")));
    }
    [Fact] public async Task Proposals_never_write_and_paths_cannot_escape()
    {
        var (e, _, p) = await Setup(); using var _e = e; var t = Tools(e); var file = Path.Combine(p.RootPath, "A.cs"); var before = File.ReadAllText(file);
        var r = await t.CallAsync("devlens_propose_edit", A("""{"project":"Proj","path":"A.cs","old_text":"a + b","new_text":"b + a"}"""));
        Assert.Contains("waiting", r); Assert.Equal(before, File.ReadAllText(file));
        // تعديل ثانٍ على نفس الملف يُبنى فوق الأول ولا يضيّعه
        Assert.Contains("Added to proposal", await t.CallAsync("devlens_propose_edit", A("""{"project":"Proj","path":"A.cs","old_text":"b + a","new_text":"b + a + 0"}"""))); Assert.Contains("exactly once", await t.CallAsync("devlens_propose_edit", A("""{"project":"Proj","path":"A.cs","old_text":"a + b","new_text":"x"}"""))); Assert.Equal(before, File.ReadAllText(file));
        foreach (var bad in new[] { "../x.cs", "C:/Windows/x.cs", "secrets.json", ".git/config.json", "x.exe" })
        {
            var args = new JsonObject { ["project"] = "Proj", ["path"] = bad, ["new_content"] = "x" };
            try { Assert.DoesNotContain("waiting", await t.CallAsync("devlens_propose_edit", args)); } catch (InvalidOperationException) { }
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => t.CallAsync("devlens_cache_put", A("""{"project":"c","files":[{"path":"../../evil.lua","content":"x"}]}""")));
        Assert.Contains("real project", await t.CallAsync("devlens_cache_put", A("""{"project":"Proj","files":[{"path":"a.lua","content":"x"}]}""")));
        Assert.Contains("network paths", await t.CallAsync("devlens_analyze_binary", A("""{"path":"\\\\host\\share\\a.exe"}""")));
    }
    [Fact] public async Task Cache_put_stores_external_code_for_later_queries()
    {
        var (e, _, _p) = await Setup(); using var _e = e; var t = Tools(e);
        Assert.Contains("Stored 1", await t.CallAsync("devlens_cache_put", A("""{"project":"game","files":[{"path":"srv/Door.luau","content":"local Door = {}\nfunction Door.open()\n  return true\nend\nreturn Door\n"}]}""")));
        Assert.Contains("Door.open", await t.CallAsync("devlens_outline", A("""{"project":"game","path":"srv/Door.luau"}""")));
    }
    [Theory]
    [InlineData("powershell", "-Command")] [InlineData("cmd", "/k")] [InlineData("python", "-")] [InlineData("claude", "--dangerously-skip-permissions")]
    public void Cli_plugins_cannot_run_shells_or_disable_safety(string cmd, string arg)
    {
        var d = Path.Combine(Path.GetTempPath(), "dl_cli_" + Guid.NewGuid().ToString("N")[..6]); Directory.CreateDirectory(d + "_s");
        File.WriteAllText(Path.Combine(d + "_s", "manifest.json"), $"{{\"id\":\"t.cli\",\"name\":\"T\",\"version\":\"1.0.0\",\"kind\":\"ai-provider\",\"permissions\":[\"exec:{cmd}\"],\"provider\":{{\"type\":\"cli\",\"command\":\"{cmd}\",\"args\":[\"{arg}\"]}}}}");
        System.IO.Compression.ZipFile.CreateFromDirectory(d + "_s", d + ".zplugin");
        Assert.NotEqual("", Zplugin.Inspect(d + ".zplugin").Error);
        Directory.Delete(d + "_s", true); File.Delete(d + ".zplugin");
    }

    [Fact] public async Task Repeated_reads_are_not_resent_and_changes_are()
    {
        var (e, _, p) = await Setup(); using var _e = e; var t = Tools(e); var q = """{"project":"Proj","path":"A.cs","symbol":"Add"}""";
        Assert.Contains("return a + b", await t.CallAsync("devlens_read", A(q))); Assert.Contains("already sent", await t.CallAsync("devlens_read", A(q))); Assert.Contains("return a + b", await t.CallAsync("devlens_read", A(q.Replace("}", ",\"fresh\":true}"))));
        File.WriteAllText(Path.Combine(p.RootPath, "A.cs"), "class Calc\n{\n    public int Add(int a, int b)\n    {\n        return b + a;\n    }\n}\n"); await t.CallAsync("devlens_changes", A("""{"project":"Proj"}""")); Assert.Contains("return b + a", await t.CallAsync("devlens_read", A(q)));
    }
    [Fact] public async Task Ai_can_suggest_but_not_build()
    {
        var (e, _, p) = await Setup(); using var _e = e; await using (var db = e.Db.Create()) { db.Builds.Add(new BuildSession { Name = "N", Status = "review", PartsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new DevLens.MergeEngine.BuildPart(p.Id, new() { "" }) }) }); await db.SaveChangesAsync(); } var t = Tools(e);
        Assert.Contains("1 change(s)", await t.CallAsync("devlens_build", A("""{"changes":[{"path":"B.cs","action":"add","note":"glue"},{"path":"../x.cs","action":"add","note":"bad"}],"questions":["وش اللون؟"]}""")));
        Assert.Contains("ai-add", await t.CallAsync("devlens_build", A("{}"))); Assert.False(File.Exists(Path.Combine(p.RootPath, "B.cs")));
    }

    static string Src() { var s = AppContext.BaseDirectory; while (!File.Exists(Path.Combine(s, "DevLens.sln"))) s = Path.GetDirectoryName(s)!; return Path.Combine(s, "src"); }
    /// <summary>سؤال ← الدالة التي يجب أن تظهر في الجواب. يقيس التوفير والجودة معاً.</summary>
    static readonly (string Q, string Must)[] Bench =
    {
        ("how does zip import prevent path traversal", "ExtractSafe("), ("how is a plugin signature verified", "VerifyData"), ("how does merge rollback work", "RollbackAsync("), ("where are API keys stored and encrypted", "ProtectedData"), ("how are secrets hidden from output", "string Redact("),
        ("clone a github repository", "CloneGitHubAsync("), ("find circular dependencies between modules", "Cycles"), ("switch interface language to arabic", "void Toggle("), ("compute entropy of a section", "double Entropy("), ("apply an approved edit with a backup", "manifest.json"),
        ("which questions are asked before building a new project", "List<BuildQuestion> Questions("), ("read imported functions of an executable", "ReadImports("), ("rename namespaces when types clash", "IsolateNamespaces("), ("split camel case names for search", "string Split("), ("detect the license of a project", "string DetectLicense("),
    };
    /// <summary>أسئلة كُتبت قبل رؤية نتائجها ولا يُضبط الترتيب عليها: تكشف إن كان التحسين حقيقياً.</summary>
    static readonly (string Q, string Must)[] HeldOut =
    {
        ("lay out tree nodes on the canvas", "Layout("), ("copy license files of merged projects", "THIRD_PARTY"), ("extract files from an electron app archive", "ExtractAsar("), ("parse cargo.toml dependencies", "Cargo.toml"), ("take screenshots of every page", "RunShots("),
        ("check plugin permissions before running", "ermission"), ("who calls a native function", "Callers("), ("estimate number of tokens in text", "class TokenEstimator"), ("limit size of saved memory notes", "2000"), ("run dotnet build to validate the merge", "\"build\""), ("add prefix to python imports", "import"), ("send request to the AI provider", "HttpClient"),
    };
    [Fact] public async Task Measure_token_savings()
    {
        using var e = new Env(); var p = (await e.Imp.ImportFolderAsync(Src())).Project!; await e.Idx.IndexAsync(p.Id); var t = Tools(e); await using var db = e.Db.Create(); long T(string s) => TokenEstimator.Estimate(s); long F(string rel) => T(File.ReadAllText(Path.Combine(p.RootPath, rel)));
        var files = db.Files.Where(f => f.RelativePath.EndsWith(".cs") && f.LineCount > 60).Select(f => f.RelativePath).ToList(); long full = 0, outl = 0, one = 0;
        foreach (var f in files) { full += F(f); outl += T(await t.CallAsync("devlens_outline", new JsonObject { ["project"] = p.Name, ["path"] = f })); var ms = db.Symbols.Where(s => s.FilePath == f && s.Kind == SymbolKind.Method).OrderBy(s => s.Id).Select(s => s.Name).ToList(); if (ms.Count > 0) one += T(await t.CallAsync("devlens_read", new JsonObject { ["project"] = p.Name, ["path"] = f, ["symbol"] = ms[ms.Count / 2], ["fresh"] = true })); }
        long ctx = 0, ctxFull = 0, se = 0, seFull = 0; int hit = 0, near = 0; var worst = 100L;
        // «دلّه على المكان»: الكود المطلوب داخل نطاق مذكور في الجواب ولو لم يُعرض نصه (يكفيه read واحد صغير)
        var src = Directory.GetFiles(p.RootPath, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("\\obj\\") && !f.Contains("\\bin\\")).ToDictionary(f => Path.GetRelativePath(p.RootPath, f).Replace('\\', '/'), File.ReadAllLines);
        bool Located(string r, string must) => r.Contains(must) || System.Text.RegularExpressions.Regex.Matches(r, @"([\w./]+\.cs):(\d+)-(\d+)").Any(m => src.TryGetValue(m.Groups[1].Value, out var l) && l.Skip(int.Parse(m.Groups[2].Value) - 1).Take(int.Parse(m.Groups[3].Value) - int.Parse(m.Groups[2].Value) + 1).Any(x => x.Contains(must)));
        foreach (var (q, must) in Bench)
        {
            var r = await new McpTools(e.Dir).CallAsync("devlens_context", new JsonObject { ["query"] = q, ["project"] = p.Name }); long fl = System.Text.RegularExpressions.Regex.Matches(r, @"^(\S+\.\w+):\d+-\d+", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value).Distinct().Sum(F); ctx += T(r); ctxFull += fl; bool ok = r.Contains(must); if (ok) hit++; if (Located(r, must)) near++; worst = Math.Min(worst, 100 - T(r) * 100 / Math.Max(1, fl)); _out.WriteLine($"{(ok ? "OK  " : "MISS")} {T(r),5} / {fl,6}  {q}"); if (!ok) _out.WriteLine("   GOT " + string.Join(" | ", System.Text.RegularExpressions.Regex.Matches(r, @"^(Also.*|\S+\.\w+:\d+-\d+)", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Value)));
            var sr = await t.CallAsync("devlens_search", new JsonObject { ["query"] = q, ["project"] = p.Name }); se += T(sr); seFull += System.Text.RegularExpressions.Regex.Matches(sr, @"^(\S+\.\w+):\d+", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value).Distinct().Sum(F);
        }
        int hit2 = 0, near2 = 0; long c2 = 0, f2 = 0; foreach (var (q, must) in HeldOut) { var r = await new McpTools(e.Dir).CallAsync("devlens_context", new JsonObject { ["query"] = q, ["project"] = p.Name }); bool ok = r.Contains(must); if (ok) hit2++; if (Located(r, must)) near2++; long fl = System.Text.RegularExpressions.Regex.Matches(r, @"^(\S+\.\w+):\d+-\d+", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value).Distinct().Sum(F); c2 += T(r); f2 += fl; _out.WriteLine($"{(ok ? "OK  " : "MISS")} {T(r),5} / {fl,6}  [held-out] {q}"); }
        _out.WriteLine($"HELDOUT found {hit2}/{HeldOut.Length} located {near2} context -{100 - c2 * 100 / Math.Max(1, f2)}%");
        long S(long a, long b) => 100 - a * 100 / Math.Max(1, b); var schema = T(t.List().ToJsonString() + McpTools.Instructions);
        _out.WriteLine($"RESULT files={files.Count} full={full} outline -{S(outl, full)}% one-method -{S(one, full)}% outline+method -{S(outl + one, full)}% context -{S(ctx, ctxFull)}% (worst -{worst}%) search -{S(se, seFull)}% found {hit}/{Bench.Length} located {near} schema={schema}");
        Assert.True(hit + hit2 >= 21 && near + near2 >= 25, $"quality dropped: shown {hit + hit2}, located {near + near2} of 27"); Assert.True(S(outl, full) > 80);
    }

    /// <summary>مشروع مفتوح المصدر حقيقي وكبير (اختياري: DEVLENS_BIG=مسار). للقراءة فقط.</summary>
    [Fact] public async Task Big_project_speed()
    {
        var root = Environment.GetEnvironmentVariable("DEVLENS_BIG"); if (root == null || !Directory.Exists(root)) return; using var e = new Env(); var sw = System.Diagnostics.Stopwatch.StartNew(); var p = (await e.Imp.ImportFolderAsync(root)).Project!; var run = await e.Idx.IndexAsync(p.Id); var t1 = sw.Elapsed; sw.Restart(); await e.Idx.IndexAsync(p.Id); var t2 = sw.Elapsed; var t = Tools(e);
        async Task<(string R, long Ms)> C(string n, JsonObject a) { a["project"] = p.Name; sw.Restart(); var r = await t.CallAsync(n, a); return (r, sw.ElapsedMilliseconds); }
        await C("devlens_projects", new()); var c = await C("devlens_context", new() { ["query"] = "export mesh to gltf file" }); var se = await C("devlens_search", new() { ["query"] = "register keymap" }); var o = await C("devlens_projects", new()); sw.Restart(); var plan = await new DevLens.MergeEngine.Composer(e.Db).PlanAsync(new[] { new DevLens.MergeEngine.BuildPart(p.Id, new() { "" }) }, new()); var pl = sw.ElapsedMilliseconds;
        await using var db = e.Db.Create(); _out.WriteLine($"SPEED files={db.Files.Count()} symbols={run.SymbolsFound} lines={db.Files.Sum(f => (long)f.LineCount)} index={t1.TotalSeconds:F1}s again={t2.TotalSeconds:F1}s context={c.Ms}ms/{TokenEstimator.Estimate(c.R)}tok search={se.Ms}ms plan={pl}ms db={new FileInfo(Path.Combine(e.Dir, "t.db")).Length >> 20}MB\n{o.R}\n{c.R[..Math.Min(900, c.R.Length)]}");
    }
}
