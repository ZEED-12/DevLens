using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DevLens.Core;
using DevLens.ProjectGraph;

namespace DevLens.Desktop;

/// <summary>سطح الرسم: عقد + حواف + اتصالات. تكبير/تحريك بالماوس. الرسم فقط للعقد المفتوحة (Virtualized by expansion).</summary>
public sealed class TreeSurface : Grid
{
    readonly Canvas _canvas = new() { Background = Brushes.Transparent };
    readonly ScaleTransform _scale = new(1, 1); readonly TranslateTransform _pan = new(30, 20);
    TreeController? _c; Point _last; bool _dragging; bool _moved;
    public event Action? MergeRequested; public event Action? DeleteRequested;
    public event Action<TreeNode?>? NodeClicked; public event Action<Connection?>? ConnectionClicked;
    public double Zoom => _scale.ScaleX;

    public TreeSurface()
    {
        FlowDirection = FlowDirection.LeftToRight; ClipToBounds = true; SetResourceReference(BackgroundProperty, "Panel"); Theme.Changed += Redraw;
        var g = new TransformGroup(); g.Children.Add(_scale); g.Children.Add(_pan); _canvas.RenderTransform = g;
        Children.Add(_canvas);
        MouseWheel += (s, e) =>
        {
            var p = e.GetPosition(this); double f = e.Delta > 0 ? 1.12 : 1 / 1.12; double ns = Math.Clamp(_scale.ScaleX * f, 0.2, 2.5); f = ns / _scale.ScaleX;
            _pan.X = p.X - (p.X - _pan.X) * f; _pan.Y = p.Y - (p.Y - _pan.Y) * f; _scale.ScaleX = _scale.ScaleY = ns;
        };
        MouseLeftButtonDown += (s, e) => { _dragging = true; _moved = false; _last = e.GetPosition(this); CaptureMouse(); };
        MouseMove += (s, e) => { if (!_dragging) return; var p = e.GetPosition(this); if ((p - _last).Length > 3) _moved = true; _pan.X += p.X - _last.X; _pan.Y += p.Y - _last.Y; _last = p; };
        MouseLeftButtonUp += (s, e) => { _dragging = false; ReleaseMouseCapture(); if (!_moved && e.OriginalSource == this || (!_moved && e.OriginalSource == _canvas)) { _c?.ClearSelection(); NodeClicked?.Invoke(null); } };
    }

    public void Bind(TreeController c) { _c = c; c.Changed += () => Dispatcher.Invoke(Redraw); Redraw(); }
    public void ZoomBy(double f) { double ns = Math.Clamp(_scale.ScaleX * f, 0.2, 2.5); _scale.ScaleX = _scale.ScaleY = ns; }
    public void ResetView()
    {
        UpdateLayout(); double vw = ActualWidth, vh = ActualHeight; if (vw < 50 || vh < 50 || _canvas.Width <= 0) { _scale.ScaleX = _scale.ScaleY = 1; _pan.X = 30; _pan.Y = 20; return; }
        double s = Math.Clamp(Math.Min((vw - 40) / _canvas.Width, (vh - 40) / _canvas.Height), 0.2, 1);
        _scale.ScaleX = _scale.ScaleY = s; _pan.X = 20; _pan.Y = Math.Max(10, (vh - _canvas.Height * s) / 2);
    }

    static Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
    public static Brush ConnBrush(ConnectionType t) => t switch
    {
        ConnectionType.Conflict => B("#FF5C5C"), ConnectionType.MergeCandidate => B("#F5A524"), ConnectionType.SharedModule => B("#2DD4BF"), ConnectionType.Dependency => B("#9AA4B2"),
        ConnectionType.Integration => B("#4C9AFF"), ConnectionType.Replacement => B("#E879F9"), ConnectionType.DataExchange => B("#5E9C00"), ConnectionType.ApiConnection => B("#38BDF8"), _ => Theme.Pick("#1D1D1F", "#F5F5F7")
    };
    static Brush Ink(NodeKind k) => k is NodeKind.Project or NodeKind.Type or NodeKind.Member or NodeKind.Packages or NodeKind.Package ? Brushes.White : Theme.Pick("#1D1D1F", "#F5F5F7");
    static Brush KindBrush(NodeKind k) => k switch { NodeKind.Project => B("#0068D6"), NodeKind.Folder => Theme.Pick("#DDEBFC", "#22384F"), NodeKind.File => Theme.Pick("#F1F1F4", "#2C2C32"), NodeKind.Type => B("#7446EC"), NodeKind.Member => B("#1B7F3B"), NodeKind.Packages or NodeKind.Package => B("#965300"), _ => Theme.Pick("#F1F1F4", "#2C2C32") };

    void Redraw()
    {
        if (_c == null) return; _canvas.Children.Clear();
        var (w, h) = _c.Model.Layout(); _canvas.Width = w; _canvas.Height = h;
        var vis = _c.Model.Visible().ToList(); var byId = vis.ToDictionary(n => n.Id);
        // حواف الشجرة
        foreach (var n in vis.Where(n => n.Expanded))
            foreach (var k in n.Children) AddCurve(n.X + n.W, n.Y + n.H / 2, k.X, k.Y + k.H / 2, Theme.Pick("#C3C6CE", "#4A4A54"), 1.4, null, null);
        // الاتصالات بين المشاريع/العقد
        foreach (var cn in _c.Connections)
        {
            var a = _c.Model.NearestVisible(cn.SourceProjectId, cn.SourcePath); var b = _c.Model.NearestVisible(cn.TargetProjectId, cn.TargetPath);
            if (a == null || b == null) continue;
            var dash = cn.Type is ConnectionType.Conflict or ConnectionType.Replacement ? new DoubleCollection { 4, 3 } : null;
            AddCurve(a.X + a.W, a.Y + a.H / 2, b.X + b.W, b.Y + b.H / 2, ConnBrush(cn.Type), _c.SelectedConnection?.Id == cn.Id ? 4 : 2.4, dash, cn, true);
        }
        foreach (var n in vis) AddNode(n);
    }

