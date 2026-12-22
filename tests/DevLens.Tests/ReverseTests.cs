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
        var d = Path.Combine(Path.GetTempPath(), "dl_re_" + Guid.NewGuid().ToString("N")[..6]); try { BinarySession.Open(Core).ExportProject(d); Assert.NotEmpty(Directory.GetFiles(d, "*.csproj")); Assert.Contains(Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("class Secrets")); } finally { Directory.Delete(d, true); }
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
