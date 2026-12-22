using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevLens.CodeIntelligence;
using DevLens.Core;
using DevLens.Database;
using DevLens.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;

namespace DevLens.Desktop;

public partial class ProjectItem : ObservableObject
{
    public Project P { get; private set; }
    public ProjectItem(Project p) { P = p; }
    public void Update(Project p) { P = p; OnPropertyChanged(string.Empty); }
    public string Name => P.Name;
    public override string ToString() => P.Name;
    public string Subtitle => $"{P.Source} · {P.RootPath}";
    public string StatusText => (P.IsArchived ? "Archived · " : "") + P.Status switch
    {
        IndexStatus.NotIndexed => "Not indexed", IndexStatus.Indexing => "Indexing…", IndexStatus.Indexed => "Indexed", _ => "Failed"
    };
    public Brush StatusBrush => (Brush)Application.Current.FindResource(P.Status switch
    { IndexStatus.Indexed => "Ok", IndexStatus.Failed => "Warn", _ => "Dim" });
}

public partial class MainViewModel : ObservableObject
{
    readonly IDbFactory _db; readonly ProjectImporter _imp; readonly Indexer _idx; readonly ContextBuilder _ctx; readonly IServiceProvider _sp;
    readonly HashSet<string> _sent = new();
    CancellationTokenSource? _cts;
    ContextPackage? _last;

    public MainViewModel(IDbFactory db, ProjectImporter imp, Indexer idx, ContextBuilder ctx, IServiceProvider sp) { _db = db; _imp = imp; _idx = idx; _ctx = ctx; _sp = sp; InitExtras(); }

