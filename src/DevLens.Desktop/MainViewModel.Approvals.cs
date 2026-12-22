using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevLens.Core;
using DevLens.MergeEngine;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DevLens.Desktop;

public record ApprovalItem(PendingEdit Edit, Project Project)
{
    public string Line => $"#{Edit.Id}  {Project.Name} / {Edit.Path}";
    public string Reason => Edit.Reason;
}

/// <summary>موافقات تعديلات MCP: لا يُكتب شيء إلا من هنا.</summary>
public partial class MainViewModel
{
    public ObservableCollection<ApprovalItem> Approvals { get; } = new();
    [ObservableProperty] ApprovalItem? selectedApproval; [ObservableProperty] string approvalDiff = "";
    string _shownHash = "";
    partial void OnSelectedApprovalChanged(ApprovalItem? value)
    {
        ApprovalDiff = ""; if (value == null) return;
        try
        {
            _shownHash = PendingEdit.HashOf(SafePaths.Inside(value.Project.RootPath, value.Edit.Path));
            var p = _sp.GetRequiredService<ModificationService>().Preview(value.Project, new[] { new EditProposal(value.Edit.Path, value.Edit.NewContent) })[0];
            ApprovalDiff = $"{(p.IsNew ? "NEW FILE" : "MODIFIED")}  +{p.Added} −{p.Removed}\n{(_shownHash != value.Edit.BaseHash ? "⚠ The file changed after this was proposed. Approving is blocked.\n" : "")}\n{p.Unified}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { ApprovalDiff = "Cannot preview: " + ex.Message; }
    }
    [RelayCommand] async Task LoadApprovals()
    {
        await using var db = _db.Create();
        var projects = await db.Projects.AsNoTracking().ToDictionaryAsync(p => p.Id);
        var list = await db.PendingEdits.AsNoTracking().Where(e => e.Status == "pending").OrderBy(e => e.Id).ToListAsync();
        Approvals.Clear(); foreach (var e in list) if (projects.TryGetValue(e.ProjectId, out var p)) Approvals.Add(new ApprovalItem(e, p));
        SelectedApproval = Approvals.FirstOrDefault(); if (SelectedApproval == null) ApprovalDiff = "No proposed changes are waiting.";
    }
    async Task Mark(long id, string status)
    {
        await using var db = _db.Create(); var e = await db.PendingEdits.FindAsync(id); if (e != null) { e.Status = status; await db.SaveChangesAsync(); }
    }
    /// <summary>قد يضيف الذكاء تعديلاً على نفس الاقتراح بعد عرضه: لا نطبّق إلا ما رآه المستخدم.</summary>
    async Task<bool> SameAsShown(PendingEdit e) { await using var db = _db.Create(); var n = await db.PendingEdits.AsNoTracking().FirstOrDefaultAsync(x => x.Id == e.Id); return n is { Status: "pending" } && n.NewContent == e.NewContent; }
    [RelayCommand] async Task ApproveEdit()
    {
        var a = SelectedApproval; if (a == null) return;
        try
        {
            if (!await SameAsShown(a.Edit)) { await LoadApprovals(); Status = "The proposal changed after it was shown. Review it again."; return; }
            var current = PendingEdit.HashOf(SafePaths.Inside(a.Project.RootPath, a.Edit.Path));
            if (current != a.Edit.BaseHash || current != _shownHash) { await Mark(a.Edit.Id, "stale"); await LoadApprovals(); Status = "The file changed; the proposal was discarded."; return; }
            await _sp.GetRequiredService<ModificationService>().ApplyAsync(a.Project, new[] { new EditProposal(a.Edit.Path, a.Edit.NewContent) }, "MCP edit: " + a.Edit.Path);
            await Mark(a.Edit.Id, "applied"); await LoadApprovals(); Status = "Applied (backup kept; rollback from History).";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { Status = "Error: " + ex.Message; }
    }
    [RelayCommand] async Task RejectEdit() { if (SelectedApproval == null) return; await Mark(SelectedApproval.Edit.Id, "rejected"); await LoadApprovals(); Status = "Rejected."; }
    /// <summary>يعرض العدد والأسماء ويسأل مرة واحدة، ثم يطبّق كل اقتراح بنفس فحص التغيّر.</summary>
    [RelayCommand] async Task ApproveAll()
    {
        var a = SelectedApproval; if (a == null) return; var all = Approvals.Where(x => x.Project.Id == a.Project.Id).ToList(); if (System.Windows.MessageBox.Show(string.Format(Loc.T("Apply {0} edits to {1}? A backup of each file is kept."), all.Count, a.Project.Name) + "\n\n" + string.Join("\n", all.Take(15).Select(x => x.Edit.Path)) + (all.Count > 15 ? "\n…" : ""), "DevLens", System.Windows.MessageBoxButton.YesNo) != System.Windows.MessageBoxResult.Yes) return; int ok = 0, stale = 0;
        foreach (var x in all)
            try { if (!await SameAsShown(x.Edit)) { stale++; continue; } if (PendingEdit.HashOf(SafePaths.Inside(x.Project.RootPath, x.Edit.Path)) != x.Edit.BaseHash) { await Mark(x.Edit.Id, "stale"); stale++; continue; } await _sp.GetRequiredService<ModificationService>().ApplyAsync(x.Project, new[] { new EditProposal(x.Edit.Path, x.Edit.NewContent) }, "AI edit: " + x.Edit.Path); await Mark(x.Edit.Id, "applied"); ok++; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { Status = "Error: " + ex.Message; }
        await LoadApprovals(); Status = $"Applied {ok}, skipped {stale} because the file changed.";
    }
}
