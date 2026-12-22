using DevLens.Core;
using DevLens.MergeEngine;
using Xunit;

namespace DevLens.Tests;

public class ComposerTests
{
    static void W(string root, string rel, string t) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, t); }
    static async Task<Project> Imp(Env e, string d) { var p = (await e.Imp.ImportFolderAsync(d)).Project!; await e.Idx.IndexAsync(p.Id); return p; }
    static async Task<(Project A, Project B)> CSharp(Env e)
    {
        var a = Path.Combine(e.Dir, "Shop"); var b = Path.Combine(e.Dir, "Chat App");
        W(a, "Shop.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup>\n  <ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"12.0.3\" /></ItemGroup>\n</Project>");
        W(a, "Program.cs", "class Program { static void Main() { System.Console.WriteLine(new App.Users.User().Name); } }"); W(a, "Users/User.cs", "namespace App.Users;\npublic class User { public string Name = \"shop\"; }"); W(a, "logo.bin", "\0\u0001x"); W(a, ".env", "KEY=1");
        W(b, "Chat.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.1\" /><PackageReference Include=\"Serilog\" Version=\"3.1.1\" /></ItemGroup></Project>");
        W(b, "Program.cs", "class Program { static void Main() { } }"); W(b, "Core/User.cs", "namespace App.Users;\npublic class User { public int Id; }"); W(b, "Core/Hub.cs", "using App.Users;\nnamespace App.Chat;\npublic class Hub { public User Me = new(); public App.Users.User You; public Room R = new(); }");
        W(b, "Core/Room.cs", "namespace App.Chat;\npublic class Room { }"); W(b, "Core/Unused.cs", "namespace App.Chat;\npublic class Unused { }"); W(b, "tests/HubTests.cs", "public class HubTests { }"); W(b, "LICENSE", "GNU GENERAL PUBLIC LICENSE");
        return (await Imp(e, a), await Imp(e, b));
    }

    [Fact] public async Task Picks_only_needed_files_and_merges_packages()
    {
        using var e = new Env(); var (a, b) = await CSharp(e); var c = new Composer(e.Db);
        var plan = await c.PlanAsync(new[] { new BuildPart(a.Id, new() { "" }), new BuildPart(b.Id, new() { "Core/Hub.cs" }) }, new ComposeOptions()); Assert.Null(plan.Blocker);
        string Act(string p) => plan.Items.FirstOrDefault(i => i.Path == p)?.Action ?? "none";
        Assert.Equal("add", Act("Chat_App/Core/Hub.cs")); Assert.Equal("dep", Act("Chat_App/Core/Room.cs")); Assert.Equal("none", Act("Chat_App/Core/Unused.cs")); Assert.Equal("skip", Act("Chat_App/Core/User.cs"));
        Assert.True(plan.HasTypeClash); Assert.Equal("base", Act("logo.bin")); Assert.Equal("none", Act(".env")); Assert.Contains(plan.Risks, r => r.Contains("GPL"));
        Assert.Equal("add", Act("THIRD_PARTY/Chat_App/LICENSE"));
    }

    [Fact] public async Task Isolated_build_compiles_and_sources_stay_untouched()
    {
        using var e = new Env(); var (a, b) = await CSharp(e); var c = new Composer(e.Db); var before = Directory.GetFiles(e.Dir, "*.cs", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);
        var parts = new[] { new BuildPart(a.Id, new() { "" }), new BuildPart(b.Id, new() { "" }) }; var plan = await c.PlanAsync(parts, new ComposeOptions { Types = "isolate" });
        var csproj = plan.Items.First(i => i.Path == "Shop.csproj"); Assert.Equal("merged", csproj.Action); Assert.Contains("Serilog", csproj.NewText); Assert.Contains("13.0.1", csproj.NewText); Assert.DoesNotContain("12.0.3", csproj.NewText);
        var outDir = Path.Combine(e.Dir, "out", "New"); Directory.CreateDirectory(Path.GetDirectoryName(outDir)!); var qs = Composer.Questions(plan); await c.BuildAsync(plan, outDir, "New", "idea", qs);
        foreach (var (f, t) in before) Assert.Equal(t, File.ReadAllText(f)); Assert.False(File.Exists(Path.Combine(outDir, ".env"))); Assert.Contains("Chat_App.App.Users", File.ReadAllText(Path.Combine(outDir, "Chat_App/Core/Hub.cs"))); Assert.True(File.Exists(Path.Combine(outDir, "DEVLENS_BUILD.md")));
        var trees = Directory.GetFiles(outDir, "*.cs", SearchOption.AllDirectories).Select(f => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(File.ReadAllText(f)));
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(';').Where(p => Path.GetFileName(p) is "System.Private.CoreLib.dll" or "System.Runtime.dll" or "System.Console.dll").Select(p => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p));
        var comp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("t", trees, refs); Assert.Empty(comp.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
    }

    [Fact] public async Task Python_and_js_parts_merge()
    {
        using var e = new Env(); var a = Path.Combine(e.Dir, "Web"); var b = Path.Combine(e.Dir, "Tools");
        W(a, "package.json", "{\"name\":\"web\",\"dependencies\":{\"react\":\"17.0.0\"}}"); W(a, "requirements.txt", "flask==2.0.0\n"); W(a, "app.py", "print(1)\n");
        W(b, "package.json", "{\"dependencies\":{\"react\":\"18.2.0\",\"axios\":\"1.0.0\"}}"); W(b, "requirements.txt", "requests==2.31.0\n"); W(b, "lib/net.py", "from util.text import clean\nimport util\nimport os\n"); W(b, "util/__init__.py", ""); W(b, "util/text.py", "def clean(x):\n    return x\n"); W(b, "ui/a.js", "import { b } from './b';\n"); W(b, "ui/b.js", "export const b = 1;\n");
        var pa = await Imp(e, a); var pb = await Imp(e, b); var plan = await new Composer(e.Db).PlanAsync(new[] { new BuildPart(pa.Id, new() { "" }), new BuildPart(pb.Id, new() { "lib", "ui/a.js", "package.json", "requirements.txt" }) }, new ComposeOptions());
        var net = plan.Items.First(i => i.Path == "Tools/lib/net.py"); Assert.Contains("from Tools.util.text import", net.NewText); Assert.Contains("from Tools import util", net.NewText); Assert.Contains("import os", net.NewText);
        Assert.Contains(plan.Items, i => i.Path == "Tools/ui/b.js" && i.Action == "dep"); Assert.Contains("axios", plan.Items.First(i => i.Path == "package.json").NewText); Assert.Contains("18.2.0", plan.Items.First(i => i.Path == "package.json").NewText); Assert.Contains("requests==2.31.0", plan.Items.First(i => i.Path == "requirements.txt").NewText);
    }

    [Fact] public async Task Always_ten_questions_and_ai_changes_show_on_plan()
    {
        using var e = new Env(); var (a, b) = await CSharp(e); var c = new Composer(e.Db); var parts = new[] { new BuildPart(a.Id, new() { "" }), new BuildPart(b.Id, new() { "" }) };
        var plan = await c.PlanAsync(parts, new ComposeOptions(), new[] { new AiChange("Program.cs", "modify", "open chat"), new AiChange("Bridge.cs", "add", "glue"), new AiChange("logo.bin", "skip", "unused") });
        Assert.Contains(plan.Items, i => i.Path == "Bridge.cs" && i.Action == "ai-add"); Assert.Contains(plan.Items, i => i.Path == "logo.bin" && i.Action == "skip"); Assert.Single(plan.AiEdits);
        Assert.Equal(10, Composer.Questions(plan).Count); Assert.Equal(10, Composer.Questions(plan, Enumerable.Range(0, 8).Select(i => "q" + i).ToList()).Count); Assert.Equal(10, Composer.Questions(new ComposePlan()).Count);
        Assert.NotNull(Composer.CheckOutput(Path.Combine(a.RootPath, "x"), new[] { a.RootPath })); Assert.NotNull(Composer.CheckOutput(e.Dir, new[] { a.RootPath })); Assert.NotNull(Composer.CheckOutput(@"\\host\x", new[] { a.RootPath }));
    }
}
