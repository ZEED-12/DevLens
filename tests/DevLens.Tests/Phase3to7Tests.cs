using System.IO.Compression;
using System.Security.Cryptography;
using DevLens.AI;
using DevLens.Core;
using DevLens.MergeEngine;
using DevLens.ProjectGraph;
using DevLens.ReverseEngineering;
using Xunit;

namespace DevLens.Tests;

public class GraphTests
{
    static async Task<(Env, Project, Project)> TwoProjects()
    {
        var e = new Env();
        var a = Path.Combine(e.Dir, "A"); var b = Path.Combine(e.Dir, "B");
        Directory.CreateDirectory(Path.Combine(a, "auth")); Directory.CreateDirectory(Path.Combine(b, "users"));
        File.WriteAllText(Path.Combine(a, "auth", "Store.cs"), "namespace A.Auth;\npublic class UserStore { public int X; public string Name { get; set; } }\n// padding padding padding padding padding padding padding padding padding padding padding padding\n");
        File.WriteAllText(Path.Combine(a, "A.csproj"), "<Project><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.1\"/></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(b, "users", "Store.cs"), "namespace B.Users;\npublic class UserStore { public int X; public string Name { get; set; } }\n// padding padding padding padding padding padding padding padding padding padding padding padding\n");
        File.WriteAllText(Path.Combine(b, "B.csproj"), "<Project><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"12.0.3\"/></ItemGroup></Project>");
        var pa = (await e.Imp.ImportFolderAsync(a)).Project!; var pb = (await e.Imp.ImportFolderAsync(b)).Project!;
        await e.Idx.IndexAsync(pa.Id); await e.Idx.IndexAsync(pb.Id); return (e, pa, pb);
    }

    [Fact] public async Task Tree_loads_lazily_and_lays_out()
    {
        var (e, pa, _) = await TwoProjects(); using var _ = e;
        var m = new TreeModel(e.Db); var root = await m.AddProjectAsync(pa); Assert.False(root.Loaded);
        await m.LoadAsync(root); root.Expanded = true;
        Assert.Contains(root.Children, c => c.Label == "auth" && c.Kind == NodeKind.Folder);
        Assert.Contains(root.Children, c => c.Kind == NodeKind.Packages);
        var auth = root.Children.First(c => c.Label == "auth"); await m.LoadAsync(auth); auth.Expanded = true;
        var file = auth.Children.Single(); await m.LoadAsync(file); file.Expanded = true;
        Assert.Contains(file.Children, c => c.Label == "UserStore" && c.Kind == NodeKind.Type);
        var (w, h) = m.Layout(); Assert.True(w > 0 && h > 0);
        Assert.True(m.Visible().Count() >= 4);
    }
    [Fact] public async Task Relation_analysis_finds_conflicts_and_duplicates()
    {
        var (e, pa, pb) = await TwoProjects(); using var _ = e;
        var r = await RelationAnalyzer.AnalyzeAsync(e.Db, pa.Id, "", pb.Id, "");
        Assert.Contains(r.VersionConflicts, c => c.Contains("Newtonsoft.Json")); Assert.Contains("UserStore", r.SameNamedSymbols);
        Assert.Equal(ConnectionType.Conflict, r.Suggested);
    }
    [Fact] public async Task Connections_persist_undo_and_notes()
    {
        var (e, pa, pb) = await TwoProjects(); using var _ = e; var svc = new ConnectionService(e.Db);
        var c = await svc.AddAsync(new Connection { SourceProjectId = pa.Id, TargetProjectId = pb.Id, Type = ConnectionType.Integration, Reason = "x" });
        Assert.Single(await svc.ListAsync()); await svc.UndoAsync(); Assert.Empty(await svc.ListAsync());
        await svc.SetMetaAsync(pa.Id, "auth", "L", "note", true); var m = await svc.GetMetaAsync(pa.Id, "auth"); Assert.True(m!.Bookmarked); Assert.Equal("note", m.Note);
    }
}

public class MergeTests
{
    [Fact] public void Diff_detects_changes() { var d = DiffEngine.Diff("a\nb\nc", "a\nx\nc"); Assert.Contains(d, l => l.Op == '-' && l.Text == "b"); Assert.Contains(d, l => l.Op == '+' && l.Text == "x"); Assert.Equal((1, 1), DiffEngine.Stats("a\nb\nc", "a\nx\nc")); }

