using System.Windows;
using System.Windows.Controls;
using DevLens.Desktop;

namespace DevLens.Desktop;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel vm)
    {
        InitializeComponent(); DataContext = vm; SourceInitialized += (_, _) => Theme.TitleBar(this); Surface.Bind(vm.Tree); vm.GraphChanged += d => GraphView.Show(d); GraphView.Picked += m => vm.PickModule(m);
        Surface.MergeRequested += () => vm.SendSelectionToMergeCommand.Execute(null); Surface.DeleteRequested += () => vm.DeleteTreeCommand.Execute(null); vm.TreeFit += () => Surface.ResetView();
        Loaded += async (_, _) => { Loc.Apply(this); await vm.LoadAsync(); await vm.InitMcp(); if (Cli.LogDir == null) await vm.CatchUpAsync(); };
    }
    static ProjectItem? RowOf(object list, RoutedEventArgs e) => (e.OriginalSource as DependencyObject is { } d ? ItemsControl.ContainerFromElement((ItemsControl)list, d) as ListBoxItem : null)?.DataContext as ProjectItem;
    void ProjectClick(object s, System.Windows.Input.MouseButtonEventArgs e) { if (RowOf(s, e) is { } p) ProjectMenu(p).IsOpen = true; }
    // الزر الأيمن أو زر القائمة في لوحة المفاتيح
    void ProjectContext(object s, ContextMenuEventArgs e) { e.Handled = true; if ((RowOf(s, e) ?? ((ListBox)s).SelectedItem as ProjectItem) is { } p) ProjectMenu(p).IsOpen = true; }
    public ContextMenu ProjectMenu(ProjectItem p)
    {
        var vm = (MainViewModel)DataContext; vm.Selected = p; var m = new ContextMenu { FlowDirection = Loc.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        void Add(string icon, string text, Action act) { var i = new MenuItem { Header = Loc.T(text), Tag = icon }; i.Click += (_, _) => act(); m.Items.Add(i); }
        Add("\uE838", "Show file location", () => vm.ShowLocation(p)); Add("\uE943", "Open in VS Code", () => vm.OpenInCode(p.P.RootPath)); Add("\uE8C8", "Copy the path", () => vm.CopyPath(p)); m.Items.Add(new Separator());
        Add("\uE946", "Everything about it", () => vm.ShowDetails(p)); Add("\uE8A9", "Show its tree", async () => await vm.ShowInTree(p)); Add("\uE72C", "Update", () => vm.IndexCommand.Execute(null)); Add("\uE768", "Build it", async () => await vm.BuildProject(p)); m.Items.Add(new Separator());
        Add("\uE7B8", p.P.IsArchived ? "Restore" : "Archive", () => vm.ArchiveCommand.Execute(null)); Add("\uE74D", "Remove from DevLens", () => vm.RemoveCommand.Execute(null)); return m;
    }
    async void OnDrop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) foreach (var p in paths) { var vm = (MainViewModel)DataContext; if (vm.Section == "New" && System.IO.Directory.Exists(p)) await vm.Builder.AddPathAsync(p); else await vm.ImportPathAsync(p); }
    }
    void OnKey(object s, System.Windows.Input.KeyEventArgs e)
    {
        var vm = (MainViewModel)DataContext; if (vm.Section != "Tree" || System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;
        if (e.Key == System.Windows.Input.Key.Delete) { vm.DeleteTreeCommand.Execute(null); e.Handled = true; }
        else if (e.Key == System.Windows.Input.Key.Z && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control) { vm.BackTreeCommand.Execute(null); e.Handled = true; }
    }
    // قائمة المشاريع داخل صفحة تمرّر: نمرّر العجلة للصفحة
    void PassWheel(object s, System.Windows.Input.MouseWheelEventArgs e) { if (e.Handled) return; e.Handled = true; ((UIElement)((FrameworkElement)s).Parent).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent }); }
    void ZoomIn(object s, RoutedEventArgs e) => Surface.ZoomBy(1.2);
    void ZoomOut(object s, RoutedEventArgs e) => Surface.ZoomBy(1 / 1.2);
    void ResetView(object s, RoutedEventArgs e) => Surface.ResetView();
}
