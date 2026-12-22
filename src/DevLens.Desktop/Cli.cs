using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DevLens.AI;
using DevLens.CodeIntelligence;
using DevLens.Core;
using DevLens.Database;
using DevLens.Infrastructure;
using DevLens.ProjectGraph;
using Microsoft.Extensions.DependencyInjection;

namespace DevLens.Desktop;

/// <summary>أوامر سطر الأوامر: --pack-plugin src out publisher | --shots outDir (تشغيل آلي للواجهة + لقطات).</summary>
public static class Cli
{
    public static bool HandlePack(string[] a)
    {
        int i = Array.IndexOf(a, "--pack-plugin"); if (i < 0 || a.Length < i + 4) return false;
        using var rsa = RSA.Create(2048); var fp = Zplugin.Pack(a[i + 1], a[i + 2], a[i + 3], rsa);
        Console.WriteLine("packed " + a[i + 2] + " key=" + fp); return true;
    }

    public static string? LogDir;
    public static void Log(string m) { if (LogDir != null) File.AppendAllText(Path.Combine(LogDir, "progress.txt"), DateTime.Now.ToString("T") + " " + m + "\n"); }
    /// <summary>يرسم الشعار (عدسة + شجرة) ويحفظ PNG وICO.</summary>
    public static bool HandleLogo(string[] a)
    {
        int i = Array.IndexOf(a, "--make-logo"); if (i < 0) return false; var dir = a[i + 1]; Directory.CreateDirectory(dir);
        var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 }; var pngs = new List<byte[]>();
        foreach (var sz in sizes)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                double S = sz; Color C(string h) => (Color)ColorConverter.ConvertFromString(h);
                var bg = new LinearGradientBrush(C("#1B2230"), C("#0B0D12"), 60); dc.DrawRoundedRectangle(bg, new Pen(new SolidColorBrush(C("#2F3A4F")), S * 0.012), new Rect(S * .02, S * .02, S * .96, S * .96), S * .22, S * .22);
                var ring = new Pen(new LinearGradientBrush(C("#7CC4FF"), C("#7C5CFF"), 45), S * .075);
                dc.DrawEllipse(null, ring, new Point(S * .46, S * .46), S * .30, S * .30);
                var handle = new Pen(new LinearGradientBrush(C("#7C5CFF"), C("#4C9AFF"), 45), S * .085) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(handle, new Point(S * .68, S * .68), new Point(S * .85, S * .85));
                var tp = new Pen(new SolidColorBrush(C("#E6E9EF")), S * .028) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                Point root = new(S * .46, S * .60), fork = new(S * .46, S * .45);
                dc.DrawLine(tp, root, fork); dc.DrawLine(tp, fork, new Point(S * .35, S * .34)); dc.DrawLine(tp, fork, new Point(S * .57, S * .34)); dc.DrawLine(tp, new Point(S * .46, S * .52), new Point(S * .36, S * .47));
                var dot = new SolidColorBrush(C("#4C9AFF")); var dot2 = new SolidColorBrush(C("#3DD68C"));
                dc.DrawEllipse(dot, null, root, S * .04, S * .04); dc.DrawEllipse(dot2, null, new Point(S * .35, S * .34), S * .036, S * .036); dc.DrawEllipse(dot2, null, new Point(S * .57, S * .34), S * .036, S * .036); dc.DrawEllipse(dot, null, new Point(S * .36, S * .47), S * .03, S * .03);
            }
            var rtb = new RenderTargetBitmap(sz, sz, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb)); using var ms = new MemoryStream(); enc.Save(ms); pngs.Add(ms.ToArray());
            if (sz == 256) File.WriteAllBytes(Path.Combine(dir, "logo.png"), ms.ToArray());
        }
        using (var fs = File.Create(Path.Combine(dir, "devlens.ico")))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); int off = 6 + 16 * sizes.Length;
            for (int k = 0; k < sizes.Length; k++) { w.Write((byte)(sizes[k] == 256 ? 0 : sizes[k])); w.Write((byte)(sizes[k] == 256 ? 0 : sizes[k])); w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32); w.Write(pngs[k].Length); w.Write(off); off += pngs[k].Length; }
            foreach (var pg in pngs) w.Write(pg);
        }
        Console.WriteLine("logo written"); return true;
    }
    static void Write(string dir, string rel, string text) { var p = Path.Combine(dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }

    /// <summary>مجلد src الخاص بنا إن شُغّل من داخل المستودع، وإلا مجلد التطبيق.</summary>
    static string SourceDir() { for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "DevLens.sln"))) return Path.Combine(d.FullName, "src"); return AppContext.BaseDirectory; }
    static void MakeSamples(string root)
    {
        Write(root, "ShopApp/ShopApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.1\"/><PackageReference Include=\"Serilog\" Version=\"3.1.1\"/></ItemGroup></Project>");
        Write(root, "ShopApp/src/Auth/AuthService.cs", "using System;\nusing Shop.Users;\nnamespace Shop.Auth;\npublic class AuthService {\n  readonly UserStore _store = new();\n  public bool Login(string user, string pass) { var u = _store.Find(user); return u != null && u.Password == pass; }\n  public string IssueToken(string user) => Guid.NewGuid().ToString();\n}\n");
        Write(root, "ShopApp/src/Users/UserStore.cs", "using System.Collections.Generic;\nnamespace Shop.Users;\npublic class User { public string Name { get; set; } public string Password { get; set; } }\npublic class UserStore {\n  readonly Dictionary<string, User> _u = new();\n  public User? Find(string n) => _u.TryGetValue(n, out var x) ? x : null;\n  public void Add(User u) => _u[u.Name] = u;\n}\n");
        Write(root, "ShopApp/src/Payments/PaymentGateway.cs", "namespace Shop.Payments;\npublic class PaymentGateway { public bool Charge(string card, decimal amount) { return amount > 0; } }\n");
        Write(root, "ShopApp/Program.cs", "class Program { static void Main(string[] a) { System.Console.WriteLine(new Shop.Auth.AuthService().Login(\"a\", \"b\")); } }\n");
        Write(root, "ShopApp/LICENSE", "MIT License\n\nPermission is hereby granted, free of charge...");
        Write(root, "ChatServer/ChatServer.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"12.0.3\"/></ItemGroup></Project>");
        Write(root, "ChatServer/Core/UserStore.cs", "using System.Collections.Generic;\nnamespace Shop.Users;\npublic class User { public string Name { get; set; } public string Password { get; set; } }\npublic class UserStore {\n  readonly Dictionary<string, User> _u = new();\n  public User? Find(string n) => _u.TryGetValue(n, out var x) ? x : null;\n  public void Add(User u) => _u[u.Name] = u;\n}\n");
        Write(root, "ChatServer/Core/ChatHub.cs", "using System.Collections.Generic;\nnamespace Chat;\npublic class ChatHub {\n  public List<string> Messages = new();\n  public void Send(string user, string msg) { Messages.Add(user + \": \" + msg); }\n}\n");
        Write(root, "ChatServer/Program.cs", "class Program { static void Main() { new Chat.ChatHub().Send(\"a\", \"hi\"); } }\n");
        Write(root, "Dashboard/app.py", "import os\nfrom flask import Flask\nclass Report:\n    def render(self): return 'ok'\ndef build_chart(data):\n    return data\nif __name__ == '__main__':\n    Flask(__name__).run()\n");
        Write(root, "Dashboard/requirements.txt", "flask==3.0.0\nrequests==2.31.0\n");
    }

    /// <summary>تجربة كاملة بذكاء حقيقي على عينات مؤقتة: مراجعة → أسئلة → بناء → كتابة → موافقة → dotnet build.</summary>
    public static async Task TryAi(string outDir)
    {
        LogDir = outDir; var sp = App.Services; var vm = sp.GetRequiredService<MainViewModel>(); var samples = Path.Combine(Path.GetTempPath(), "devlens_samples_" + Guid.NewGuid().ToString("N")[..6]); MakeSamples(samples); var imp = sp.GetRequiredService<ProjectImporter>(); var idx = sp.GetRequiredService<Indexer>();
        foreach (var n in new[] { "ShopApp", "ChatServer" }) { var r = await imp.ImportFolderAsync(Path.Combine(samples, n)); if (r.Ok) await idx.IndexAsync(r.Project!.Id); } await vm.LoadAsync(); await vm.InitMcp(); Log($"mcp: {vm.McpTitle} | {vm.McpDetail} | direct={vm.Direct} exe={vm.ClaudeExe}");
        if (Environment.GetEnvironmentVariable("DEVLENS_TRY") == "bin") { vm.Section = "Reverse"; vm.BinPath = Path.Combine(Environment.SystemDirectory, "notepad.exe"); await vm.AnalyzeBinaryCommand.ExecuteAsync(null); await vm.AskClaudeDesktop(); Log("BIN " + vm.ReportText); await Task.Delay(500); { var el = (FrameworkElement)Application.Current.MainWindow!.Content; var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.PushTransform(new ScaleTransform(-1, 1, el.ActualWidth / 2, 0)); dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight)); } var rtb = new RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb)); using var fs = File.Create(Path.Combine(outDir, "answer.png")); enc.Save(fs); } Application.Current.Shutdown(); return; }
        // DEVLENS_TRY=clone:<مسار برنامج> : نسخ برنامج كامل وشرحه وإصلاحه ثم بناؤه بعد الموافقة
        if (Environment.GetEnvironmentVariable("DEVLENS_TRY") is { } tc && tc.StartsWith("clone:")) { vm.Section = "Reverse"; vm.BinPath = tc[6..]; await vm.AnalyzeBinaryCommand.ExecuteAsync(null); await vm.RevExport(); Log("CLONE " + vm.ReportText + "\nSTATUS " + vm.Status); if (vm.Projects.FirstOrDefault(x => x.P.RootPath == vm.CloneDir) is { } cp && vm.Approvals.Count > 0) { for (int i = 0; i < 60 && vm.SelectedApproval != null; i++) { Log("  edit: " + vm.SelectedApproval.Line + " — " + vm.SelectedApproval.Reason); await vm.ApproveEditCommand.ExecuteAsync(null); Log("    " + vm.Status); } await vm.BuildProject(cp); Log("REBUILD " + vm.Status + "\n" + vm.Inspector); } Application.Current.Shutdown(); return; }
        // DEVLENS_TRY_PAIR = مجلد الأساس|مجلد المضاف|الجزء المطلوب منه|الاسم|الفكرة : تجربة مشاريع حقيقية بدل العينات
        var pair = Environment.GetEnvironmentVariable("DEVLENS_TRY_PAIR")?.Split('|'); vm.Section = "New"; await Task.Delay(400); var b = vm.Builder;
        if (pair is { Length: 5 }) { await b.AddPathAsync(pair[0]); await b.AddPathAsync(pair[1]); b.Name = pair[3]; b.Idea = pair[4]; b.Sources[1].Root.Expanded = true; b.Sources[1].Root.Children.First(c => c.Name == pair[2]).Checked = true; }
        else { await b.AddAsync(vm.Projects.First(p => p.Name == "ShopApp").P); b.Name = "Shop with chat"; b.Idea = "متجر يقدر فيه المشتري يكلم البائع بعد ما يسجل دخوله"; await b.AddAsync(vm.Projects.First(p => p.Name == "ChatServer").P); b.Sources[1].Root.Checked = true; } await b.SettleAsync(); await b.NextCommand.ExecuteAsync(null);
        await b.AskClaude(); Log("STATUS " + vm.Status); foreach (var c in b.Changes) Log($"  change: {c.C.Action} {c.C.Path} — {c.C.Note}"); Log("NOTE " + b.AiNote); if (b.Changes.Count == 0 && string.IsNullOrEmpty(b.AiNote)) { Application.Current.Shutdown(); return; }
        await b.NextCommand.ExecuteAsync(null); foreach (var q in b.Questions) Log("  question: " + q.Text); b.FillRestCommand.Execute(null); foreach (var q in b.Questions.Where(q => q.Free && q.Answer.Trim() == "")) q.Answer = "اختر الأبسط"; await b.NextCommand.ExecuteAsync(null); b.Output = Path.Combine(samples, "built", b.Name); await b.Build(); Log($"built={b.Built} {b.Outcome}");
        await b.StartClaude(); Log("STATUS " + vm.Status); for (int i = 0; i < 40 && vm.SelectedApproval != null; i++) { Log("  edit: " + vm.SelectedApproval.Line + " — " + vm.SelectedApproval.Reason); await vm.ApproveEditCommand.ExecuteAsync(null); Log("    " + vm.Status); }
        var v = await DevLens.MergeEngine.MergeExecutor.ValidateAsync(b.Output, default, true); Log("REAL BUILD ok=" + v.Ok + "\n" + string.Join("\n", v.Messages)); Log("out " + b.Output); Application.Current.Shutdown();
    }

    public static bool Offline;
    public static async Task RunShots(string outDir)
    {
        Offline = true;         Directory.CreateDirectory(outDir); LogDir = outDir; var sp = App.Services; var win = Application.Current.MainWindow!; var vm = sp.GetRequiredService<MainViewModel>();
        var samples = Path.Combine(Path.GetTempPath(), "devlens_samples_" + Guid.NewGuid().ToString("N")[..6]); MakeSamples(samples);
        win.Width = 1360; win.Height = 840; if (Loc.Arabic) Loc.Toggle(win); if (Theme.Dark) vm.ToggleTheme(); await Task.Delay(500);
        async Task Shot(string name) { Log("shot " + name); await Task.Delay(500); win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); var el = (FrameworkElement)win.Content; var rtb = new RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32); if (Loc.Arabic) { var dv = new DrawingVisual(); using (var dc = dv.RenderOpen()) { dc.PushTransform(new ScaleTransform(-1, 1, el.ActualWidth / 2, 0)); dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight)); } rtb.Render(dv); } else rtb.Render(el); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb)); using var fs = File.Create(Path.Combine(outDir, name + ".png")); enc.Save(fs); }

        var imp = sp.GetRequiredService<ProjectImporter>(); var idx = sp.GetRequiredService<Indexer>();
        foreach (var n in new[] { "ShopApp", "ChatServer", "Dashboard" }) { var r = await imp.ImportFolderAsync(Path.Combine(samples, n)); if (r.Ok) await idx.IndexAsync(r.Project!.Id); }
        await vm.LoadAsync(); vm.Status = "Imported and indexed 3 sample projects.";
        await vm.InitMcp(); await Shot("01-home"); vm.McpOpen = true; await Shot("01b-ai"); vm.McpOpen = false;
        // ---- مشروع جديد ----
        vm.Section = "New"; await Task.Delay(400); var b = vm.Builder; await b.AddAsync(vm.Projects.First(p => p.Name == "ShopApp").P); b.Name = "Shop with chat"; b.Idea = "A shop where buyers can chat with the seller"; await b.SettleAsync(); await b.AddAsync(vm.Projects.First(p => p.Name == "ChatServer").P);
        var core = b.Sources[1].Root.Children.First(c => c.Name == "Core"); core.Expanded = true; core.Children.First(c => c.Name == "ChatHub.cs").Checked = true; await b.SettleAsync(); await Shot("n1-parts"); b.Sources[1].Root.Checked = true; await b.SettleAsync(); await Shot("n1b-all");
        await b.NextCommand.ExecuteAsync(null); await using (var db = sp.GetRequiredService<IDbFactory>().Create()) { var ses = db.Builds.OrderByDescending(x => x.Id).First(); ses.ChangesJson = "[{\"Path\":\"Program.cs\",\"Action\":\"modify\",\"Note\":\"open the chat after login\"},{\"Path\":\"src/Chat/ChatBridge.cs\",\"Action\":\"add\",\"Note\":\"connects the shop user to ChatHub\"}]"; ses.AiQuestionsJson = "[\"Can a visitor chat before logging in?\"]"; ses.AiNote = "Test suggestion."; ses.UpdatedUtc = DateTime.UtcNow; db.SaveChanges(); }
        await Task.Delay(3500); await b.SettleAsync(); Log("changes " + b.Changes.Count); await Shot("n2-review"); await b.NextCommand.ExecuteAsync(null); Log("questions " + b.Questions.Count); await Shot("n3-questions"); await b.NextCommand.ExecuteAsync(null); Log("blocked step " + b.Step); b.FillRestCommand.Execute(null); await b.NextCommand.ExecuteAsync(null);
        b.Output = Path.Combine(samples, "built", "Shop with chat"); await Shot("n4-build"); await b.BuildCommand.ExecuteAsync(null); Log("built " + b.Built + " " + b.Outcome); await Shot("n5-built"); await b.StartOverCommand.ExecuteAsync(null);
        vm.Section = "Projects"; vm.Selected = vm.Projects.First(p => p.Name == "ShopApp"); await Shot("02-projects"); var pm0 = ((MainWindow)win).ProjectMenu(vm.Selected!); pm0.PlacementTarget = win; pm0.IsOpen = true; await Task.Delay(400); var mb = new RenderTargetBitmap((int)pm0.ActualWidth, (int)pm0.ActualHeight, 96, 96, PixelFormats.Pbgra32); mb.Render(pm0); using (var mf = File.Create(Path.Combine(outDir, "02b-menu.png"))) { var me = new PngBitmapEncoder(); me.Frames.Add(BitmapFrame.Create(mb)); me.Save(mf); } pm0.IsOpen = false;

        vm.Section = "Tree"; await Task.Delay(200);
        vm.TreeProject = vm.TreeProjects.First(p => p.Name == "ShopApp"); await Task.Delay(500); Log("tree roots " + vm.Tree.Model.Roots.Count); await Shot("03a-tree-one"); foreach (var n in new[] { "ChatServer", "Dashboard" }) { vm.TreeExtra = vm.TreeProjects.First(p => p.Name == n); await Task.Delay(500); }
        var t = vm.Tree; var shop = t.Model.Roots.First(r => r.Children.Count > 0 && r.Label == "ShopApp"); var chat = t.Model.Roots.First(r => r.Label == "ChatServer");
        await t.ExpandAllAsync(shop, 2); await t.ExpandAllAsync(chat, 2);
        var us = shop.Children.First(c => c.Label == "src").Children.First(c => c.Label == "Users").Children.First(); await t.ToggleAsync(us);
        var cu = chat.Children.First(c => c.Label == "Core").Children.First(c => c.Label == "UserStore.cs"); await t.ToggleAsync(cu);
        t.Select(us, false); t.Select(cu, true); await vm.AnalyzeSelectionCommand.ExecuteAsync(null); vm.ConnLabel = "same user store"; await vm.ConnectCommand.ExecuteAsync(null);
        var shopSrc = shop.Children.First(c => c.Label == "src").Children.First(c => c.Label == "Auth"); var dash = t.Model.Roots.First(r => r.Label == "Dashboard");
        t.Select(shop, false); t.Select(chat, true); vm.ConnType = ConnectionType.Integration; vm.ConnLabel = "projects"; await vm.ConnectCommand.ExecuteAsync(null);
        t.Select(shopSrc, false); win.FindName("Surface"); ((TreeSurface)win.FindName("Surface")).ResetView(); await Shot("03-tree");
        t.SelectedConnection = t.Connections.First(c => c.Type == ConnectionType.Conflict || c.Label == "same user store"); t.Selection.Clear(); await t.ReloadConnectionsAsync(); await Shot("03b-tree-connection");

        vm.Section = "Merge"; await Task.Delay(200); vm.MergeSrc = vm.MergeProjects.First(p => p.Name == "ShopApp"); vm.MergeDst = vm.MergeProjects.First(p => p.Name == "ChatServer"); vm.MergePaths = "src/Auth\nsrc/Payments";
        await vm.BuildPlanCommand.ExecuteAsync(null); await vm.PreviewPatchCommand.ExecuteAsync(null); vm.Reviewed = true; await vm.ApplyMergeCommand.ExecuteAsync(null); await vm.ValidateMergeCommand.ExecuteAsync(null); await Shot("04-merge");

        vm.Section = "Graph"; await Task.Delay(200); var self = await imp.ImportFolderAsync(SourceDir()); if (self.Ok) await idx.IndexAsync(self.Project!.Id); await vm.LoadAsync(); vm.Section = "Merge"; vm.Section = "Graph"; await Task.Delay(300); vm.GraphProject = vm.MergeProjects.First(p => p.P.RootPath == self.Project!.RootPath); await vm.BuildGraphCommand.ExecuteAsync(null); await Shot("04b-graph");
        vm.Section = "Code"; vm.Query = "login user password"; await vm.RetrieveCommand.ExecuteAsync(null); await Shot("05-code");

        vm.Section = "Reverse"; await Task.Delay(300); vm.BinPath = typeof(Cli).Assembly.Location.Replace("DevLens.Desktop.dll", "DevLens.Core.dll"); await vm.AnalyzeBinaryCommand.ExecuteAsync(null); await Shot("06-reverse-dotnet"); await vm.RevExport(); Log("clone " + vm.Status + " | " + vm.ReportText.Replace("\n", " / ")); vm.Section = "Reverse"; await Shot("06a-reverse-copy");
        vm.BinPath = Path.Combine(Environment.SystemDirectory, "notepad.exe"); await vm.AnalyzeBinaryCommand.ExecuteAsync(null); await Task.Delay(800); vm.RevQuery = "CreateFile"; await Task.Delay(800); vm.RevItem = vm.RevItems.FirstOrDefault(); await Task.Delay(500); await Shot("06b-reverse-native"); vm.RevOverviewCommand.Execute(null); await Shot("06c-overview");

        var pm = sp.GetRequiredService<PluginManager>(); var dist = Path.Combine(samples, "dist"); Directory.CreateDirectory(dist);
        var plugSrc = Environment.GetEnvironmentVariable("DEVLENS_PLUGINS_SRC");
        if (plugSrc != null) foreach (var d in Directory.GetDirectories(plugSrc)) { using var rsa = RSA.Create(2048); var o = Path.Combine(dist, Path.GetFileName(d) + ".zplugin"); Zplugin.Pack(d, o, "DevLens Examples", rsa); await pm.InstallAsync(o, true); }
        vm.Section = "Plugins"; await Task.Delay(500); foreach (var p in vm.PluginItems.Take(1)) await vm.TestPluginCommand.ExecuteAsync(p); await Shot("07-plugins");

        vm.Section = "AI"; await Task.Delay(500); vm.AiQuestion = "Where is login handled and how are users stored?"; await vm.PrepareContextCommand.ExecuteAsync(null); await Shot("08-ai");
        vm.Section = "History"; await Task.Delay(400); await Shot("09-history");
        vm.Section = "Claude"; await Task.Delay(300); await vm.TestMcpCommand.ExecuteAsync(null); await Shot("10-claude");
        vm.ToggleLanguageCommand.Execute(null); vm.Section = "Home"; await Task.Delay(300); await vm.InitMcp(); await Shot("11-home-ar"); vm.McpOpen = true; await Shot("11b-ai-ar"); vm.McpOpen = false; vm.Section = "Tree"; await Task.Delay(500); ((TreeSurface)win.FindName("Surface")).ResetView(); await Shot("12-tree-ar");
        vm.Section = "New"; await Task.Delay(300); await b.AddAsync(vm.Projects.First(p => p.Name == "ShopApp").P); await b.AddAsync(vm.Projects.First(p => p.Name == "ChatServer").P); b.Sources[1].Root.Checked = true; await b.SettleAsync(); await Shot("13-new-ar"); await b.NextCommand.ExecuteAsync(null); await Shot("14-review-ar"); await b.NextCommand.ExecuteAsync(null); await Shot("15-questions-ar"); vm.Section = "Reverse"; vm.RevOverviewCommand.Execute(null); await Task.Delay(300); await Shot("16-reverse-ar"); vm.Section = "Claude"; await Shot("17-skills-ar"); vm.ToggleTheme(); foreach (var (sec, nm) in new[] { ("Claude", "d1-skills"), ("Home", "d2-home"), ("New", "d3-new"), ("Reverse", "d4-reverse"), ("Tree", "d5-tree"), ("Projects", "d6-projects") }) { vm.Section = sec; await Task.Delay(300); await Shot(nm); } vm.ToggleLanguageCommand.Execute(null); vm.Section = "Home"; await vm.InitMcp(); await Task.Delay(600); await Shot("d7-home-en"); vm.Section = "New"; await Shot("d8-new-en"); vm.Section = "Reverse"; await Shot("d9-reverse-en");
        Application.Current.Shutdown();
    }
}
