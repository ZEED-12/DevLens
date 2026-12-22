using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DevLens.ProjectGraph;

namespace DevLens.Desktop;

public sealed class GraphSurface : Canvas
{
    public GraphSurface() { FlowDirection = FlowDirection.LeftToRight; SetResourceReference(BackgroundProperty, "Panel"); Theme.Changed += Draw; SizeChanged += (_, _) => Draw(); }
    ModuleGraphData? _d; public Action<string>? Picked;
    public void Show(ModuleGraphData? d) { _d = d; Draw(); }
    static Brush B(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;
    void Draw()
    {
        Children.Clear(); if (_d == null || ActualWidth < 50) return;
        double cx = ActualWidth / 2, cy = ActualHeight / 2, r = Math.Min(cx, cy) - 70; int n = _d.Modules.Count;
        var pos = _d.Modules.Select((m, i) => (m, p: new Point(cx + r * Math.Cos(2 * Math.PI * i / Math.Max(1, n) - Math.PI / 2), cy + r * Math.Sin(2 * Math.PI * i / Math.Max(1, n) - Math.PI / 2)))).ToDictionary(x => x.m, x => x.p);
        var cyc = _d.Cycles.SelectMany(c => c).ToHashSet();
        foreach (var e in _d.Edges)
        {
            var a = pos[e.From]; var b = pos[e.To]; bool bad = cyc.Contains(e.From) && cyc.Contains(e.To);
            var mid = new Point((a.X + b.X) / 2 + (cy - (a.Y + b.Y) / 2) * 0.15, (a.Y + b.Y) / 2 + ((a.X + b.X) / 2 - cx) * 0.15);
            var f = new PathFigure { StartPoint = a }; f.Segments.Add(new QuadraticBezierSegment(mid, b, true));
            Children.Add(new Path { Data = new PathGeometry(new[] { f }), Stroke = bad ? B("#FF5C5C") : B("#4C9AFF"), StrokeThickness = Math.Min(5, 1 + e.Count * 0.4), Opacity = 0.75, ToolTip = $"{e.From} → {e.To} ({e.Count} imports)" });
            var dir = b - mid; dir.Normalize(); var tip = b - dir * 26; var perp = new Vector(-dir.Y, dir.X);
            Children.Add(new Polygon { Points = new PointCollection { tip + dir * 8, tip + perp * 5, tip - perp * 5 }, Fill = bad ? B("#FF5C5C") : B("#4C9AFF") });
        }
        foreach (var m in _d.Modules)
        {
            var p = pos[m]; var t = new Border { Width = 120, Height = 34, CornerRadius = new CornerRadius(6), Background = (cyc.Contains(m) ? Theme.Pick("#FDE7E5", "#4A2023") : Theme.Pick("#E3EFFD", "#17314F")), BorderBrush = B(cyc.Contains(m) ? "#FF5C5C" : "#4C9AFF"), BorderThickness = new Thickness(1.5), ToolTip = $"{m}: {_d.FileCounts[m]} files",
                Child = new TextBlock { Text = $"{m}  ·  {_d.FileCounts[m]}", Foreground = Theme.Pick("#1D1D1F", "#F5F5F7"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 0) } };
            SetLeft(t, p.X - 60); SetTop(t, p.Y - 17); t.MouseLeftButtonUp += (_, _) => Picked?.Invoke(m); Children.Add(t);
        }
    }
}