    public ObservableCollection<ProjectItem> Projects { get; } = new();
    [ObservableProperty] ProjectItem? selected;
    [ObservableProperty] string status = "Ready";
    [ObservableProperty] string gitHubUrl = "";
    [ObservableProperty] bool showArchived;
    [ObservableProperty] bool isBusy;
    [ObservableProperty] double progressValue;
    [ObservableProperty] double progressMax = 1;
    [ObservableProperty] string inspector = "Import a project to begin.";
    [ObservableProperty] string section = "Home";
    [ObservableProperty] string query = "";
    [ObservableProperty] string budgetText = ContextBuilder.DefaultBudget.ToString();
    [ObservableProperty] bool onlySelected;
    [ObservableProperty] string contextSummary = "No context retrieved yet.";
    [ObservableProperty] string contextText = "";

    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;
    partial void OnSectionChanged(string value) => _ = OnSectionEntered(value);
    [RelayCommand] void Go(string s) => Section = s;
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(BusyVisibility));
    partial void OnShowArchivedChanged(bool value) => _ = LoadAsync();
    partial void OnSelectedChanged(ProjectItem? value) => RenderInspector();

    public async Task LoadAsync()
    {
        var keep = Selected?.P.Id;
        await using var db = _db.Create();
        var list = await db.Projects.AsNoTracking().Where(p => ShowArchived || !p.IsArchived).OrderBy(p => p.Name).ToListAsync();
        Projects.Clear(); foreach (var p in list) Projects.Add(new ProjectItem(p));
        await RefreshHomeAsync();
        Selected = Projects.FirstOrDefault(x => x.P.Id == keep) ?? Projects.FirstOrDefault();
    }

    public Task RunBusy(string msg, Func<CancellationToken, Task> work) => Busy(msg, work);
    /// <summary>يستورد ويفهرس ويرجع المشروع (أو الموجود إن كان المجلد مضافاً).</summary>
    public async Task<Project?> ImportCoreAsync(string path, bool inside = false)
    {
        Project? res = null; async Task Work(CancellationToken ct)
        {
            await using (var db = _db.Create()) res = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.RootPath == path && !p.IsArchived, ct); if (res != null) return;
            var r = await _imp.ImportFolderAsync(path, ct); if (!r.Ok) { Status = "Import failed: " + r.Error; return; } await RunIndex(r.Project!.Id, ct); await LoadAsync(); res = Projects.FirstOrDefault(p => p.P.Id == r.Project!.Id)?.P ?? r.Project;
        }
        if (inside) await Work(_cts?.Token ?? default); else await Busy("Importing folder…", Work); return res;
    }
    public async Task<Project?> CloneCoreAsync() { Project? res = null; await Busy("Cloning repository…", async ct => { var r = await _imp.CloneGitHubAsync(GitHubUrl, ct); if (!r.Ok) { Status = "Import failed: " + r.Error; return; } await RunIndex(r.Project!.Id, ct); await LoadAsync(); res = r.Project; GitHubUrl = ""; Status = "Ready"; }); return res; }
    public Task IndexProjectAsync(Guid id) => Busy("Indexing…", async ct => { await RunIndex(id, ct); await Refresh(id); });
    async Task RunIndex(Guid id, CancellationToken ct) { var prog = new Progress<IndexProgress>(p => { Status = $"Indexing {(p.Total > 0 ? $"{p.Done}/{p.Total}" : "")}"; ProgressMax = Math.Max(1, p.Total); ProgressValue = p.Done; }); await Task.Run(() => _idx.IndexAsync(id, prog, ct), ct); }
    /// <summary>بعد تحديث DevLens قد يحتاج الفهرس إعادة قراءة: نسويها بهدوء عند الفتح.</summary>
    public async Task CatchUpAsync()
    {
        var todo = Projects.Where(p => p.P.Status == IndexStatus.NotIndexed && p.P.LastIndexedUtc != null && System.IO.Directory.Exists(p.P.RootPath)).Select(p => p.P.Id).ToList(); if (todo.Count == 0) return;
        await Busy("Updating the index for the new version…", async ct => { foreach (var id in todo) { await RunIndex(id, ct); await Refresh(id); } Status = "Ready"; await RefreshHomeAsync(); });
    }

    async Task Refresh(Guid id)
    {
        await using var db = _db.Create();
        var p = await db.Projects.AsNoTracking().FirstAsync(x => x.Id == id);
        Projects.FirstOrDefault(x => x.P.Id == id)?.Update(p);
        RenderInspector();
    }

    async Task Busy(string msg, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true; Status = msg; _cts = new CancellationTokenSource();
        try { await work(_cts.Token); }
        catch (OperationCanceledException) { Status = "Cancelled."; }
        catch (Exception ex) { Status = "Error: " + ex.Message; Cli.Log("ERR " + ex); if (Cli.LogDir == null) MessageBox.Show(ex.Message, "DevLens", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { IsBusy = false; ProgressValue = 0; }
    }

    [RelayCommand] void Cancel() => _cts?.Cancel();

    async Task AfterImport(ImportResult r)
    {
        if (!r.Ok) { Status = "Import failed: " + r.Error; MessageBox.Show(r.Error, "Import failed", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        await LoadAsync(); Selected = Projects.FirstOrDefault(x => x.P.Id == r.Project!.Id);
        try
        {
            var pid = r.Project!.Id; var prog = new Progress<IndexProgress>(p => { Status = $"Indexing {(p.Total > 0 ? $"{p.Done}/{p.Total}" : "")}"; ProgressMax = Math.Max(1, p.Total); ProgressValue = p.Done; });
            var run = await Task.Run(() => _idx.IndexAsync(pid, prog, _cts?.Token ?? default));
            await Refresh(pid); Selected = Projects.FirstOrDefault(x => x.P.Id == pid);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Status = "Imported, but indexing failed: " + ex.Message; return; }
        Status = $"Imported '{r.Project!.Name}'." + (r.Warnings.Count > 0 ? "  Warnings: " + string.Join(" | ", r.Warnings.Select(w => w.Message)) : "");
        if (r.Warnings.Count > 0) Inspector += "\n\n⚠ Import warnings:\n" + string.Join("\n", r.Warnings.Select(w => $"- {w.Message}"));
    }

    [RelayCommand] Task ImportFolder()
    {
        var d = new OpenFolderDialog { Title = "Select a project folder" };
        if (d.ShowDialog() != true) return Task.CompletedTask;
        return Busy("Importing folder…", async ct => await AfterImport(await _imp.ImportFolderAsync(d.FolderName, ct)));
    }
    [RelayCommand] Task ImportZip()
    {
        var d = new OpenFileDialog { Filter = "ZIP archive|*.zip", Title = "Select a ZIP archive" };
        if (d.ShowDialog() != true) return Task.CompletedTask;
        return Busy("Extracting archive…", async ct => await AfterImport(await _imp.ImportZipAsync(d.FileName, ct)));
    }
    [RelayCommand] Task Clone() => Busy("Cloning repository…", async ct => await AfterImport(await _imp.CloneGitHubAsync(GitHubUrl, ct)));

    [RelayCommand] Task Index() => IndexCore(false);
    [RelayCommand] Task ForceIndex() => IndexCore(true);
    Task IndexCore(bool force)
    {
        var item = Selected; if (item == null) return Task.CompletedTask;
        var id = item.P.Id;
        return Busy($"Indexing '{item.Name}'…", async ct =>
        {
            var prog = new Progress<IndexProgress>(p => { Status = $"{p.Phase} {(p.Total > 0 ? $"{p.Done}/{p.Total}" : "")}"; ProgressMax = Math.Max(1, p.Total); ProgressValue = p.Done; });
            var run = await Task.Run(() => _idx.IndexAsync(id, prog, ct, force), ct);
            Status = run.Error != null ? "Index failed: " + run.Error : $"Indexed: {run.FilesScanned} scanned, {run.FilesReindexed} re-indexed, {run.FilesRemoved} removed, {run.SymbolsFound} symbols.";
            await Refresh(id);
        });
    }

    [RelayCommand] async Task Archive()
    {
        if (Selected == null) return;
        await _imp.ArchiveAsync(Selected.P.Id, !Selected.P.IsArchived); await LoadAsync();
    }
    [RelayCommand] async Task Remove()
    {
        if (Selected == null) return;
        var msg = Selected.P.Source is ProjectSource.Zip or ProjectSource.GitHub
            ? "Remove this project and delete its extracted working copy inside DevLens?"
            : "Remove this project from DevLens? Your original folder will NOT be touched.";
        if (MessageBox.Show(msg, "Remove project", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _imp.RemoveAsync(Selected.P.Id); await LoadAsync();
    }

    [RelayCommand] Task Retrieve() => Busy("Retrieving context locally…", async ct =>
    {
        if (string.IsNullOrWhiteSpace(Query)) { Status = "Type a question first."; return; }
        if (!int.TryParse(BudgetText, out var budget) || budget < 200) budget = ContextBuilder.DefaultBudget;
        var ids = OnlySelected && Selected != null ? new[] { Selected.P.Id } : null;
        _last = await _ctx.BuildAsync(Query, ids, budget, _sent, ct);
        foreach (var c in _last.Chunks) _sent.Add(ContextBuilder.Key(c));
        ContextSummary = _last.Chunks.Count == 0
            ? "No relevant code found in the local index (or all matches were already sent). Make sure the project is indexed."
            : $"Files: {_last.FileCount}   Code sections: {_last.Chunks.Count}   Est. tokens: {_last.EstimatedTokens} / {_last.BudgetTokens}\nProjects: {string.Join(", ", _last.Projects)}\nModules: {string.Join(", ", _last.Chunks.Select(c => c.FilePath.Contains('/') ? c.FilePath[..c.FilePath.IndexOf('/')] : "(root)").Distinct())}"
              + (_last.Truncated ? "\n⚠ Some matches were dropped to fit the token budget." : "");
        ContextText = _last.Rendered; Status = "Context ready (not sent anywhere).";
    });
    [RelayCommand] void CopyContext() { if (_last != null && _last.Chunks.Count > 0) { Clipboard.SetText(_last.Rendered); Status = "Context copied to clipboard."; } }
    [RelayCommand] void ResetSent() { _sent.Clear(); Status = "Sent-chunk memory cleared."; }

    void RenderInspector()
    {
        var p = Selected?.P; Inspector = p == null ? "Import a project to begin." : Describe(p);
    }
    public static string Describe(Project p)
    {
        var sb = new StringBuilder();
        sb.AppendLine(p.Name).AppendLine(new string('─', 30));
        sb.AppendLine($"Source   : {p.Source}").AppendLine($"Path     : {p.RootPath}");
        if (p.GitRemote != null) sb.AppendLine($"Git      : {p.GitRemote} ({p.GitBranch})");
        sb.AppendLine($"Status   : {p.Status}" + (p.StatusMessage != null ? " — " + p.StatusMessage : ""));
        if (p.LastIndexedUtc != null) sb.AppendLine($"Indexed  : {p.LastIndexedUtc.Value.ToLocalTime():g}");
        if (p.SummaryJson != null)
        {
            var s = JsonSerializer.Deserialize<ProjectSummary>(p.SummaryJson)!;
            sb.AppendLine().AppendLine($"Files {s.FileCount} · Symbols {s.SymbolCount} (parser {s.ParserSymbols}, heuristic {s.HeuristicSymbols})");
            sb.AppendLine().AppendLine("Languages:"); foreach (var l in s.Languages) sb.AppendLine($"  {l.Key}: {l.Value} files, {s.LinesByLanguage[l.Key]} lines");
            if (s.Frameworks.Length > 0) sb.AppendLine().AppendLine("Frameworks: " + string.Join(", ", s.Frameworks));
            if (s.EntryPoints.Length > 0) { sb.AppendLine().AppendLine("Entry points:"); foreach (var e in s.EntryPoints) sb.AppendLine("  " + e); }
            sb.AppendLine().AppendLine("Modules:"); foreach (var m in s.Modules.Take(12)) sb.AppendLine($"  {m.Name}/  {m.Files} files, {m.Symbols} symbols" + (m.TopSymbols.Length > 0 ? "\n    " + string.Join(", ", m.TopSymbols.Take(5)) : ""));
            if (s.TopExternalDeps.Length > 0) sb.AppendLine().AppendLine("External deps: " + string.Join(", ", s.TopExternalDeps));
            if (s.DuplicateGroups.Length > 0) sb.AppendLine().AppendLine($"Identical-file groups: {s.DuplicateGroups.Length}");
            sb.AppendLine().AppendLine("Note: non-C# symbols are heuristic (regex), not full AST parses.");
        }
        else sb.AppendLine().AppendLine("Not indexed yet. Press 'Index / Re-index'.");
        return sb.ToString();
    }
}
