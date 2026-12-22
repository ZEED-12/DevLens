using System.IO.Compression;
using DevLens.CodeIntelligence;
using DevLens.Core;
using DevLens.Database;
using DevLens.Infrastructure;
using Xunit;

namespace DevLens.Tests;

public sealed class Env : IDisposable
{
    public string Dir = Path.Combine(Path.GetTempPath(), "devlens_t_" + Guid.NewGuid().ToString("N")[..8]);
    public IDbFactory Db; public ProjectImporter Imp; public Indexer Idx; public SearchService Search; public ContextBuilder Ctx;
    public Env()
    {
        Directory.CreateDirectory(Dir);
        Db = new DbFactory(Path.Combine(Dir, "t.db"));
        Imp = new ProjectImporter(Db, Path.Combine(Dir, "ws"));
        Idx = new Indexer(Db); Search = new SearchService(Db); Ctx = new ContextBuilder(Search);
    }
    public string Sample()
    {
        var s = Path.Combine(Dir, "sample"); Directory.CreateDirectory(Path.Combine(s, "src"));
        File.WriteAllText(Path.Combine(s, "src", "Auth.cs"), "using System;\nnamespace App;\npublic class AuthService {\n  public bool Login(string user, string pass) { return user == pass; }\n  public string Token { get; set; }\n}\n");
        File.WriteAllText(Path.Combine(s, "src", "Program.cs"), "class Program { static void Main(string[] a) { new App.AuthService().Login(\"a\",\"b\"); } }\n");
        File.WriteAllText(Path.Combine(s, "tool.py"), "import os\nfrom flask import Flask\nclass Payment:\n    pass\ndef charge_card(x):\n    return x\nif __name__ == '__main__':\n    charge_card(1)\n");
        File.WriteAllText(Path.Combine(s, "ui.js"), "import React from 'react';\nconst render = (a) => a;\nfunction boot() {}\n");
        File.WriteAllText(Path.Combine(s, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><UseWPF>true</UseWPF></PropertyGroup><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.1\"/></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(s, "package.json"), "{\"dependencies\":{\"react\":\"18.0.0\"}}");
        return s;
    }
    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
}

public class ImportTests
{
    [Fact] public async Task Folder_import_ok_and_duplicate_rejected()
    {
        using var e = new Env(); var s = e.Sample();
        var r = await e.Imp.ImportFolderAsync(s);
        Assert.True(r.Ok); Assert.Equal("sample", r.Project!.Name);
        var again = await e.Imp.ImportFolderAsync(s);
        Assert.False(again.Ok); Assert.Contains("already", again.Error);
    }
    [Fact] public async Task Missing_and_empty_folder_fail()
    {
        using var e = new Env();
        Assert.False((await e.Imp.ImportFolderAsync(Path.Combine(e.Dir, "nope"))).Ok);
        var empty = Path.Combine(e.Dir, "empty"); Directory.CreateDirectory(empty);
        Assert.False((await e.Imp.ImportFolderAsync(empty)).Ok);
    }
    [Fact] public async Task Folder_without_source_warns()
    {
        using var e = new Env(); var d = Path.Combine(e.Dir, "docs"); Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "a.txt"), "x");
        var r = await e.Imp.ImportFolderAsync(d);
        Assert.Contains(r.Warnings, w => w.Code == "NO_SOURCE");
    }
    [Fact] public async Task Zip_import_ok()
    {
        using var e = new Env(); var z = Path.Combine(e.Dir, "p.zip");
        ZipFile.CreateFromDirectory(e.Sample(), z);
        var r = await e.Imp.ImportZipAsync(z);
        Assert.True(r.Ok); Assert.True(Directory.Exists(r.Project!.RootPath));
    }
    [Fact] public async Task Zip_slip_is_blocked()
    {
        using var e = new Env(); var z = Path.Combine(e.Dir, "evil.zip");
        using (var fs = File.Create(z)) using (var a = new ZipArchive(fs, ZipArchiveMode.Create))
        { var en = a.CreateEntry("../../evil.txt"); using var w = new StreamWriter(en.Open()); w.Write("x"); }
        var r = await e.Imp.ImportZipAsync(z);
        Assert.False(r.Ok); Assert.Contains("Path Traversal", r.Error);
        Assert.False(File.Exists(Path.Combine(e.Dir, "evil.txt")));
    }
    [Fact] public async Task Corrupted_zip_fails_cleanly()
    {
        using var e = new Env(); var z = Path.Combine(e.Dir, "bad.zip");
        File.WriteAllText(z, "not a zip");
        var r = await e.Imp.ImportZipAsync(z);
        Assert.False(r.Ok); Assert.NotNull(r.Error);
    }
    [Fact] public async Task GitHub_rejects_bad_urls()
    {
        using var e = new Env();
        Assert.False((await e.Imp.CloneGitHubAsync("http://evil.com/x/y")).Ok);
        Assert.False((await e.Imp.CloneGitHubAsync("https://github.com/a/b; calc")).Ok);
    }
}

