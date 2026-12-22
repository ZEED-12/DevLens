using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DevLens.Desktop;

public partial class AiApp : ObservableObject
{
    public string Id { get; init; } = ""; public string Name { get; init; } = ""; public string Glyph { get; init; } = ""; public Brush Tile { get; init; } = Brushes.Gray;
    [ObservableProperty] string state = ""; [ObservableProperty] string action = ""; [ObservableProperty] bool chosen; [ObservableProperty] bool ready;
}

/// <summary>حالة الربط في الرئيسية: متصل أو لا، وأي ذكاء نستخدم. ضغطة واحدة تربط وتختار.</summary>
public partial class MainViewModel
{
    public ObservableCollection<AiApp> AiApps { get; } = new(); [ObservableProperty] bool mcpOpen; [ObservableProperty] string mcpTitle = ""; [ObservableProperty] string mcpDetail = ""; [ObservableProperty] bool mcpOk; [ObservableProperty] bool mcpOff;
    public string? ClaudeExe { get; private set; } bool _server; DispatcherTimer? _mcpTimer; string AiFile => Path.Combine(App.DataDir, "chosen-ai.txt");
    public string ChosenId { get; private set; } = ""; public string ChosenName => AiApps.FirstOrDefault(a => a.Id == ChosenId)?.Name ?? "Claude"; public bool Direct => ChosenId == "claude" && ClaudeExe != null;
    public string AskLabel => string.Format(Loc.T("Ask {0} to review the merge"), Short); public string WriteLabel => string.Format(Loc.T("Let {0} write the code"), Short); public string AskBinLabel => string.Format(Loc.T("Ask {0} about it"), Short);
    string Short => ChosenId == "claude" ? "Claude" : ChosenName;