    static async Task<(Env, Project, Project)> Setup()
    {
        var e = new Env(); var a = Path.Combine(e.Dir, "A"); var b = Path.Combine(e.Dir, "B");
        Directory.CreateDirectory(Path.Combine(a, "auth")); Directory.CreateDirectory(b);
        File.WriteAllText(Path.Combine(a, "auth", "Login.cs"), "using A.Common;\nnamespace A.Auth;\npublic class Login { public bool Ok() => Helper.Yes(); }\n");
        File.WriteAllText(Path.Combine(a, "Helper.cs"), "namespace A.Common;\npublic static class Helper { public static bool Yes() => true; }\n");
        File.WriteAllText(Path.Combine(b, "Main.cs"), "namespace B;\npublic class Main2 { }\n");
        File.WriteAllText(Path.Combine(b, "B.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"/>");
        var pa = (await e.Imp.ImportFolderAsync(a)).Project!; var pb = (await e.Imp.ImportFolderAsync(b)).Project!;
        await e.Idx.IndexAsync(pa.Id); await e.Idx.IndexAsync(pb.Id); return (e, pa, pb);
    }
    [Fact] public async Task Plan_includes_dependency_closure_and_apply_is_isolated_with_rollback()
    {
        var (e, pa, pb) = await Setup(); using var _ = e;
        var plan = await new MergePlanner(e.Db).PlanAsync(pa.Id, new[] { "auth" }, pb.Id, "Imported");
        Assert.True(plan.Feasible); Assert.Contains(plan.Ops, o => o.SrcRel == "Helper.cs" && o.Why.StartsWith("dependency"));
        var ex = new MergeExecutor(e.Db, e.Dir); var res = await ex.ApplyAsync(plan, false);
        Assert.True(File.Exists(Path.Combine(res.WorkDir, "Imported", "auth", "Login.cs")));
        Assert.False(File.Exists(Path.Combine(pb.RootPath, "Imported", "auth", "Login.cs"))); // الأصل لم يُمس
        Assert.True((await MergeExecutor.ValidateAsync(res.WorkDir)).Messages.Any(m => m.Contains("C#")));
        await ex.RollbackAsync(res.OperationId); Assert.False(Directory.Exists(res.WorkDir));
    }
    [Fact] public async Task Plan_blocks_incompatible_languages_and_same_project()
    {
        var (e, pa, pb) = await Setup(); using var _ = e;
        var py = Path.Combine(e.Dir, "P"); Directory.CreateDirectory(py); File.WriteAllText(Path.Combine(py, "m.py"), "def f():\n    pass\n"); var pp = (await e.Imp.ImportFolderAsync(py)).Project!; await e.Idx.IndexAsync(pp.Id);
        var plan = await new MergePlanner(e.Db).PlanAsync(pp.Id, new[] { "" }, pb.Id, "x"); Assert.False(plan.Feasible); Assert.Contains("languages", plan.Blocker, StringComparison.OrdinalIgnoreCase);
        Assert.False((await new MergePlanner(e.Db).PlanAsync(pa.Id, new[] { "" }, pa.Id, "x")).Feasible);
    }
    [Fact] public async Task Modification_backup_apply_rollback_and_path_escape()
    {
        var (e, _, pb) = await Setup(); using var _ = e; var svc = new ModificationService(e.Db, e.Dir);
        var orig = File.ReadAllText(Path.Combine(pb.RootPath, "Main.cs"));
        var prev = svc.Preview(pb, new[] { new EditProposal("Main.cs", "changed"), new EditProposal("New.cs", "n") }); Assert.Contains(prev, p => p.IsNew); Assert.Equal(orig, File.ReadAllText(Path.Combine(pb.RootPath, "Main.cs")));
        var op = await svc.ApplyAsync(pb, new[] { new EditProposal("Main.cs", "changed"), new EditProposal("New.cs", "n") }, "t");
        Assert.Equal("changed", File.ReadAllText(Path.Combine(pb.RootPath, "Main.cs"))); await svc.RollbackAsync(op);
        Assert.Equal(orig, File.ReadAllText(Path.Combine(pb.RootPath, "Main.cs"))); Assert.False(File.Exists(Path.Combine(pb.RootPath, "New.cs")));
        Assert.Throws<InvalidOperationException>(() => svc.Preview(pb, new[] { new EditProposal("..\\evil.txt", "x") }));
    }
}

public class ReTests
{
    [Fact] public void Analyzes_dotnet_assembly()
    {
        var r = PeAnalyzer.Analyze(typeof(DevLens.Core.Project).Assembly.Location);
        Assert.Null(r.Error); Assert.StartsWith("PE", r.Format); Assert.NotEmpty(r.Sections); Assert.Contains(r.DotNet, d => d.Contains("DevLens.Core")); Assert.Contains(r.Findings, f => f.Level == "Unknown");
    }
    [Fact] public void Analyzes_native_exe_imports() { var r = PeAnalyzer.Analyze(Path.Combine(Environment.SystemDirectory, "notepad.exe")); Assert.Null(r.Error); Assert.NotEmpty(r.Imports); }
    [Fact] public void Rejects_garbage_and_truncated()
    {
        var f = Path.GetTempFileName(); File.WriteAllText(f, "hello"); Assert.NotNull(PeAnalyzer.Analyze(f).Error);
        File.WriteAllBytes(f, new byte[] { (byte)'M', (byte)'Z', 1, 2, 3 }); Assert.NotNull(PeAnalyzer.Analyze(f).Error); File.Delete(f);
    }
}

public class PluginTests
{
    static string MakePlugin(string dir, string id, string url = "http://localhost:11434", string perm = "network:localhost", bool sign = true, RSA? key = null)
    {
        var src = Path.Combine(dir, id + "_src"); Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "manifest.json"), $"{{\"id\":\"{id}\",\"name\":\"T\",\"version\":\"1.0.0\",\"kind\":\"ai-provider\",\"permissions\":[\"{perm}\"],\"provider\":{{\"type\":\"ollama\",\"baseUrl\":\"{url}\",\"defaultModel\":\"m\"}}}}");
        var o = Path.Combine(dir, id + ".zplugin");
        if (sign) Zplugin.Pack(src, o, "tester", key ?? RSA.Create(2048)); else ZipFile.CreateFromDirectory(src, o); return o;
    }
    [Fact] public async Task Install_verify_toggle_uninstall()
    {
        using var e = new Env(); var pm = new PluginManager(e.Db, e.Dir); var f = MakePlugin(e.Dir, "t.ok");
        var pkg = pm.Inspect(f); Assert.Equal("", pkg.Error); Assert.Equal("signed-untrusted", pkg.SignatureStatus);
        pm.Trust(pkg.Fingerprint); Assert.Equal("signed-trusted", pm.Inspect(f).SignatureStatus);
        var rec = await pm.InstallAsync(f, false); Assert.Single(await pm.ListAsync()); Assert.True(Directory.Exists(rec.InstallPath));
        await pm.SetEnabledAsync(rec.Id, false); Assert.False((await pm.ListAsync())[0].Enabled);
        await pm.UninstallAsync(rec.Id); Assert.Empty(await pm.ListAsync()); Assert.False(Directory.Exists(rec.InstallPath));
    }
    [Fact] public async Task Tampered_unsigned_and_bad_plugins_are_rejected()
    {
        using var e = new Env(); var pm = new PluginManager(e.Db, e.Dir); var f = MakePlugin(e.Dir, "t.tamper");
        using (var z = ZipFile.Open(f, ZipArchiveMode.Update)) { z.GetEntry("manifest.json")!.Delete(); var en = z.CreateEntry("manifest.json"); using var w = new StreamWriter(en.Open()); w.Write("{\"id\":\"t.tamper\",\"name\":\"T\",\"version\":\"1.0.0\",\"kind\":\"ai-provider\",\"permissions\":[\"network:localhost\"],\"provider\":{\"type\":\"ollama\",\"baseUrl\":\"http://localhost:1\",\"defaultModel\":\"evil\"}}"); }
        Assert.Contains("signature", pm.Inspect(f).Error, StringComparison.OrdinalIgnoreCase);
        var un = MakePlugin(e.Dir, "t.unsigned", sign: false); await Assert.ThrowsAsync<InvalidOperationException>(() => pm.InstallAsync(un, false)); Assert.NotNull(await pm.InstallAsync(un, true));
        Assert.NotEqual("", pm.Inspect(MakePlugin(e.Dir, "t.remote", url: "http://evil.com")).Error);
        Assert.NotEqual("", pm.Inspect(MakePlugin(e.Dir, "t.noperm", perm: "network:other")).Error);
        var bad = Path.Combine(e.Dir, "bad.zplugin"); File.WriteAllText(bad, "nope"); Assert.NotEqual("", pm.Inspect(bad).Error);
    }
    [Fact] public async Task Ai_requires_consent_and_file_blocks_parse()
    {
        using var e = new Env(); var hub = new AiHub(new PluginManager(e.Db, e.Dir), e.Db, e.Dir);
        await Assert.ThrowsAsync<InvalidOperationException>(() => hub.AskAsync(new OllamaProvider("x", "http://localhost:1", "m"), "q", "ctx", false, CancellationToken.None));
        var b = AiHub.ParseFileBlocks("text\n<<<FILE src/a.cs>>>\nclass A {}\n<<<END>>>\nmore"); Assert.Single(b); Assert.Equal("src/a.cs", b[0].Path); Assert.Equal("class A {}", b[0].Content);
    }
    [Fact] public void Api_keys_are_encrypted_at_rest()
    {
        var d = Path.Combine(Path.GetTempPath(), "dl_k_" + Guid.NewGuid().ToString("N")[..6]); KeyStore.Save(d, "p", "sk-secret");
        Assert.DoesNotContain("sk-secret", File.ReadAllText(Path.Combine(d, "keys", "p.bin"))); Assert.Equal("sk-secret", KeyStore.Load(d, "p")); Directory.Delete(d, true);
    }
}
