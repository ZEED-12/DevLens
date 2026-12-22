using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevLens.AI;
using DevLens.CodeIntelligence;
using DevLens.Core;
using DevLens.Database;
using DevLens.MergeEngine;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace DevLens.Desktop;

/// <summary>عقدة شجرة بمربع اختيار. الأبناء يُبنون عند الفتح فقط (يتحمل مشاريع بمئات آلاف الملفات).</summary>
public partial class PickNode : ObservableObject
{
    static readonly PickNode Stub = new("", "", false, null, null!, null!);
    readonly Dictionary<string, List<(string Name, bool Dir)>> _map; readonly Action _changed; bool _loaded;
    public string Name { get; } public string Path { get; } public bool IsDir { get; } public PickNode? Parent { get; }
    public ObservableCollection<PickNode> Children { get; } = new();
    [ObservableProperty] bool expanded; bool? _checked = false;
    public PickNode(string name, string path, bool dir, PickNode? parent, Dictionary<string, List<(string, bool)>> map, Action changed) { Name = name; Path = path; IsDir = dir; Parent = parent; _map = map; _changed = changed; if (dir) Children.Add(Stub); }
    partial void OnExpandedChanged(bool value) { if (value) Load(); }
    void Load() { if (_loaded || !IsDir) return; _loaded = true; Children.Clear(); if (_map.TryGetValue(Path, out var l)) foreach (var (n, d) in l) Children.Add(new PickNode(n, Path == "" ? n : Path + "/" + n, d, this, _map, _changed) { _checked = _checked == true }); }
    public bool? Checked { get => _checked; set { Set(value ?? false); for (var p = Parent; p != null; p = p.Parent) p.Sum(); _changed(); } }
    void Set(bool v) { _checked = v; OnPropertyChanged(nameof(Checked)); if (_loaded) foreach (var c in Children) c.Set(v); }
    void Sum() { bool all = Children.All(c => c._checked == true), none = Children.All(c => c._checked == false); _checked = all ? true : none ? false : null; OnPropertyChanged(nameof(Checked)); }
    public void Collect(List<string> to) { if (_checked == true) to.Add(Path); else if (_checked == null) foreach (var c in Children) c.Collect(to); }
    /// <summary>يعيد اختياراً محفوظاً.</summary>
    public void Restore(IEnumerable<string> paths)
    {
        foreach (var p in paths) { var n = this; if (p != "") foreach (var part in p.Split('/')) { n.Load(); var c = n.Children.FirstOrDefault(x => x.Name == part); if (c == null) { n = null!; break; } n = c; } if (n == null) continue; n.Set(true); for (var q = n.Parent; q != null; q = q.Parent) q.Sum(); }
    }
    public static PickNode Build(string title, List<string> files, Action changed)
    {
        var dirs = new Dictionary<string, SortedSet<string>>(); var fl = new Dictionary<string, List<string>>();
        foreach (var f in files) { int i = f.LastIndexOf('/'); var d = i < 0 ? "" : f[..i]; if (!fl.TryGetValue(d, out var l)) { fl[d] = l = new(); for (var x = d; x != "";) { int k = x.LastIndexOf('/'); var up = k < 0 ? "" : x[..k]; if (!dirs.TryGetValue(up, out var s)) dirs[up] = s = new(StringComparer.OrdinalIgnoreCase); if (!s.Add(x[(k + 1)..])) break; x = up; } } l.Add(f[(i + 1)..]); }
        var map = dirs.Keys.Concat(fl.Keys).Distinct().ToDictionary(k => k, k => dirs.GetValueOrDefault(k, new()).Select(x => (x, true)).Concat(fl.GetValueOrDefault(k, new()).Select(x => (x, false))).ToList());
        return new PickNode(title, "", true, null, map, changed);
    }
}

public partial class SourceItem : ObservableObject
{
    public Project P { get; init; } = null!; public PickNode Root { get; init; } = null!; public PickNode[] Roots => new[] { Root }; [ObservableProperty] bool isBase; [ObservableProperty] bool open = true; public int FileCount { get; init; }
    public string Title => P.Name; public string Role => Loc.T(IsBase ? "Base project" : "Added project") + $" · {FileCount:N0} " + Loc.T("files"); partial void OnIsBaseChanged(bool value) => OnPropertyChanged(nameof(Role));
}