    public Task InitMcp() => InitMcpAsync();
    async Task InitMcpAsync()
    {
        ClaudeExe = await Task.Run(ClaudeRunner.Find); static Brush G(string a, string b) => new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), 60);
        AiApps.Clear(); if (ClaudeExe != null) AiApps.Add(new() { Id = "claude", Name = Loc.T("Claude inside DevLens"), Glyph = "\uE945", Tile = G("#E8825A", "#C2552D") });
        AiApps.Add(new() { Id = "claude-desktop", Name = "Claude Desktop", Glyph = "\uE8BD", Tile = G("#F0A35E", "#C8662B") }); AiApps.Add(new() { Id = "claude-code", Name = "Claude Code", Glyph = "\uE943", Tile = G("#5E5CE6", "#3F3DB8") }); AiApps.Add(new() { Id = "gemini", Name = "Gemini CLI", Glyph = "\uE734", Tile = G("#4A8DF6", "#7A4DF0") }); AiApps.Add(new() { Id = "cursor", Name = "Cursor", Glyph = "\uE8B0", Tile = G("#5A5F6B", "#23262D") });
        try { if (File.Exists(AiFile)) ChosenId = File.ReadAllText(AiFile).Trim(); } catch (IOException) { }
        if (AiApps.All(a => a.Id != ChosenId)) ChosenId = AiApps.FirstOrDefault(a => a.Id == "claude" || StatusOf(a.Id).StartsWith('✔'))?.Id ?? "";
        _server = (await ProbeAsync()) > 0; RefreshMcp(); if (_mcpTimer == null) { _mcpTimer = new() { Interval = TimeSpan.FromSeconds(4) }; _mcpTimer.Tick += (_, _) => RefreshMcp(); _mcpTimer.Start(); }
    }
    /// <summary>أسماء البرامج التي تشغّل خادمنا الآن (يسجّلها الخادم نفسه عند الاتصال).</summary>
    static List<string> Live()
    {
        var r = new List<string>(); var d = Path.Combine(App.DataDir, "mcp-live"); if (!Directory.Exists(d)) return r;
        foreach (var f in Directory.GetFiles(d, "*.txt")) try { using var p = System.Diagnostics.Process.GetProcessById(int.Parse(Path.GetFileNameWithoutExtension(f))); if (p.ProcessName == "DevLens.Mcp") r.Add(File.ReadAllText(f).Trim()); else File.Delete(f); } catch (Exception e) when (e is ArgumentException or FormatException) { try { File.Delete(f); } catch (IOException) { } } catch (Exception e) when (e is IOException or InvalidOperationException) { }
        return r.Distinct().ToList();
    }
    bool Linked(string id) => id == "claude" ? ClaudeExe != null : StatusOf(id).StartsWith('✔');
    public void RefreshMcp()
    {
        foreach (var a in AiApps) { a.Chosen = a.Id == ChosenId; a.Ready = Linked(a.Id); a.State = Loc.T(a.Id == "claude" ? "Works right here. One press and the answer appears." : a.Ready ? "Linked. Restart it once if you just linked it." : "Not linked yet"); a.Action = Loc.T(a.Chosen && a.Ready ? "In use" : a.Ready ? "Use this" : "Link and use"); }
        McpOk = _server && ChosenId != "" && Linked(ChosenId); McpOff = !McpOk; var live = Live();
        McpTitle = Loc.T(!_server ? "MCP is not running" : McpOk ? "MCP connected" : "MCP not connected");
        McpDetail = !_server ? Loc.T("DevLens.Mcp.exe did not answer. Reinstall DevLens.") : !McpOk ? Loc.T("Press here and choose your AI") : ChosenName + (live.Count > 0 ? " · " + string.Format(Loc.T("in use now by {0}"), string.Join(", ", live)) : " · " + Loc.T("ready"));
        OnPropertyChanged(nameof(AskLabel)); OnPropertyChanged(nameof(WriteLabel)); OnPropertyChanged(nameof(AskBinLabel)); OnPropertyChanged(nameof(ThemeLabel)); Builder.AiChanged();
    }
    string _answer = ""; [ObservableProperty] bool isAnswer; [ObservableProperty] FlowDirection answerFlow; partial void OnReportTextChanged(string value) { IsAnswer = value != "" && value == _answer; AnswerFlow = IsAnswer && Loc.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; }
    public string ThemeLabel => Loc.T(Theme.Dark ? "Light mode" : "Dark mode"); public string ThemeGlyph => Theme.Dark ? "\uE706" : "\uE708";
    [RelayCommand] public void ToggleTheme() { Theme.Set(!Theme.Dark, Application.Current.MainWindow); Loc.SaveTheme(); OnPropertyChanged(nameof(ThemeLabel)); OnPropertyChanged(nameof(ThemeGlyph)); foreach (var p in Projects) p.Update(p.P); Builder.Relabel(); }
    public record SkillRow(string Title, string Name, string Body); public List<SkillRow> SkillItems => DevLens.Core.SkillBook.All(App.DataDir).Select(s => new SkillRow(Loc.Arabic ? s.Ar : s.En, s.Name, s.Body)).ToList(); public string SkillsTitle => string.Format(Loc.T("{0} skills and {1} rules"), SkillItems.Count, DevLens.Core.SkillBook.Rules.Count);
    [RelayCommand] void OpenSkills()
    {
        var d = Path.Combine(App.DataDir, "skills"); Directory.CreateDirectory(d); var ex = Path.Combine(d, "example.md.txt"); if (!File.Exists(ex)) File.WriteAllText(ex, "# my-skill | What it does, in one line | وش تسوي في سطر\n1. First step.\n2. Second step.\n\nSave a copy as my-skill.md in this folder. Your AI will see it next time it connects.\n"); System.Diagnostics.Process.Start("explorer.exe", $"\"{d}\"");
    }
    [RelayCommand] void ToggleMcp() => McpOpen = !McpOpen;
    [RelayCommand] void ChooseAi(AiApp a)
    {
        bool link = !Linked(a.Id); if (link) { AddMcpTarget(a.Id); if (!Linked(a.Id)) { Status = ClaudeStatus; return; } }
        ChosenId = a.Id; try { File.WriteAllText(AiFile, a.Id); } catch (IOException) { } RefreshMcp(); McpOpen = false; Status = link ? string.Format(Loc.T("{0} is linked. Close it fully and open it again."), a.Name) : string.Format(Loc.T("You are now using {0}."), a.Name);
    }
    /// <summary>يسأل Claude مباشرة عبر MCP ويرجع جوابه، أو null إن لم ينجح.</summary>
    public async Task<string?> RunClaude(string prompt, IEnumerable<string> tools, CancellationToken ct)
    {
        int n = 0; Status = Loc.T("Claude is starting…"); var r = await ClaudeRunner.RunAsync(ClaudeExe!, McpExe, App.DataDir, prompt, tools, t => Application.Current.Dispatcher.Invoke(() => Status = string.Format(Loc.T(t switch { "build" => "Claude is looking at the merge… ({0})", "propose_edit" => "Claude is writing a change… ({0})", _ => "Claude is reading the code… ({0})" }), ++n)), ct);
        Cli.Log($"claude ok={r.Ok} tools={r.ToolCalls} {r.Seconds:F0}s {r.Text}"); if (r.Ok) return r.Text; Status = Loc.T("Claude could not finish:") + " " + r.Text.Split('\n')[0]; return null;
    }
}
