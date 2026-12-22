using System.Windows;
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
    void OpenProject(object s, System.Windows.Input.MouseButtonEventArgs e) => ((MainViewModel)DataContext).Section = "Projects";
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
