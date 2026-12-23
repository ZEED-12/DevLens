using System.IO.Compression;
using System.Text;
using DevLens.ReverseEngineering;
using Xunit;

namespace DevLens.Tests;

public class EditableTests : IDisposable
{
    readonly string _d = Path.Combine(Path.GetTempPath(), "dl_edit_" + Guid.NewGuid().ToString("N")[..6]); public void Dispose() { if (Directory.Exists(_d)) Directory.Delete(_d, true); }
    string W(string f, string t) { f = Path.Combine(_d, f); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, t); return f; }
    static string Notepad => Path.Combine(Environment.SystemDirectory, "notepad.exe"); static string Squash(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    [Fact] public void Packed_code_becomes_lines_and_keeps_its_meaning()
    {
        var js = "var a=1;if(a)/[{};]/.test('x;{');var b={x:1,y:{z:2}},c=b.x/a/2;function f(){return/;}/g}var t=`a;{${[1,2].map(e=>{return`<${e};>`}).join(\",\")}};`;for(var i=0;i<3;i++){a++/2;f()}var s=\"it's;{\";" + string.Concat(Enumerable.Range(0, 60).Select(i => $"var v{i}=function(x){{return x+{i}}};"));
        var r = CodeTidy.Js(js); Assert.True(r.Split('\n').Length > 100); Assert.Equal(Squash(js), Squash(r)); foreach (var keep in new[] { "/[{};]/", "'x;{'", "return/;}/g", "a;{${", "b.x/a/2", "for(var i=0;i<3;i++)", "\"it's;{\"" }) Assert.Contains(keep, r);
        Assert.Equal("var broken='" + new string('x', 900), CodeTidy.Js("var broken='" + new string('x', 900))); Assert.Equal("a;b", CodeTidy.Js("a;b"));
        var css = "a{background:url(data:x;base64,AA;BB)}" + string.Concat(Enumerable.Repeat("b{color:red;content:\"};\"}", 40)); var c = CodeTidy.Css(css); Assert.Contains("url(data:x;base64,AA;BB)", c); Assert.Contains("\"};\"", c); Assert.Equal(Squash(css), Squash(c));
    }
    [Fact] public async Task Web_app_is_unpacked_edited_and_built_again_without_the_users_sign_in()
    {
        Directory.CreateDirectory(Path.Combine(_d, "p", "Apps")); File.Copy(Notepad, Path.Combine(_d, "p", "Player.exe")); W("p/x.dll", "x"); W("p/prefs", "autologin.saved_credentials=\"secret-blob\""); W("p/Users/me/data.bin", "mine"); W("p/token.json", "{\"refresh_token\":\"abcdefghijklmnopqrstuvwxyz123\"}"); W("p/locale/en-US.ini", "Login.Password=\"Password\""); W("p/settings.json", "{\"password\":\"Password\",\"size\":2}");
        using (var z = ZipFile.Open(Path.Combine(_d, "p", "Apps", "ui.spa"), ZipArchiveMode.Create)) foreach (var (n, t) in new[] { ("index.html", "<html></html>"), ("js/main.js", "var title='old';") }) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(t); }
        var before = File.ReadAllBytes(Path.Combine(_d, "p", "Apps", "ui.spa")); var o = Path.Combine(_d, "out dir"); var text = BinarySession.Open(Path.Combine(_d, "p", "Player.exe")).ExportProject(o); Assert.Contains("sign-in data was not copied", text);
        var all = Directory.GetFiles(o, "*", SearchOption.AllDirectories); Assert.DoesNotContain(all, f => Path.GetFileName(f) is "prefs" or "token.json" or "data.bin"); Assert.DoesNotContain(all, f => Encoding.UTF8.GetString(File.ReadAllBytes(f)).Contains("secret-blob")); Assert.True(File.Exists(Path.Combine(o, "original", "settings.json"))); Assert.True(File.Exists(Path.Combine(o, "original", "locale", "en-US.ini"))); Assert.True(File.Exists(Path.Combine(o, ".vscode", "tasks.json")));
        var js = Path.Combine(o, "app", "ui", "js", "main.js"); File.WriteAllText(js, "var title='new';"); var r = await RecoveryBuild.RunAsync(o); Assert.True(r.Ok, string.Join("\n", r.Errors)); Assert.True(File.Exists(r.Output));
        using (var z = ZipFile.OpenRead(Path.Combine(o, "build", "Apps", "ui.spa"))) using (var s = new StreamReader(z.GetEntry("js/main.js")!.Open())) Assert.Equal("var title='new';", s.ReadToEnd()); Assert.Equal(before, File.ReadAllBytes(Path.Combine(o, "original", "Apps", "ui.spa")));
    }
    [Fact] public async Task Text_scripts_of_any_program_can_be_edited()
    {
        Directory.CreateDirectory(Path.Combine(_d, "g")); File.Copy(Notepad, Path.Combine(_d, "g", "Game.exe")); W("g/www/js/rpg_core.js", "var hp=1;"); W("g/www/data/Map.json", "{}"); W("g/www/img/a.png", "x"); var o = Path.Combine(_d, "o"); Assert.Contains("RPG Maker", BinarySession.Open(Path.Combine(_d, "g", "Game.exe")).ExportProject(o));
        File.WriteAllText(Path.Combine(o, "app", "files", "www", "js", "rpg_core.js"), "var hp=99;"); var r = await RecoveryBuild.RunAsync(o); Assert.True(r.Ok, string.Join("\n", r.Errors)); Assert.Equal("var hp=99;", File.ReadAllText(Path.Combine(o, "build", "www", "js", "rpg_core.js"))); Assert.Equal("var hp=1;", File.ReadAllText(Path.Combine(o, "original", "www", "js", "rpg_core.js"))); Assert.True(File.Exists(Path.Combine(o, "build", "www", "img", "a.png")));
    }
    [Fact] public async Task Unity_game_code_is_recovered_and_put_back()
    {
        W("s/Assembly-CSharp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup></Project>"); W("s/Player.cs", "public class Player { public int Hp() { return 41; } }"); var i = new System.Diagnostics.ProcessStartInfo("dotnet", "build s -o m --nologo -v q") { WorkingDirectory = _d, UseShellExecute = false, CreateNoWindow = true }; using (var p = System.Diagnostics.Process.Start(i)!) { await p.WaitForExitAsync(); Assert.Equal(0, p.ExitCode); }
        Directory.CreateDirectory(Path.Combine(_d, "g", "Hero_Data", "Managed")); File.Copy(Notepad, Path.Combine(_d, "g", "Hero.exe")); W("g/UnityPlayer.dll", "x"); File.Copy(Path.Combine(_d, "m", "Assembly-CSharp.dll"), Path.Combine(_d, "g", "Hero_Data", "Managed", "Assembly-CSharp.dll")); W("g/Hero_Data/level0", "scene");
        var o = Path.Combine(_d, "o"); Assert.Contains("Unity game", BinarySession.Open(Path.Combine(_d, "g", "Hero.exe")).ExportProject(o)); var cs = Path.Combine(o, "Assembly-CSharp", "Player.cs"); Assert.Contains("41", File.ReadAllText(cs)); File.WriteAllText(cs, File.ReadAllText(cs).Replace("41", "77")); var r = await RecoveryBuild.RunAsync(o); Assert.True(r.Ok, string.Join("\n", r.Errors)); Assert.EndsWith("Hero.exe", r.Output);
        Assert.Contains("77", BinarySession.Open(Path.Combine(o, "build", "Hero_Data", "Managed", "Assembly-CSharp.dll")).Code("Player")); Assert.True(File.Exists(Path.Combine(o, "build", "Hero_Data", "level0")));
    }
    static byte[] Pack(uint ver, uint flags, string name, string text)
    {
        var m = new MemoryStream(); var w = new BinaryWriter(m); var n = Encoding.UTF8.GetBytes(name); w.Write(0x43504447u); w.Write(ver); w.Write(4u); w.Write(2u); w.Write(0u); int head = 20 + (ver >= 2 ? 12 : 0) + 64 + 4 + 4 + n.Length + 16 + 16 + (ver >= 2 ? 4 : 0); if (ver >= 2) { w.Write(flags); w.Write((long)head); } w.Write(new byte[64]); w.Write(1); w.Write(n.Length); w.Write(n); w.Write(ver >= 2 ? 0L : head); w.Write((long)text.Length); w.Write(new byte[16]); if (ver >= 2) w.Write(0u); w.Write(Encoding.UTF8.GetBytes(text)); return m.ToArray();
    }
    [Fact] public void Godot_pack_is_opened_but_encryption_is_respected()
    {
        foreach (var v in new uint[] { 1, 2 }) { Directory.CreateDirectory(_d); var f = Path.Combine(_d, $"g{v}.pck"); File.WriteAllBytes(f, Pack(v, 0, "res://main.gd", "extends Node")); Assert.Equal(1, GodotPack.Extract(f, Path.Combine(_d, "x" + v))); Assert.Equal("extends Node", File.ReadAllText(Path.Combine(_d, "x" + v, "main.gd"))); }
        var bad = Path.Combine(_d, "bad.pck"); File.WriteAllBytes(bad, Pack(2, 1, "res://a.gd", "x")); Assert.Contains("encrypted", Assert.Throws<InvalidOperationException>(() => GodotPack.Extract(bad, Path.Combine(_d, "e"))).Message); File.WriteAllBytes(bad, Pack(2, 0, "res://../../evil.gd", "x")); Assert.Throws<InvalidOperationException>(() => GodotPack.Extract(bad, Path.Combine(_d, "e"))); Assert.False(File.Exists(Path.Combine(_d, "..", "evil.gd")));
    }
}