/// <summary>عقدة شجرة النتيجة، ملوّنة حسب ما سيحدث للملف.</summary>
public partial class ResNode : ObservableObject
{
    static readonly ResNode Stub = new(); static readonly Dictionary<string, (string Key, string En)> Look = new() { ["base"] = ("Dim", ""), ["add"] = ("Ok", "added"), ["dep"] = ("Teal", "needed by a part"), ["merged"] = ("Warn", "merged"), ["rewrite"] = ("Warn", "adjusted"), ["ai-add"] = ("Ai", "AI will write"), ["ai-mod"] = ("Ai", "AI will edit"), ["skip"] = ("Off", "left out") };
    readonly ComposeMap _m = null!; bool _loaded; public string Name { get; init; } = ""; public string Path { get; init; } = ""; public bool IsDir { get; init; } public string Action { get; init; } = "base"; public string Why { get; init; } = "";
    public ObservableCollection<ResNode> Children { get; } = new(); [ObservableProperty] bool expanded; partial void OnExpandedChanged(bool value) { if (value) Load(); }
    public Brush Color => (Brush)Application.Current.FindResource(Action == "base" ? "Fg" : Look[Action].Key); public string Badge { get; init; } = ""; public TextDecorationCollection? Deco => Action == "skip" ? TextDecorations.Strikethrough : null; public FlowDirection BadgeFlow => Loc.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; public FontWeight Weight => IsDir ? FontWeights.SemiBold : FontWeights.Normal;
    ResNode() { } ResNode(ComposeMap m) { _m = m; }
    void Load() { if (_loaded || !IsDir) return; _loaded = true; Children.Clear(); foreach (var c in _m.Kids(Path)) Children.Add(c); }
    public static ResNode Tree(string name, ComposePlan p) { var m = new ComposeMap(p); var r = new ResNode(m) { Name = name, IsDir = true, Badge = m.Badge("") }; r.Children.Add(Stub); r.Expanded = true; foreach (var c in r.Children.Where(c => c.IsDir && c.Badge != "").Take(6).ToList()) c.Expanded = true; return r; }

    sealed class ComposeMap
    {
        readonly Dictionary<string, SortedDictionary<string, ComposeItem?>> _kids = new(); readonly Dictionary<string, Dictionary<string, int>> _sum = new(); readonly Dictionary<string, string> _edit;
        public ComposeMap(ComposePlan p)
        {
            _edit = p.AiEdits.GroupBy(e => e.Path).ToDictionary(g => g.Key, g => string.Join(" · ", g.Select(e => e.Note)));
            foreach (var i in p.Items) { var act = Act(i); var path = i.Path; int k; bool leaf = true; while (true) { k = path.LastIndexOf('/'); var up = k < 0 ? "" : path[..k]; if (!_kids.TryGetValue(up, out var d)) _kids[up] = d = new(StringComparer.OrdinalIgnoreCase); d.TryAdd(path[(k + 1)..], leaf ? i : null); leaf = false; if (!_sum.TryGetValue(up, out var s)) _sum[up] = s = new(); s[act] = s.GetValueOrDefault(act) + 1; if (up == "") break; path = up; } }
        }
        string Act(ComposeItem i) => _edit.ContainsKey(i.Path) && i.Action != "skip" ? "ai-mod" : i.Action;
        public string Badge(string dir) => _sum.TryGetValue(dir, out var s) ? string.Join("  ", s.Where(x => x.Key != "base").Select(x => (x.Key == "skip" ? "−" : x.Key.StartsWith("ai") ? "✎" : "+") + x.Value + " " + Loc.T(Look[x.Key].En))) : "";
        public IEnumerable<ResNode> Kids(string dir)
        {
            if (!_kids.TryGetValue(dir, out var d)) yield break;
            foreach (var (n, i) in d.OrderBy(x => x.Value != null))
            {
                var path = dir == "" ? n : dir + "/" + n; if (i != null) { var a = Act(i); yield return new ResNode(this) { Name = n, Path = path, Action = a, Badge = Loc.T(Look[a].En), Why = _edit.GetValueOrDefault(i.Path, i.Why) }; continue; }
                var s = _sum[path]; var only = s.Count == 1 ? s.Keys.First() : "base"; var r = new ResNode(this) { Name = n, Path = path, IsDir = true, Action = only, Badge = Badge(path) }; r.Children.Add(Stub); yield return r;
            }
        }
    }
}

public partial class ChangeItem : ObservableObject
{
    public AiChange C { get; init; } = null!; public Action Changed { get; init; } = null!; [ObservableProperty] bool accepted = true; partial void OnAcceptedChanged(bool value) => Changed();
    public string Head => Loc.T(C.Action switch { "add" => "New file", "modify" => "Edit", "skip" => "Leave out", _ => "Note" }) + "  " + C.Path; public string Note => C.Note;
}
public partial class ChoiceItem : ObservableObject { public string Value { get; init; } = ""; public string Text { get; init; } = ""; public string Group { get; init; } = ""; public Action<string> Picked { get; init; } = null!; [ObservableProperty] bool on; partial void OnOnChanged(bool value) { if (value) Picked?.Invoke(Value); } }
public partial class QuestionItem : ObservableObject
{
    public BuildQuestion Q { get; private set; } = null!; public int No { get; init; } public string Text => $"{No}. {(Loc.Arabic ? Q.Ar : Q.En)}"; public List<ChoiceItem> Choices { get; private set; } = new(); public bool Free => Choices.Count == 0; readonly Action _c;
    public QuestionItem(BuildQuestion q, int no, Action c) { Q = q; No = no; _c = c; answer = q.Answer; Choices = q.Options.Select(o => new ChoiceItem { Value = o.Value, Text = q.Id == "entry" ? o.En.Replace(" (", " · ").Replace(")", "") : Loc.Arabic ? o.Ar : o.En, Group = q.Id, On = o.Value == q.Answer, Picked = v => Answer = v }).ToList(); }
    [ObservableProperty] string answer; partial void OnAnswerChanged(string value) { Q = Q with { Answer = value }; _c(); }
}
public record AiChoice(string Name, IReadOnlyList<ProviderItem> Items) { public override string ToString() => Name; }

