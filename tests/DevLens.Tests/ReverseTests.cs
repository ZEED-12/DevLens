using System.Text;
using DevLens.ReverseEngineering;
using Xunit;
using Xunit.Abstractions;

namespace DevLens.Tests;

public class ReverseTests
{
    readonly ITestOutputHelper _out; public ReverseTests(ITestOutputHelper o) => _out = o;
    static string Core => typeof(DevLens.Core.Secrets).Assembly.Location; static string Sys(string n) => Path.Combine(Environment.SystemDirectory, n);

    [Fact] public void Dotnet_is_recovered_to_csharp()
    {
        var b = BinarySession.Open(Core); Assert.True(b.Managed); Assert.Contains("IsSecretFile", b.Code("Secrets")); var m = b.Code("Secrets.Redact"); Assert.Contains("REDACTED", m); Assert.DoesNotContain("IsSecretFile", m);
        Assert.Contains("Inside", b.Uses("GetFullPath")); Assert.Contains("REDACTED", b.FindStrings("REDACTED")); Assert.Contains("DevLens.Core", b.Overview());
    }
    [Fact] public void Dotnet_exports_to_a_project()
    {
        var d = Path.Combine(Path.GetTempPath(), "dl_re_" + Guid.NewGuid().ToString("N")[..6]); try { BinarySession.Open(Core).ExportProject(d); Assert.NotEmpty(Directory.GetFiles(d, "*.csproj", SearchOption.AllDirectories)); Assert.True(File.Exists(Path.Combine(d, "original", "DevLens.Core.dll"))); Assert.True(File.Exists(Path.Combine(d, "RIGHTS.md"))); Assert.DoesNotContain(DevLens.Infrastructure.ProjectImporter.Enumerate(d), f => f.Contains("\\original\\")); Assert.Contains(Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("class Secrets")); } finally { Directory.Delete(d, true); }
    }
    static async Task<(int Code, string Text)> Run(string exe, string args, string cwd) { var i = new System.Diagnostics.ProcessStartInfo(exe, args) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true }; using var p = System.Diagnostics.Process.Start(i)!; var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); return (p.ExitCode, await o + await e); }
    /// <summary>برنامج من جزأين + ملف بيانات: ننسخه من ملفه التنفيذي فقط، ونبنيه، ونتأكد أن النسختين تعطيان نفس الناتج.</summary>
    [Fact] public async Task Whole_program_is_copied_rebuilt_and_behaves_the_same()
    {
        var d = Path.Combine(Path.GetTempPath(), "dl_whole_" + Guid.NewGuid().ToString("N")[..6]); void W(string f, string t) { f = Path.Combine(d, f); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, t); }
        try
        {
            W("s/Acme.Core/Acme.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>"); W("s/Acme.Core/Sum.cs", "using System.Linq; namespace Acme.Core; public record Item(string Name, int Price); public static class Sum { public static (int Total, string Best) Of(Item[] l) { var b = l.OrderByDescending(x => x.Price).First(); return (l.Sum(x => x.Price), b.Name); } }");
            W("s/Acme/Acme.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><Copyright>(c) Acme Test</Copyright></PropertyGroup><ItemGroup><ProjectReference Include=\"../Acme.Core/Acme.Core.csproj\"/><None Include=\"data.txt\" CopyToOutputDirectory=\"Always\"/></ItemGroup></Project>"); W("s/Acme/data.txt", "tea=5\ncoffee=12");
            W("s/Acme/Program.cs", "using System; using System.IO; using System.Linq; using System.Threading.Tasks; using Acme.Core; class Program { static async Task<int> Main() { try { var l = (await File.ReadAllLinesAsync(Path.Combine(AppContext.BaseDirectory, \"data.txt\"))).Select(x => x.Split('=')).Select(x => new Item(x[0], int.Parse(x[1]))).ToArray(); var (t, b) = Sum.Of(l); Console.WriteLine($\"total {t} best {b}\"); return 0; } catch (Exception e) when (e is IOException) { return 2; } } }");
            var (c, t1) = await Run("dotnet", "build s/Acme/Acme.csproj -o app --nologo -v q", d); Assert.True(c == 0, t1); var o = Path.Combine(d, "out"); _out.WriteLine(BinarySession.Open(Path.Combine(d, "app", "Acme.exe")).ExportProject(o)); var r = await RecoveryBuild.RunAsync(o); Assert.True(r.Ok, string.Join("\n", r.Errors)); Assert.Empty(r.KeptOriginal);
            var a = await Run(Path.Combine(d, "app", "Acme.exe"), "", d); var orig = await Run(Path.Combine(o, "original", "Acme.exe"), "", d); var made = await Run(r.Output, "", d); Assert.Contains("total 17 best coffee", a.Text); Assert.Equal(a, orig); Assert.Equal(a, made); Assert.Contains("(c) Acme Test", File.ReadAllText(Path.Combine(o, "RIGHTS.md"))); Assert.Contains("(c) Acme Test", string.Concat(Directory.GetFiles(Path.Combine(o, "Acme"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText)));
            // جزء لا ينبني من كوده يُستبدل بملفه الأصلي، ويُذكر
            File.AppendAllText(Directory.GetFiles(Path.Combine(o, "Acme.Core"), "Sum.cs", SearchOption.AllDirectories)[0], "\nbroken!"); r = await RecoveryBuild.RunAsync(o); Assert.True(r.Ok, string.Join("\n", r.Errors)); Assert.Equal(new[] { "Acme.Core" }, r.KeptOriginal); Assert.Equal(a, await Run(r.Output, "", d));
        }
        finally { Directory.Delete(d, true); }
    }
    [Fact] public void Launcher_leads_to_the_real_program_and_loose_files_stay_out()
    {
        var d = Path.Combine(Path.GetTempPath(), "dl_launch_" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            foreach (var v in new[] { "app-1.0.9", "app-1.0.10" }) { Directory.CreateDirectory(Path.Combine(d, v)); File.Copy(Core, Path.Combine(d, v, "Foo.exe")); } File.Copy(Sys("notepad.exe"), Path.Combine(d, "Foo.exe")); Assert.Equal(Path.Combine(d, "app-1.0.10", "Foo.exe"), BinarySession.RealProgram(Path.Combine(d, "Foo.exe")));
            // ملف منفرد بلا مجلد تطبيق: لا ننسخ جيرانه
            var one = Path.Combine(d, "loose"); Directory.CreateDirectory(one); File.Copy(Sys("notepad.exe"), Path.Combine(one, "n.exe")); File.WriteAllText(Path.Combine(one, "private.txt"), "x"); Assert.Equal(1, AppRecovery.CopyOriginal(Path.Combine(one, "n.exe"), Path.Combine(d, "out"))); Assert.False(File.Exists(Path.Combine(d, "out", "original", "private.txt")));
        }
        finally { Directory.Delete(d, true); }
    }
    [Fact] public void Native_functions_calls_and_strings()
    {
        var b = BinarySession.Open(Sys("notepad.exe")); var n = b.Native!; _out.WriteLine($"{n.Funcs.Count} functions\n{b.Overview()}"); Assert.True(n.Funcs.Count > 100); Assert.Contains(n.Funcs.Values, f => f.Apis.Count > 0 && f.Strings.Count > 0);
        var u = b.Uses("CreateFile"); _out.WriteLine(u); Assert.Contains("CreateFile", u); var f = n.Funcs.Values.Where(x => x.Apis.Any(a => a.Contains("CreateFileW")) && x.Size is > 80 and < 900).OrderBy(x => x.Va).First(); var flow = b.Code(f.Name); _out.WriteLine(flow); Assert.Contains("call", flow); Assert.True(b.Code(f.Name, true).Length > flow.Length);
    }
    [Fact] public void Diff_identical_and_different()
    {
        Assert.Contains("IDENTICAL", BinarySession.Compare(Core, Core)); var x = BinarySession.Compare(Core, typeof(DevLens.MergeEngine.Composer).Assembly.Location); Assert.Contains("Methods:", x);
    }
    [Fact] public void Asar_extracts_safely()
    {
        var d = Path.Combine(Path.GetTempPath(), "dl_asar_" + Guid.NewGuid().ToString("N")[..6]); Directory.CreateDirectory(d);
        try
        {
            void Make(string f, string json, string data) { var j = Encoding.UTF8.GetBytes(json); int pad = (4 - j.Length % 4) % 4; using var w = new BinaryWriter(File.Create(f)); w.Write(4); w.Write(j.Length + pad + 8); w.Write(j.Length + pad + 4); w.Write(j.Length); w.Write(j); w.Write(new byte[pad]); w.Write(Encoding.UTF8.GetBytes(data)); }
            var ok = Path.Combine(d, "ok.asar"); Make(ok, "{\"files\":{\"src\":{\"files\":{\"main.js\":{\"size\":5,\"offset\":\"0\"}}}}}", "hello"); Assert.Equal(1, BinarySession.ExtractAsar(ok, Path.Combine(d, "o"))); Assert.Equal("hello", File.ReadAllText(Path.Combine(d, "o/src/main.js")));
            var bad = Path.Combine(d, "bad.asar"); Make(bad, "{\"files\":{\"../../evil.js\":{\"size\":5,\"offset\":\"0\"}}}", "hello"); Assert.Throws<InvalidOperationException>(() => BinarySession.ExtractAsar(bad, Path.Combine(d, "o2")));
            var big = Path.Combine(d, "big.asar"); Make(big, "{\"files\":{\"a.js\":{\"size\":500,\"offset\":\"0\"}}}", "hello"); Assert.Throws<InvalidOperationException>(() => BinarySession.ExtractAsar(big, Path.Combine(d, "o3")));
        }
        finally { Directory.Delete(d, true); }
    }
    [Fact] public void Damaged_files_do_not_crash()
    {
        var src = File.ReadAllBytes(Sys("notepad.exe")); var rnd = new Random(7); var f = Path.Combine(Path.GetTempPath(), "dl_fuzz_" + Guid.NewGuid().ToString("N")[..6] + ".exe");
        try { for (int i = 0; i < 12; i++) { var b = src[..(i % 3 == 0 ? rnd.Next(100, src.Length) : src.Length)].ToArray(); for (int k = 0; k < 60; k++) b[rnd.Next(64, Math.Min(4096, b.Length))] = (byte)rnd.Next(256); File.WriteAllBytes(f, b); var s = BinarySession.Open(f); s.Overview(); s.Functions(""); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddSeconds(i)); } } finally { File.Delete(f); }
    }
}