public class IndexTests
{
    static async Task<(Env, Project)> Setup()
    {
        var e = new Env(); var r = await e.Imp.ImportFolderAsync(e.Sample());
        await e.Idx.IndexAsync(r.Project!.Id); return (e, r.Project);
    }
    [Fact] public async Task Extracts_symbols_with_parser_for_csharp()
    {
        var (e, p) = await Setup(); using var _ = e;
        await using var db = e.Db.Create();
        var syms = db.Symbols.Where(s => s.ProjectId == p.Id).ToList();
        Assert.Contains(syms, s => s.Name == "AuthService" && s.Kind == SymbolKind.Class && s.Origin == "parser");
        Assert.Contains(syms, s => s.Name == "Login" && s.Kind == SymbolKind.Method && s.Container == "AuthService");
        Assert.Contains(syms, s => s.Name == "Payment" && s.Origin == "heuristic");
        Assert.Contains(syms, s => s.Name == "charge_card");
        Assert.Contains(syms, s => s.Name == "boot");
    }
    [Fact] public async Task Detects_dependencies_frameworks_entrypoints()
    {
        var (e, p) = await Setup(); using var _ = e;
        await using var db = e.Db.Create();
        var deps = db.Dependencies.Where(d => d.ProjectId == p.Id).ToList();
        Assert.Contains(deps, d => d.Target == "Newtonsoft.Json" && d.Version == "13.0.1");
        Assert.Contains(deps, d => d.Target == "flask");
        var proj = db.Projects.Find(p.Id)!;
        var sum = System.Text.Json.JsonSerializer.Deserialize<ProjectSummary>(proj.SummaryJson!)!;
        Assert.Contains("WPF", sum.Frameworks); Assert.Contains("React", sum.Frameworks);
        Assert.Contains(sum.EntryPoints, x => x.EndsWith("Program.cs")); Assert.Contains("tool.py", sum.EntryPoints);
        Assert.Equal(IndexStatus.Indexed, proj.Status);
    }
    [Fact] public async Task Incremental_indexing_only_touches_changed_files()
    {
        var (e, p) = await Setup(); using var _ = e;
        var again = await e.Idx.IndexAsync(p.Id);
        Assert.Equal(0, again.FilesReindexed);
        var f = Path.Combine(p.RootPath, "ui.js");
        File.WriteAllText(f, "function newThing() {}\n"); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(1));
        File.Delete(Path.Combine(p.RootPath, "tool.py"));
        var third = await e.Idx.IndexAsync(p.Id);
        Assert.Equal(1, third.FilesReindexed); Assert.Equal(1, third.FilesRemoved);
        await using var db = e.Db.Create();
        Assert.Contains(db.Symbols.Where(s => s.ProjectId == p.Id), s => s.Name == "newThing");
        Assert.DoesNotContain(db.Symbols.Where(s => s.ProjectId == p.Id), s => s.Name == "boot" || s.Name == "charge_card");
    }
    [Fact] public async Task Search_finds_symbol_and_text()
    {
        var (e, p) = await Setup(); using var _ = e;
        var r = await e.Search.SearchAsync("Login user");
        Assert.Contains(r, c => c.FilePath == "src/Auth.cs");
        var r2 = await e.Search.SearchAsync("charge_card");
        Assert.Contains(r2, c => c.FilePath == "tool.py");
        Assert.Empty(await e.Search.SearchAsync("zzzqqqnotfound"));
    }
    [Fact] public async Task Context_respects_budget_and_dedup()
    {
        var (e, p) = await Setup(); using var _ = e;
        var big = await e.Ctx.BuildAsync("AuthService Login Payment charge_card render", null, 8000);
        Assert.True(big.Chunks.Count > 0); Assert.True(big.FileCount > 0);
        var tiny = await e.Ctx.BuildAsync("AuthService Login Payment charge_card render", null, 60);
        Assert.True(tiny.Chunks.Count < big.Chunks.Count); Assert.True(tiny.Truncated);
        var sent = big.Chunks.Select(ContextBuilder.Key).ToHashSet();
        var second = await e.Ctx.BuildAsync("AuthService Login Payment charge_card render", null, 8000, sent);
        Assert.Empty(second.Chunks);
    }
    [Fact] public async Task Remove_project_cleans_index()
    {
        var (e, p) = await Setup(); using var _ = e;
        await e.Imp.RemoveAsync(p.Id);
        Assert.Empty(await e.Search.SearchAsync("AuthService"));
        await using var db = e.Db.Create(); Assert.Empty(db.Symbols.Where(s => s.ProjectId == p.Id));
        Assert.True(Directory.Exists(p.RootPath)); // الأصل لا يُحذف
    }
}

public class MiscTests
{
    [Fact] public void Token_estimator_scales() { Assert.Equal(0, TokenEstimator.Estimate("")); Assert.True(TokenEstimator.Estimate(new string('a', 400)) is > 90 and < 130); }
    [Fact] public void Language_detection() { Assert.Equal("C#", LanguageDetector.Detect("a/B.cs")); Assert.Equal("Python", LanguageDetector.Detect("x.PY")); Assert.Equal("", LanguageDetector.Detect("x.bin")); }
    [Fact] public void Manifest_bad_json_does_not_throw() { Assert.Null(ManifestParser.Parse("package.json", "{broken")); }
}