/// <summary>«مشروع جديد»: ١ الأجزاء ← ٢ مراجعة التعديلات على الشجرة ← ٣ عشرة أسئلة ← ٤ البناء.</summary>
public partial class BuilderVm : ObservableObject
{
    readonly MainViewModel _m; readonly IServiceProvider _sp; readonly IDbFactory _db; readonly Composer _c; readonly DispatcherTimer _poll, _wait; CancellationTokenSource? _cts; BuildSession _s = new(); DateTime _stamp; ComposePlan _plan = new(); bool _loading; Task _last = Task.CompletedTask;
    public BuilderVm(MainViewModel m, IServiceProvider sp)
    {
        _m = m; _sp = sp; _db = sp.GetRequiredService<IDbFactory>(); _c = sp.GetRequiredService<Composer>();
        _wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) }; _wait.Tick += (_, _) => { _wait.Stop(); _last = Replan(); };
        _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; _poll.Tick += async (_, _) => await PollAsync();
    }
    public ObservableCollection<SourceItem> Sources { get; } = new(); public ObservableCollection<ProjectItem> Available { get; } = new(); public ObservableCollection<ResNode> Result { get; } = new(); public ObservableCollection<ChangeItem> Changes { get; } = new(); public ObservableCollection<QuestionItem> Questions { get; } = new(); public ObservableCollection<AiChoice> Ais { get; } = new();
    [ObservableProperty] int step = 1; [ObservableProperty] string name = ""; [ObservableProperty] string idea = ""; [ObservableProperty] ProjectItem? toAdd; [ObservableProperty] string summary = ""; [ObservableProperty] string risks = ""; [ObservableProperty] string aiNote = ""; [ObservableProperty] AiChoice? ai; [ObservableProperty] bool consent; [ObservableProperty] string outgoing = ""; [ObservableProperty] string output = ""; [ObservableProperty] string outcome = ""; [ObservableProperty] bool built; [ObservableProperty] string answered = ""; [ObservableProperty] bool planning;
    public bool S1 => Step == 1; public bool S2 => Step == 2; public bool S3 => Step == 3; public bool S4 => Step == 4; public bool CanNext => _plan.Blocker == null && Sources.Count > 0 && _plan.Items.Count > 0; public bool Empty => Sources.Count == 0; public bool HasAi => Ais.Count > 0; public bool NotBuilt => !Built;
    public string NextLabel => Loc.T(Step == 2 ? "I approve" : "Next"); public bool ShowNext => Step < 4;
    public void Relabel() { foreach (var s in Sources) { s.IsBase = !s.IsBase; s.IsBase = !s.IsBase; } OnPropertyChanged(nameof(NextLabel)); OnPropertyChanged(nameof(AddLabel)); if (Questions.Count > 0 && Step == 3) MakeQuestions(); Touch(); }
    public string AddLabel => Loc.T(Sources.Count == 0 ? "① Pick the first project" : "＋ Add another project");
    partial void OnStepChanged(int value) { foreach (var p in new[] { nameof(S1), nameof(S2), nameof(S3), nameof(S4), nameof(NextLabel), nameof(ShowNext) }) OnPropertyChanged(p); if (value == 2) Outgoing = Payload(); if (value == 4) Output = SuggestOutput(); }
    partial void OnBuiltChanged(bool value) => OnPropertyChanged(nameof(NotBuilt));
    partial void OnNameChanged(string value) => Touch(); partial void OnIdeaChanged(string value) => Touch();
    partial void OnToAddChanged(ProjectItem? value) { if (value != null && !_loading) { var v = value; Application.Current.Dispatcher.BeginInvoke(async () => { ToAdd = null; await AddAsync(v.P); }); } }
    void Touch() { if (_loading) return; _wait.Stop(); _wait.Start(); }
    /// <summary>ينتظر آخر حساب للشجرة (للاختبار الآلي).</summary>
    public async Task SettleAsync() { if (_wait.IsEnabled) { _wait.Stop(); _last = Replan(); } await _last; }

    public async Task EnterAsync()
    {
        await RefreshLists(); _poll.Start(); if (Sources.Count > 0 || Built) return;
        await using var db = _db.Create(); var s = await db.Builds.AsNoTracking().Where(b => b.Status != "built").OrderByDescending(b => b.UpdatedUtc).FirstOrDefaultAsync(); if (s == null || s.PartsJson == "[]") return;
        _loading = true; _s = s; _stamp = s.UpdatedUtc; Name = s.Name; Idea = s.Idea; var ps = await db.Projects.AsNoTracking().ToDictionaryAsync(p => p.Id);
        foreach (var part in JsonSerializer.Deserialize<List<BuildPart>>(s.PartsJson)!) if (ps.TryGetValue(part.ProjectId, out var p) && Directory.Exists(p.RootPath)) { var it = await MakeAsync(p); it.Root.Restore(part.Paths); it.Root.Expanded = true; Sources.Add(it); }
        LoadAi(s); _loading = false; await Changed(); _last = Replan(); await _last; if (s.Status is "review" or "questions" or "ready") Step = 2;
    }
    public void Leave() => _poll.Stop();
    async Task RefreshLists()
    {
        Available.Clear(); foreach (var p in _m.Projects.Where(p => !p.P.IsArchived && Sources.All(s => s.P.Id != p.P.Id))) Available.Add(p);
        var l = (await _sp.GetRequiredService<AiHub>().ProvidersAsync()).Select(x => new ProviderItem { Rec = x.Rec, Provider = x.Provider }).ToList(); var keep = Ai?.Name; Ais.Clear(); if (l.Count > 1) Ais.Add(new(Loc.T("All my models together"), l)); foreach (var p in l) Ais.Add(new(p.Rec.Name, new[] { p })); Ai = Ais.FirstOrDefault(a => a.Name == keep) ?? Ais.FirstOrDefault(); OnPropertyChanged(nameof(HasAi));
    }
    async Task<SourceItem> MakeAsync(Project p) { var files = await Task.Run(() => Composer.ListFiles(p.RootPath)); return new SourceItem { P = p, FileCount = files.Count, Root = PickNode.Build(p.Name, files, Touch), IsBase = Sources.Count == 0 }; }
    async Task Changed() { if (Sources.Count > 0) Sources[0].IsBase = true; OnPropertyChanged(nameof(AddLabel)); OnPropertyChanged(nameof(Empty)); await RefreshLists(); }

    public async Task AddAsync(Project p)
    {
        if (Sources.Any(s => s.P.Id == p.Id)) return; if (!Directory.Exists(p.RootPath)) { _m.Status = "Folder not found: " + p.RootPath; return; }
        if (p.Status == IndexStatus.NotIndexed) await _m.IndexProjectAsync(p.Id);
        var s = await MakeAsync(p); bool first = Sources.Count == 0; s.Root.Expanded = true; Sources.Add(s); if (first) { _loading = true; if (Name == "") Name = p.Name + " New"; _loading = false; s.Open = false; s.Root.Checked = true; } await Changed(); Touch();
    }
    [RelayCommand] async Task AddFolder() { var d = new OpenFolderDialog { Title = Loc.T("Select a project folder") }; if (d.ShowDialog() == true) await AddPathAsync(d.FolderName); }
    [RelayCommand] async Task AddUrl() { if (_m.GitHubUrl.Trim() == "") { _m.Status = "Paste a repository link first."; return; } var r = await _m.CloneCoreAsync(); if (r != null) await AddAsync(r); }
    public async Task AddPathAsync(string path) { var p = await _m.ImportCoreAsync(path); if (p != null) await AddAsync(p); }
    [RelayCommand] async Task RemoveSource(SourceItem s) { Sources.Remove(s); await Changed(); Touch(); }
    [RelayCommand] void MakeBase(SourceItem s) { int i = Sources.IndexOf(s); if (i <= 0) return; Sources[0].IsBase = false; Sources.Move(i, 0); s.IsBase = true; Touch(); }

    ComposeOptions Opt() => ComposeOptions.From(Questions.Select(q => q.Q));
    List<BuildPart> Parts() => Sources.Select(s => { var l = new List<string>(); s.Root.Collect(l); return new BuildPart(s.P.Id, l); }).Where(p => p.Paths.Count > 0).ToList();
    async Task Replan()
    {
        _cts?.Cancel(); var cts = _cts = new CancellationTokenSource(); Planning = true; var parts = Parts(); var ai = Changes.Where(c => c.Accepted).Select(c => c.C).ToList(); var o = Opt();
        try
        {
            var plan = parts.Count == 0 ? new ComposePlan { Blocker = "Pick a first project." } : await Task.Run(() => _c.PlanAsync(parts, o, ai, cts.Token), cts.Token); if (cts.IsCancellationRequested) return; _plan = plan;
            Result.Clear(); if (plan.Blocker == null) Result.Add(ResNode.Tree(Name == "" ? "…" : Name, plan));
            Summary = plan.Blocker != null ? Loc.Dyn(plan.Blocker) : string.Format(Loc.T("{0} files: {1} from the base · {2} added · {3} merged or adjusted · {4} left out"), plan.Written.Count(), plan.Count("base"), plan.Count("add", "dep"), plan.Count("merged", "rewrite"), plan.Count("skip"));
            Risks = string.Join("\n", plan.Risks.Concat(plan.Unresolved.Select(u => Loc.T("Not found in the sources: ") + u)).Distinct().Take(14).Select(r => "• " + Loc.Dyn(r))); if (Step == 2) Outgoing = Payload(); await SaveAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { Summary = e.Message; _plan = new() { Blocker = e.Message }; }
        finally { if (_cts == cts) { Planning = false; OnPropertyChanged(nameof(CanNext)); NextCommand.NotifyCanExecuteChanged(); } }
    }
    async Task SaveAsync()
    {
        if (Built || Sources.Count == 0) return; await using var db = _db.Create(); var s = _s.Id == 0 ? null : await db.Builds.FindAsync(_s.Id); if (s == null) { s = new BuildSession(); db.Builds.Add(s); }
        if (_s.Id != 0 && s.UpdatedUtc != _stamp) { LoadAi(s); } // وصل اقتراح من MCP: لا نكتب فوقه
        s.Name = Name; s.Idea = Idea; s.PartsJson = JsonSerializer.Serialize(Parts()); s.QuestionsJson = JsonSerializer.Serialize(Questions.Select(q => q.Q)); s.ChangesJson = JsonSerializer.Serialize(Changes.Where(c => c.Accepted).Select(c => c.C)); s.Status = Step switch { 1 => "picking", 2 => "review", 3 => "questions", _ => "ready" }; s.UpdatedUtc = DateTime.UtcNow; await db.SaveChangesAsync(); _s = s; _stamp = s.UpdatedUtc;
    }
    void LoadAi(BuildSession s) { Changes.Clear(); foreach (var c in JsonSerializer.Deserialize<List<AiChange>>(s.ChangesJson)!) Changes.Add(new ChangeItem { C = c, Changed = Touch }); AiNote = s.AiNote; _s.AiQuestionsJson = s.AiQuestionsJson; }
    async Task PollAsync() { if (_s.Id == 0 || Built || Step > 2 || Planning) return; await using var db = _db.Create(); var s = await db.Builds.AsNoTracking().FirstOrDefaultAsync(b => b.Id == _s.Id); if (s == null || s.UpdatedUtc == _stamp) return; _stamp = s.UpdatedUtc; LoadAi(s); _m.Status = "New suggestions arrived from your AI."; _last = Replan(); await _last; }

    [RelayCommand(CanExecute = nameof(CanNext))] async Task Next()
    {
        await SettleAsync(); if (!CanNext) return; if (Step == 2) MakeQuestions(); if (Step == 3) { int left = Questions.Count(q => q.Answer.Trim() == ""); if (left > 0) { Answered = string.Format(Loc.T("{0} questions still need an answer. Answer them, or let DevLens choose."), left); return; } }
        if (Step < 4) Step++; _last = Replan(); await _last;
    }
    [RelayCommand] async Task Back() { if (Step > 1 && !Built) { Step--; await SaveAsync(); } }
    void MakeQuestions()
    {
        var old = Questions.Select(q => q.Q).ToList(); var ai = JsonSerializer.Deserialize<List<string>>(_s.AiQuestionsJson)!; var l = Composer.Questions(_plan, ai, old); Questions.Clear(); int n = 1;
        foreach (var q in l) Questions.Add(new QuestionItem(q.Id == "idea" && q.Answer == "" ? q with { Answer = Idea } : q, n++, () => { Answered = string.Format(Loc.T("{0} of 10 answered"), Questions.Count(x => x.Answer.Trim() != "")); Touch(); })); Answered = string.Format(Loc.T("{0} of 10 answered"), Questions.Count(x => x.Answer.Trim() != ""));
    }
    [RelayCommand] void FillRest() { var t = Loc.T("Decide what is best"); foreach (var q in Questions.Where(q => q.Answer.Trim() == "")) q.Answer = q.Free ? t : q.Q.Options[0].Value; }

    // ---------- الذكاء الاصطناعي ----------
    string Payload()
    {
        var s = new StringBuilder($"New project \"{Name}\". Idea: {Idea}\nParts: {string.Join(" + ", Sources.Select(x => x.P.Name))}\n{_plan.Count("base")} base files, {_plan.Count("add", "dep")} added.\nBase folders: {string.Join(", ", _plan.Items.Where(i => i.Action == "base" && i.Path.Contains('/')).Select(i => i.Path[..i.Path.IndexOf('/')]).Distinct().Take(20))}\nBase files: {string.Join(", ", _plan.Items.Where(i => i.Action == "base" && LanguageDetector.IsCode(LanguageDetector.Detect(i.Path))).Take(40).Select(i => i.Path))}\nAdded:\n");
        foreach (var i in _plan.Items.Where(i => i.Action is "add" or "dep" or "merged" or "rewrite").Take(80)) s.AppendLine($"- {i.Path} [{i.Action}] {i.Why}"); foreach (var r in _plan.Risks.Take(12)) s.AppendLine("! " + r); return Secrets.Redact(s.ToString());
    }
    [RelayCommand] Task AskAi() => _m.RunBusy("Your AI is reviewing the merge…", async ct =>
    {
        if (Ai == null) { _m.Status = "No provider selected."; return; } if (!Consent) { _m.Status = "Tick the consent box: you must approve what is sent."; return; } var hub = _sp.GetRequiredService<AiHub>(); var lang = Loc.Arabic ? "Arabic" : "English";
        var q = $"Review how these parts will be joined into one working project. Reply with ONLY this JSON: {{\"note\":\"2 sentences\",\"changes\":[{{\"path\":\"relative/path\",\"action\":\"add|modify|skip|note\",\"note\":\"why, short\"}}],\"questions\":[\"up to 5 questions about the idea or the merge\"]}}. Write note and questions in {lang}. Suggest only changes that are really needed."; var ctx = Outgoing;
        var res = await Task.WhenAll(Ai.Items.Select(async p => { try { return (p.Rec.Name, A: await hub.AskAsync(p.Provider, q, ctx, true, ct), E: ""); } catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { return (p.Rec.Name, A: "", E: e.Message); } }));
        var notes = new List<string>(); var qs = new List<string>(); int n = 0; foreach (var (who, a, err) in res)
        {
            if (err != "") { notes.Add($"{who}: ✘ {err}"); continue; } if (Parse(a) is not { } r) { notes.Add($"{who}: {Loc.T("answered in a form that could not be read")}"); continue; } notes.Add((res.Length > 1 ? who + ": " : "") + r.Note); qs.AddRange(r.Qs);
            foreach (var c in r.Ch) if (Changes.All(x => x.C.Path != c.Path || x.C.Action != c.Action)) { Changes.Add(new ChangeItem { C = c, Changed = Touch }); n++; }
        }
        AiNote = string.Join("\n", notes); _s.AiQuestionsJson = JsonSerializer.Serialize(qs.Distinct().Take(8)); _s.AiNote = AiNote; await using (var db = _db.Create()) { var s = await db.Builds.FindAsync(_s.Id); if (s != null) { s.AiQuestionsJson = _s.AiQuestionsJson; s.AiNote = AiNote; await db.SaveChangesAsync(); } } _last = Replan(); await _last; _m.Status = $"{n} suggestion(s) marked on the tree. Untick what you do not want.";
    });
    public static (string Note, List<AiChange> Ch, List<string> Qs)? Parse(string a)
    {
        int i = a.IndexOf('{'), j = a.LastIndexOf('}'); if (i < 0 || j <= i) return null;
        try
        {
            var r = JsonDocument.Parse(a[i..(j + 1)], new JsonDocumentOptions { AllowTrailingCommas = true }).RootElement; static string S(JsonElement e, string k, int max) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString()! is var t && t.Length > max ? t[..max] : t) : "";
            var ch = r.TryGetProperty("changes", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().Take(60).Select(x => new AiChange(S(x, "path", 300).Replace('\\', '/').TrimStart('/'), S(x, "action", 10).ToLowerInvariant(), S(x, "note", 200))).Where(x => x.Path != "" && !x.Path.Contains("..") && !x.Path.Contains(':') && x.Action is "add" or "modify" or "skip" or "note").ToList() : new();
            var q = r.TryGetProperty("questions", out var qq) && qq.ValueKind == JsonValueKind.Array ? qq.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length is > 0 and < 300).Take(8).ToList() : new(); return (S(r, "note", 1500), ch, q);
        }
        catch (JsonException) { return null; }
    }
    void Hand(string prompt)
    {
        Clipboard.SetText(prompt); try { Process.Start(new ProcessStartInfo("claude://claude.ai/new?q=" + Uri.EscapeDataString(prompt)) { UseShellExecute = true }); _m.Status = "The request is copied. Paste it into Claude (Ctrl+V) if the box is empty."; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { _m.Status = "The request is copied. Paste it into any AI connected to DevLens."; }
    }
    public string AskLabel => _m.AskLabel; public string WriteLabel => _m.WriteLabel; public string AiHint => Loc.T(_m.Direct ? "It reads your parts through MCP and answers here. Uses your Claude account." : "It opens your AI with the request copied: paste it and send."); public void AiChanged() { OnPropertyChanged(nameof(AskLabel)); OnPropertyChanged(nameof(WriteLabel)); OnPropertyChanged(nameof(AiHint)); }
    [RelayCommand] public async Task AskClaude()
    {
        await SettleAsync(); await SaveAsync(); var q = Loc.Arabic ? $"استخدم أداة devlens_build من DevLens: اقرأ المشروع الجديد رقم {_s.Id} «{Name}»، وراجع كيف بتندمج الأجزاء، ثم أرسل بنفس الأداة: changes (التعديلات اللازمة فعلاً) وquestions (حتى 5 أسئلة قصيرة بالعربي عن الفكرة أو طريقة الدمج) وnote. لا تكتب كود الحين." : $"Use DevLens devlens_build to read new project #{_s.Id} \"{Name}\", review how the parts join, then send back with the same tool: changes (only what is needed), questions (up to 5 short ones) and note. Do not write code yet.";
        if (!_m.Direct) { Hand(q); return; } await _m.RunBusy("Claude is starting…", async ct => { if (await _m.RunClaude(q + SkillBook.Attach("merge-review"), ClaudeRunner.Read, ct) == null) return; await PollAsync(); await SettleAsync(); _m.Status = string.Format(Loc.T("{0} suggestion(s) marked on the tree. Untick what you do not want."), Changes.Count); });
    }

    // ---------- البناء ----------
    string SuggestOutput() { var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DevLens Projects"); var n = string.Concat((Name.Trim() == "" ? "New project" : Name.Trim()).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' '); var d = Path.Combine(root, n); for (int i = 2; Directory.Exists(d); i++) d = Path.Combine(root, $"{n} {i}"); return d; }
    [RelayCommand] void PickOutput() { var d = new OpenFolderDialog { Title = Loc.T("Where should the new project be created?") }; if (d.ShowDialog() == true) Output = Path.Combine(d.FolderName, Path.GetFileName(Output)); }
    Project? _new;
    [RelayCommand] public Task Build() => _m.RunBusy("Building the new project…", async ct =>
    {
        await SettleAsync(); if (_plan.Blocker != null) { _m.Status = _plan.Blocker; return; } var qs = Questions.Select(q => q.Q).ToList(); var dir = Output.Trim(); Directory.CreateDirectory(Path.GetDirectoryName(dir) ?? dir);
        var (files, _) = await _c.BuildAsync(_plan, dir, Name, Idea, qs, new Progress<(int, int)>(p => { _m.ProgressMax = p.Item2; _m.ProgressValue = p.Item1; }), ct); var p = await _m.ImportCoreAsync(dir, true); _new = p; if (p != null && p.Name != Name) { await using var d1 = _db.Create(); var e = await d1.Projects.FindAsync(p.Id); if (e != null && !await d1.Projects.AnyAsync(x => x.Name == Name)) { e.Name = Name; await d1.SaveChangesAsync(); } await _m.LoadAsync(); }
        var v = await MergeExecutor.ValidateAsync(dir, ct); await using (var db = _db.Create()) { var s = await db.Builds.FindAsync(_s.Id); if (s != null) { s.Status = "built"; s.Output = dir; s.QuestionsJson = JsonSerializer.Serialize(qs); s.UpdatedUtc = DateTime.UtcNow; await db.SaveChangesAsync(); } } Built = true;
        int todo = _plan.AiEdits.Count + _plan.Count("ai-add"); Outcome = string.Format(Loc.T("✔ Built: {0} files. Your original projects were not touched."), files) + "\n" + dir + "\n\n" + (v.Ok ? Loc.T("Syntax check passed.") : Loc.T("Syntax check found problems:")) + (v.Ok ? "" : "\n" + string.Join("\n", v.Messages.Take(12))) + "\n\n" + string.Format(Loc.T("{0} change(s) are left for the AI to write. Start it below; each edit waits for your approval."), todo); _m.Status = "The new project is ready.";
    });
    /// <summary>البناء الفعلي يشغّل سكربتات المشروع، فلا يتم إلا بموافقة صريحة.</summary>
    [RelayCommand] async Task RealBuild()
    {
        if (MessageBox.Show(Loc.T("A real build runs build scripts from these projects on your computer. Continue only if you trust them."), "DevLens", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await _m.RunBusy("Running a real build…", async ct => { var v = await MergeExecutor.ValidateAsync(Output, ct, true); Outcome = (v.Ok ? "✔ " : "✘ ") + string.Join("\n", v.Messages.Take(25)) + "\n\n" + Output; _m.Status = v.Ok ? "The build succeeded." : "The build failed. Ask your AI to fix it."; });
    }
    [RelayCommand] void OpenOutput() { if (Directory.Exists(Output)) Process.Start("explorer.exe", $"\"{Output}\""); }
    [RelayCommand] async Task ShowTree() { if (_new == null) return; _m.Section = "Tree"; await _m.Tree.AddProjectAsync(_new); }
    [RelayCommand] public async Task StartClaude()
    {
        var q = Loc.Arabic ? $"المشروع «{Name}» انبنى في DevLens. اقرأ DEVLENS_BUILD.md بأداة devlens_read (project: {Name})، ثم نفّذ الباقي خطوة خطوة: اقرأ الدوال اللازمة فقط، وأرسل كل تعديل بأداة devlens_propose_edit عشان أوافق عليه." : $"Project \"{Name}\" was built in DevLens. Read DEVLENS_BUILD.md with devlens_read (project: {Name}), then do what is left step by step: read only the symbols you need and send every edit with devlens_propose_edit for my approval.";
        if (!_m.Direct) { Hand(q); return; } await _m.RunBusy("Claude is starting…", async ct => { var a = await _m.RunClaude(q + SkillBook.Attach("merge-write"), ClaudeRunner.Read.Append("propose_edit"), ct); if (a == null) return; Outcome += "\n\nClaude: " + a; await _m.LoadApprovalsCommand.ExecuteAsync(null); _m.Status = string.Format(Loc.T("{0} edit(s) are waiting for your approval."), _m.Approvals.Count); if (_m.Approvals.Count > 0) _m.Section = "Approvals"; });
    }
    /// <summary>المزوّد (أو كلهم) يكتب التعديلات، وكلها تنتظر في «الموافقات».</summary>
    [RelayCommand] Task StartAi() => _m.RunBusy("Your AI is writing the changes…", async ct =>
    {
        if (_new == null || Ai == null) { _m.Status = "No provider selected."; return; } if (!Consent) { _m.Status = "Tick the consent box: you must approve what is sent."; return; } var hub = _sp.GetRequiredService<AiHub>(); var sb = new StringBuilder(File.ReadAllText(Path.Combine(Output, "DEVLENS_BUILD.md")));
        foreach (var e in _plan.AiEdits.Take(12)) { var f = SafePaths.Inside(Output, e.Path); if (File.Exists(f) && new FileInfo(f).Length < 60_000) sb.Append($"\n\n## {e.Path}\n{File.ReadAllText(f)}"); } var pk = await _sp.GetRequiredService<ContextBuilder>().BuildAsync(Idea + " " + string.Join(" ", _plan.AiEdits.Select(e => e.Note)), new[] { _new.Id }, 4000, null, ct, true); sb.Append("\n\n# Related code\n" + pk.Rendered); var ctx = Secrets.Redact(sb.ToString()); int n = 0; var errs = new List<string>();
        foreach (var r in await Task.WhenAll(Ai.Items.Select(async p => { try { return (p.Rec.Name, A: await hub.AskAsync(p.Provider, "Write everything listed under 'Still to write' and what the answers require. Output full files only for files you create or change.", ctx, true, ct), E: ""); } catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { return (p.Rec.Name, A: "", E: e.Message); } })))
        {
            if (r.E != "") { errs.Add(r.Name + ": " + r.E); continue; } await using var db = _db.Create();
            foreach (var (path, content) in AiHub.ParseFileBlocks(r.A).Take(60)) { string full; try { full = SafePaths.Inside(Output, path); } catch (InvalidOperationException) { continue; } if (Secrets.IsSecretFile(path)) continue; db.PendingEdits.Add(new PendingEdit { ProjectId = _new.Id, Path = path.Replace('\\', '/'), NewContent = content, BaseHash = PendingEdit.HashOf(full), Reason = r.Name + " · " + Name }); n++; } await db.SaveChangesAsync();
        }
        if (errs.Count > 0) Outcome += "\n✘ " + string.Join("\n✘ ", errs); if (n > 0) _m.Section = "Approvals"; _m.Status = $"{n} edit(s) are waiting for your approval.";
    });
    [RelayCommand] async Task StartOver()
    {
        if (!Built && Sources.Count > 0 && Cli.LogDir == null && MessageBox.Show(Loc.T("Discard this draft and start again?"), "DevLens", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        if (!Built && _s.Id != 0) { await using var db = _db.Create(); var s = await db.Builds.FindAsync(_s.Id); if (s != null) { db.Builds.Remove(s); await db.SaveChangesAsync(); } }
        _loading = true; _s = new(); _plan = new(); _new = null; Sources.Clear(); Result.Clear(); Changes.Clear(); Questions.Clear(); Name = Idea = Summary = Risks = AiNote = Outcome = ""; Consent = false; Built = false; Step = 1; _loading = false; await Changed(); OnPropertyChanged(nameof(CanNext)); NextCommand.NotifyCanExecuteChanged();
    }
}