    void AddCurve(double x1, double y1, double x2, double y2, Brush stroke, double th, DoubleCollection? dash, Connection? cn, bool loop = false)
    {
        var f = new PathFigure { StartPoint = new Point(x1, y1) };
        double dx = loop ? 90 : Math.Max(40, Math.Abs(x2 - x1) / 2);
        f.Segments.Add(new BezierSegment(new Point(x1 + dx, y1), new Point(loop ? x2 + dx : x2 - dx, y2), new Point(x2, y2), true));
        var p = new System.Windows.Shapes.Path { Data = new PathGeometry(new[] { f }), Stroke = stroke, StrokeThickness = th, StrokeDashArray = dash, Opacity = cn == null ? 0.8 : 0.95, Cursor = cn != null ? Cursors.Hand : null };
        if (cn != null)
        {
            p.ToolTip = $"{cn.Type}: {cn.Label}"; p.MouseLeftButtonDown += (s, e) => { e.Handled = true; _c!.SelectedConnection = cn; _c.Selection.Clear(); ConnectionClicked?.Invoke(cn); Redraw(); };
            var hit = new System.Windows.Shapes.Path { Data = p.Data, Stroke = Brushes.Transparent, StrokeThickness = 14, Cursor = Cursors.Hand }; hit.MouseLeftButtonDown += (s, e) => { e.Handled = true; _c!.SelectedConnection = cn; _c.Selection.Clear(); ConnectionClicked?.Invoke(cn); Redraw(); };
            _canvas.Children.Add(p); _canvas.Children.Add(hit); return;
        }
        p.IsHitTestVisible = false; _canvas.Children.Add(p);
    }

    void AddNode(TreeNode n)
    {
        bool sel = _c!.Selection.Contains(n); bool hl = _c.Highlight.Contains(n.Id);
        var meta = _c.MetaOf(n);
        var label = meta?.Label ?? n.Label;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (n.HasChildren || n.Kind == NodeKind.More) sp.Children.Add(new TextBlock { Text = n.Expanded ? "▾ " : "▸ ", Foreground = Ink(n.Kind), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = (meta?.Bookmarked == true ? "★ " : "") + label, Foreground = Ink(n.Kind), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = n.W - 36, VerticalAlignment = VerticalAlignment.Center });
        var conflict = _c.ConnectionsOf(n).Any(c => c.Type == ConnectionType.Conflict);
        var b = new Border
        {
            Width = n.W, Height = n.H, CornerRadius = new CornerRadius(n.Kind == NodeKind.Project ? 14 : 5), Padding = new Thickness(8, 0, 8, 0), Background = KindBrush(n.Kind),
            BorderBrush = sel ? Theme.Pick("#1D1D1F", "#F5F5F7") : hl ? B("#F08A00") : conflict ? B("#D92D20") : Theme.Pick("#DCDCE2", "#3A3A41"), BorderThickness = new Thickness(sel || hl ? 2 : 1), Child = sp, Cursor = Cursors.Hand,
            ToolTip = $"{n.Kind}: {n.Path}\n{n.Detail}", Opacity = n.Kind == NodeKind.More ? 0.6 : 1
        };
        Canvas.SetLeft(b, n.X); Canvas.SetTop(b, n.Y);
        b.MouseLeftButtonDown += (s, e) => e.Handled = true;
        b.MouseLeftButtonUp += async (s, e) =>
        {
            e.Handled = true; if (_moved) return;
            if (e.ClickCount >= 2) return;
            if (n.HasChildren && e.GetPosition(b).X < 18) await _c.ToggleAsync(n);
            else { _c.Select(n, Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); NodeClicked?.Invoke(n); }
        };
        b.MouseLeftButtonDown += async (s, e) => { if (e.ClickCount == 2) { e.Handled = true; await _c.ToggleAsync(n); } };
        var cm = new ContextMenu();
        MenuItem Mi(string h, Action a) { var m = new MenuItem { Header = Loc.T(h) }; m.Click += (_, _) => a(); return m; }
        cm.Items.Add(Mi(n.Expanded ? "Collapse" : "Open", async () => await _c.ToggleAsync(n)));
        cm.Items.Add(Mi("★ Bookmark", async () => await _c.SaveMetaAsync(n, null, null, !(_c.MetaOf(n)?.Bookmarked ?? false))));
        cm.Items.Add(Mi("→ Merge Studio", () => { _c.Selection.Clear(); _c.Select(n, false); MergeRequested?.Invoke(); }));
        cm.Items.Add(new Separator());
        cm.Items.Add(Mi("🗑 Delete", () => { _c.Selection.Clear(); _c.Select(n, false); DeleteRequested?.Invoke(); }));
        b.ContextMenu = cm;
        _canvas.Children.Add(b);
    }
}
